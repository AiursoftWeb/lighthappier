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
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
        public long? MeaningfulActivityAt { get; set; }
        public long? ArchivedAt { get; set; }
        public int MetadataVersion { get; set; } = 1;
        public required JObject PlainMetadata { get; set; }
        public int AgentStateVersion { get; set; } = 99;
        public JObject? PlainAgentState { get; set; }
        public required string HugeAgentState { get; init; }
        public bool RetainPendingMessages { get; set; }
        public List<FakePendingMessageRecord> PendingQueue { get; } = [];
        public List<JObject> Messages { get; } = [];
    }

    public sealed class FakePendingMessageRecord
    {
        public required string LocalId { get; init; }
        public string MessageRole { get; set; } = "user";
        public required string Ciphertext { get; set; }
        public string RequestedActionKind { get; set; } = "enqueue";
        public string Status { get; set; } = "queued";
        public string? DeliveryState { get; set; }
        public string? DeliveryBlockedReason { get; set; }
        public int Position { get; set; }
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
    }

    public sealed record RecordedPendingPost(
        string SessionId,
        string LocalId,
        string RequestedActionKind,
        JObject DecryptedRecord);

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
    private readonly HappierCredentials _accountCredentials;
    private readonly byte[] _accountPublicKey;
    private readonly byte[] _machineDek;
    private readonly string _machineDekEnvelopeB64;
    private readonly ConcurrentDictionary<string, FakeSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, FakePinRecord> _pins = new(StringComparer.Ordinal);
    private JObject? _accountSettingsContent;
    private int _accountSettingsVersion;

    public string BaseUrl { get; private set; } = string.Empty;
    public string Token => "fake-happier-jwt-token";
    public string AccessKeyJson { get; }
    public int MessagesEndpointHitCount;
    public bool SimulateProviderSafeUnsupported { get; set; }
    public bool SimulateMachineStopUnsupported { get; set; }
    public bool SimulateStructuredQuestionV1Unsupported { get; set; }
    public bool SimulateOccurrencePermissionV1Unsupported { get; set; }
    public bool SimulateNextPatchVersionMismatch { get; set; }
    public bool SimulateNextSocketMetadataVersionMismatch { get; set; }
    public bool SimulateSocketMetadataUnavailable { get; set; }
    public bool SimulateRunnerImmediateModelApply { get; set; } = true;
    public bool SimulateInterruptAndRunUnsupported { get; set; }
    public string? SimulateInterruptAndRunErrorStatus { get; set; }
    public List<string> ExplicitPinnedOrder { get; } = [];
    public ConcurrentQueue<JObject> ReceivedPendingRecords { get; } = new();
    public ConcurrentQueue<RecordedPendingPost> ReceivedPendingPosts { get; } = new();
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
        _accountCredentials = HappierCrypto.TryParseCredentials(AccessKeyJson)!;

        SeedDefaultSessions();
    }

    public FakeSessionRecord GetSession(string sessionId) => _sessions[sessionId];

    public bool IsPinned(string sessionId) => _pins.ContainsKey(sessionId);

    public void SetAccountSettings(JObject? settings, bool plain = false)
    {
        _accountSettingsVersion++;
        if (settings is null)
        {
            _accountSettingsContent = null;
            return;
        }

        if (plain)
        {
            _accountSettingsContent = new JObject
            {
                ["t"] = "plain",
                ["v"] = settings.DeepClone()
            };
            return;
        }

        var cipher = HappierCrypto.SealAccountScopedBlob(
            _accountCredentials,
            HappierCrypto.AccountScopedKindAccountSettingsName,
            HappierCrypto.AccountScopedKindAccountSettings,
            settings);
        _accountSettingsContent = new JObject
        {
            ["t"] = "encrypted",
            ["c"] = cipher
        };
    }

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
        bool hasRuntimeIssue = false,
        long? createdAt = null)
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
        if (createdAt.HasValue)
        {
            record.CreatedAt = createdAt.Value;
        }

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

    public void UpsertPendingPermissionRequest(
        string sessionId,
        string requestId,
        string tool,
        JToken arguments,
        string? occurrenceId = null,
        string? kind = null,
        long? createdAt = null)
    {
        var s = _sessions[sessionId];
        var stateObj = EnsurePlainAgentState(s);
        var requestsObj = (JObject)stateObj["requests"]!;

        var entry = new JObject
        {
            ["tool"] = tool,
            ["arguments"] = arguments,
            ["createdAt"] = createdAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        if (!string.IsNullOrWhiteSpace(occurrenceId))
        {
            entry["occurrenceId"] = occurrenceId;
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            entry["kind"] = kind;
        }

        requestsObj[requestId] = entry;
        s.AgentStateVersion++;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        RecomputePendingRequestCounts(s);
    }

    public void UpsertPendingQuestionRequest(
        string sessionId,
        string requestId,
        JArray questions,
        string? occurrenceId = null,
        bool supportsStructuredAnswersV1 = true,
        long? createdAt = null)
    {
        var s = _sessions[sessionId];
        var stateObj = EnsurePlainAgentState(s);
        ((JObject)stateObj["capabilities"]!)["structuredQuestionAnswersV1Supported"] = supportsStructuredAnswersV1;

        var requestsObj = (JObject)stateObj["requests"]!;
        var entry = new JObject
        {
            ["tool"] = "AskUserQuestion",
            ["kind"] = "user_action",
            ["arguments"] = new JObject
            {
                ["questions"] = questions
            },
            ["createdAt"] = createdAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        };
        if (!string.IsNullOrWhiteSpace(occurrenceId))
        {
            entry["occurrenceId"] = occurrenceId;
        }

        requestsObj[requestId] = entry;
        s.AgentStateVersion++;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        RecomputePendingRequestCounts(s);
    }

    public void SetSteerCapabilities(
        string sessionId,
        bool supported,
        bool available,
        string? unavailableReason = null,
        bool controlledByUser = false,
        bool inFlightConfigApplySupported = false)
    {
        var s = _sessions[sessionId];
        var stateObj = EnsurePlainAgentState(s);
        var caps = (JObject)stateObj["capabilities"]!;
        caps["inFlightSteerSupported"] = supported;
        caps["inFlightSteerAvailable"] = available;
        caps["inFlightSteer"] = available;
        caps["inFlightConfigApplySupported"] = inFlightConfigApplySupported;
        if (!string.IsNullOrWhiteSpace(unavailableReason))
        {
            caps["inFlightSteerUnavailableReason"] = unavailableReason;
        }
        else
        {
            caps.Remove("inFlightSteerUnavailableReason");
        }

        stateObj["controlledByUser"] = controlledByUser;
        s.AgentStateVersion++;
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    public void SeedPendingMessage(
        string sessionId,
        string localId,
        string text,
        string requestedActionKind = "enqueue",
        string? deliveryState = null,
        string? deliveryBlockedReason = null)
    {
        var s = _sessions[sessionId];
        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
        var record = new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject
            {
                ["type"] = "text",
                ["text"] = text
            },
            ["meta"] = new JObject
            {
                ["sentFrom"] = "web",
                ["source"] = "ui"
            }
        };

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (s.PendingQueue)
        {
            s.PendingQueue.RemoveAll(x => string.Equals(x.LocalId, localId, StringComparison.Ordinal));
            s.PendingQueue.Add(new FakePendingMessageRecord
            {
                LocalId = localId,
                Ciphertext = HappierCrypto.EncryptToBase64(encCtx, record),
                RequestedActionKind = requestedActionKind,
                DeliveryState = deliveryState,
                DeliveryBlockedReason = deliveryBlockedReason,
                Position = s.PendingQueue.Count,
                CreatedAt = now,
                UpdatedAt = now
            });
            RecomputePendingQueueCounts(s);
        }
    }

    private static void RecomputePendingQueueCounts(FakeSessionRecord s)
    {
        s.PendingCount = s.PendingQueue.Count(x => !string.Equals(x.Status, "discarded", StringComparison.OrdinalIgnoreCase));
        s.PendingBlockedCount = s.PendingQueue.Count(x => string.Equals(x.DeliveryState, "blocked", StringComparison.OrdinalIgnoreCase));
        s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    private static JObject EnsurePlainAgentState(FakeSessionRecord s)
    {
        s.PlainAgentState ??= new JObject
        {
            ["capabilities"] = new JObject
            {
                ["structuredQuestionAnswersV1Supported"] = true
            },
            ["requests"] = new JObject(),
            ["completedRequests"] = new JObject()
        };
        s.PlainAgentState["capabilities"] ??= new JObject
        {
            ["structuredQuestionAnswersV1Supported"] = true
        };
        s.PlainAgentState["requests"] ??= new JObject();
        s.PlainAgentState["completedRequests"] ??= new JObject();
        return s.PlainAgentState;
    }

    private static void RecomputePendingRequestCounts(FakeSessionRecord s)
    {
        if (s.PlainAgentState?["requests"] is not JObject requestsObj)
        {
            s.PendingPermissionRequestCount = 0;
            s.PendingUserActionRequestCount = 0;
            return;
        }

        var completedObj = s.PlainAgentState["completedRequests"] as JObject;
        var perm = 0;
        var action = 0;

        foreach (var prop in requestsObj.Properties())
        {
            if (prop.Value is not JObject entry)
            {
                continue;
            }

            var occ = entry["occurrenceId"]?.Value<string>();
            if (completedObj?[prop.Name] is JObject comp)
            {
                var compOcc = comp["occurrenceId"]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(occ) && !string.IsNullOrWhiteSpace(compOcc))
                {
                    if (string.Equals(occ, compOcc, StringComparison.Ordinal))
                    {
                        continue;
                    }
                }
                else if (string.IsNullOrWhiteSpace(occ))
                {
                    continue;
                }
            }

            var tool = entry["tool"]?.Value<string>() ?? string.Empty;
            var kind = entry["kind"]?.Value<string>();
            var isUserAction = string.Equals(kind, "user_action", StringComparison.Ordinal) ||
                               string.Equals(tool, "AskUserQuestion", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(tool, "ask_user_question", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(tool, "ExitPlanMode", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(tool, "exit_plan_mode", StringComparison.OrdinalIgnoreCase);

            if (isUserAction)
            {
                action++;
            }
            else
            {
                perm++;
            }
        }

        s.PendingPermissionRequestCount = perm;
        s.PendingUserActionRequestCount = action;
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
