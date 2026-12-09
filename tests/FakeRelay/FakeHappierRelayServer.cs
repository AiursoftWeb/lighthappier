using System.Collections.Concurrent;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.FakeRelay;

public sealed partial class FakeHappierRelayServer : IAsyncDisposable
{
    public sealed class FakeSessionRecord
    {
        public required string Id { get; init; }
        public required byte[] Dek { get; init; }
        public required string DekEnvelopeB64 { get; init; }
        public int Seq { get; set; }
        public bool Active { get; set; }
        public bool Thinking { get; set; }
        public string? LatestTurnStatus { get; set; } = "completed";
        public int? LastViewedSessionSeq { get; set; }
        public long? UnreadSince { get; set; }
        public int PendingCount { get; set; }
        public int PendingBlockedCount { get; set; }
        public int PendingPermissionRequestCount { get; set; }
        public int PendingUserActionRequestCount { get; set; }
        public bool HasRuntimeIssue { get; set; }
        public string? RuntimeActivityState { get; set; }
        public int? RuntimeActivityActiveCount { get; set; }
        public long CreatedAt { get; init; }
        public long UpdatedAt { get; set; }
        public long? MeaningfulActivityAt { get; set; }
        public long? ArchivedAt { get; set; }
        public int MetadataVersion { get; set; } = 1;
        public required JObject PlainMetadata { get; set; }
        public required string HugeAgentState { get; init; }
        public List<JObject> Messages { get; } = [];
    }

    public sealed record RecordedRpcCall(
        string Method,
        string? SessionId,
        JToken? DecryptedParams,
        JObject? Authorization = null);
    public sealed record RecordedReadStateCall(string SessionId, string State, int? ResultingLastViewedSeq);
    public sealed record RecordedPinCall(string SessionId, bool Pinned);
    public sealed record RecordedMetadataSocketCall(
        string SessionId,
        int ExpectedVersion,
        int ResultingVersion,
        JObject DecryptedMetadata);

    private sealed record FakePinRecord(string? SortKey, long PinnedAt);

    private WebApplication? _app;
    private readonly byte[] _accountPublicKey;
    private readonly byte[] _machineDek;
    private readonly string _machineDekEnvelopeB64;
    private readonly ConcurrentDictionary<string, FakeSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, FakePinRecord> _pins = new(StringComparer.Ordinal);

    public string BaseUrl { get; private set; } = string.Empty;
    public string Token => "fake-happier-jwt-token";
    public string AccessKeyJson { get; }
    public int MessagesEndpointHitCount;
    public bool SimulateProviderSafeUnsupported { get; set; }
    public bool SimulateMachineStopUnsupported { get; set; }
    public bool SimulateNextPatchVersionMismatch { get; set; }
    public bool SimulateNextSocketMetadataVersionMismatch { get; set; }
    public bool SimulateSocketMetadataUnavailable { get; set; }
    public bool SimulateRunnerImmediateModelApply { get; set; } = true;
    public List<string> ExplicitPinnedOrder { get; } = [];
    public ConcurrentQueue<JObject> ReceivedPendingRecords { get; } = new();
    public ConcurrentQueue<RecordedRpcCall> RpcCalls { get; } = new();
    public ConcurrentQueue<RecordedReadStateCall> ReadStateCalls { get; } = new();
    public ConcurrentQueue<RecordedPinCall> PinCalls { get; } = new();
    public ConcurrentQueue<RecordedMetadataSocketCall> MetadataSocketCalls { get; } = new();

    public FakeHappierRelayServer()
    {
        var accountMachineKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        _accountPublicKey = TweetNaCl.ScalarMultBase(accountMachineKey);

        _machineDek = Enumerable.Range(65, 32).Select(i => (byte)i).ToArray();
        _machineDekEnvelopeB64 = Convert.ToBase64String(
            HappierCrypto.SealEncryptedDataKeyEnvelopeV1(_machineDek, _accountPublicKey));

        AccessKeyJson = new JObject
        {
            ["token"] = Token,
            ["encryption"] = new JObject
            {
                ["publicKey"] = Convert.ToBase64String(_accountPublicKey),
                ["machineKey"] = Convert.ToBase64String(accountMachineKey)
            }
        }.ToString(Formatting.None);

        SeedDefaultSessions();
    }

    public FakeSessionRecord GetSession(string sessionId) => _sessions[sessionId];

    public bool IsPinned(string sessionId) => _pins.ContainsKey(sessionId);

    public void SetPinned(string sessionId, bool pinned, string? sortKey = null, long? pinnedAt = null)
    {
        if (pinned)
        {
            _pins[sessionId] = new FakePinRecord(
                sortKey,
                pinnedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        else
        {
            _pins.TryRemove(sessionId, out _);
        }
    }

    public FakeSessionRecord UpsertCustomSession(
        string id,
        string title,
        string path,
        string backend,
        bool active,
        bool thinking,
        string? latestTurnStatus = "completed",
        int seq = 3,
        int? lastViewedSessionSeq = 3,
        long? meaningfulActivityAt = null,
        int pendingPermissionRequestCount = 0,
        bool hasRuntimeIssue = false)
    {
        var record = CreateSessionRecord(
            id: id,
            title: title,
            path: path,
            backend: backend,
            active: active,
            thinking: thinking);
        record.Seq = seq;
        record.LatestTurnStatus = latestTurnStatus;
        record.LastViewedSessionSeq = lastViewedSessionSeq;
        if (meaningfulActivityAt.HasValue)
        {
            record.MeaningfulActivityAt = meaningfulActivityAt.Value;
            record.UpdatedAt = meaningfulActivityAt.Value;
        }

        record.PendingPermissionRequestCount = pendingPermissionRequestCount;
        record.HasRuntimeIssue = hasRuntimeIssue;
        _sessions[id] = record;
        return record;
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        _app = builder.Build();
        _app.UseWebSockets();

        MapHttpEndpoints(_app);
        MapSocketIoEndpoint(_app);

        await _app.StartAsync();
        BaseUrl = _app.Urls.First().TrimEnd('/');
    }

    private bool IsAuthorized(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        return string.Equals(auth, $"Bearer {Token}", StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }
}
