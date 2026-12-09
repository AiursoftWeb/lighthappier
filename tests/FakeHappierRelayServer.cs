using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests;

public sealed class FakeHappierRelayServer : IAsyncDisposable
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

        _app.MapGet("/v2/sessions", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var arr = new JArray();
            foreach (var s in _sessions.Values
                         .Where(x => x.ArchivedAt is null or <= 0)
                         .OrderByDescending(x => x.UpdatedAt))
            {
                arr.Add(SerializeSessionJson(s));
            }

            var body = new JObject
            {
                ["sessions"] = arr,
                ["nextCursor"] = null,
                ["hasNext"] = false
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        _app.MapGet("/v2/sessions/archived", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var arr = new JArray();
            foreach (var s in _sessions.Values
                         .Where(x => x.ArchivedAt is > 0)
                         .OrderByDescending(x => x.ArchivedAt))
            {
                arr.Add(SerializeSessionJson(s));
            }

            var body = new JObject
            {
                ["sessions"] = arr,
                ["nextCursor"] = null,
                ["hasNext"] = false
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        _app.MapGet("/v2/session-organization", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var pinsArr = new JArray();
            foreach (var kv in _pins)
            {
                pinsArr.Add(new JObject
                {
                    ["sessionId"] = kv.Key,
                    ["sortKey"] = kv.Value.SortKey is null ? JValue.CreateNull() : new JValue(kv.Value.SortKey),
                    ["pinnedAt"] = kv.Value.PinnedAt
                });
            }

            var orderArr = new JArray();
            for (var i = 0; i < ExplicitPinnedOrder.Count; i++)
            {
                orderArr.Add(new JObject
                {
                    ["scopeKind"] = "pinned",
                    ["scopeKey"] = "",
                    ["itemKind"] = "session",
                    ["itemKey"] = ExplicitPinnedOrder[i],
                    ["position"] = i
                });
            }

            var body = new JObject
            {
                ["snapshot"] = new JObject
                {
                    ["pins"] = pinsArr,
                    ["orderEntries"] = orderArr
                }
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        _app.MapPut("/v2/session-organization/pins/{sessionId}", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.ContainsKey(sessionId))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var pinned = json["pinned"]?.Value<bool>() ?? false;
            SetPinned(sessionId, pinned);
            PinCalls.Enqueue(new RecordedPinCall(sessionId, pinned));

            var resp = new JObject
            {
                ["pinned"] = pinned
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        _app.MapGet("/v2/sessions/{sessionId}", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            var body = new JObject
            {
                ["session"] = SerializeSessionJson(s)
            };
            return Results.Text(body.ToString(Formatting.None), "application/json");
        });

        _app.MapPost("/v2/sessions/{sessionId}/archive", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            if (s.Active)
            {
                var conflict = new JObject
                {
                    ["error"] = "Cannot archive an active session",
                    ["code"] = "session_active"
                };
                return Results.Text(conflict.ToString(Formatting.None), "application/json", statusCode: 409);
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            s.ArchivedAt ??= now;
            s.UpdatedAt = now;

            var ok = new JObject
            {
                ["success"] = true,
                ["archivedAt"] = s.ArchivedAt.Value
            };
            return Results.Text(ok.ToString(Formatting.None), "application/json");
        });

        _app.MapPost("/v2/sessions/{sessionId}/unarchive", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            s.ArchivedAt = null;
            s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var ok = new JObject
            {
                ["success"] = true,
                ["archivedAt"] = JValue.CreateNull()
            };
            return Results.Text(ok.ToString(Formatting.None), "application/json");
        });

        _app.MapPost("/v2/sessions/{sessionId}/read-state", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var state = json["state"]?.Value<string>();
            if (state is not ("read" or "unread"))
            {
                return Results.BadRequest(new { error = "invalid-read-state" });
            }

            if (state == "read")
            {
                s.LastViewedSessionSeq = s.Seq;
                s.UnreadSince = null;
            }
            else
            {
                s.LastViewedSessionSeq = Math.Max(0, s.Seq - 1);
                s.UnreadSince = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }

            ReadStateCalls.Enqueue(new RecordedReadStateCall(sessionId, state, s.LastViewedSessionSeq));

            var resp = new JObject
            {
                ["success"] = true,
                ["state"] = state,
                ["lastViewedSessionSeq"] = s.LastViewedSessionSeq.HasValue
                    ? new JValue(s.LastViewedSessionSeq.Value)
                    : JValue.CreateNull(),
                ["didChange"] = true
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        _app.MapPatch("/v2/sessions/{sessionId}", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound(new { error = "Session not found" });
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var json = JObject.Parse(await sr.ReadToEndAsync());
            var metaPatch = json["metadata"] as JObject;
            if (metaPatch is null)
            {
                return Results.BadRequest(new { error = "Invalid parameters" });
            }

            var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            if (SimulateNextPatchVersionMismatch)
            {
                SimulateNextPatchVersionMismatch = false;
                s.PlainMetadata["concurrentDaemonFlag"] = "preserved-on-retry";
                s.MetadataVersion++;
            }

            var expectedVersion = metaPatch["expectedVersion"]?.Value<int>() ?? -1;
            if (expectedVersion != s.MetadataVersion)
            {
                var conflict = new JObject
                {
                    ["success"] = false,
                    ["error"] = "version-mismatch",
                    ["metadata"] = new JObject
                    {
                        ["version"] = s.MetadataVersion,
                        ["value"] = HappierCrypto.EncryptToBase64(encCtx, s.PlainMetadata)
                    }
                };
                return Results.Text(conflict.ToString(Formatting.None), "application/json");
            }

            var cipher = metaPatch["ciphertext"]?.Value<string>();
            var decrypted = HappierCrypto.DecryptFromBase64(encCtx, cipher) as JObject;
            Assert.IsNotNull(decrypted, "PATCH /v2/sessions/:id metadata ciphertext failed AES-256-GCM decryption.");

            s.PlainMetadata = decrypted;
            s.MetadataVersion++;

            var okResp = new JObject
            {
                ["success"] = true,
                ["metadata"] = new JObject
                {
                    ["version"] = s.MetadataVersion
                }
            };
            return Results.Text(okResp.ToString(Formatting.None), "application/json");
        });

        _app.MapGet("/v1/sessions/{sessionId}/messages", (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            Interlocked.Increment(ref MessagesEndpointHitCount);
            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            int? afterSeq = int.TryParse(ctx.Request.Query["afterSeq"], out var a) ? a : null;
            int? beforeSeq = int.TryParse(ctx.Request.Query["beforeSeq"], out var b) ? b : null;
            var limit = int.TryParse(ctx.Request.Query["limit"], out var l) ? l : 50;

            List<JObject> rows;
            lock (s.Messages)
            {
                IEnumerable<JObject> query = s.Messages;
                if (afterSeq.HasValue)
                {
                    query = query.Where(m => m["seq"]!.Value<int>() > afterSeq.Value).OrderBy(m => m["seq"]!.Value<int>());
                }
                else
                {
                    if (beforeSeq.HasValue)
                    {
                        query = query.Where(m => m["seq"]!.Value<int>() < beforeSeq.Value);
                    }

                    query = query.OrderByDescending(m => m["seq"]!.Value<int>());
                }

                rows = query.Take(limit).ToList();
            }

            var page = new JObject
            {
                ["messages"] = new JArray(rows),
                ["hasMore"] = false,
                ["nextBeforeSeq"] = null,
                ["nextAfterSeq"] = rows.Count > 0 ? rows.Max(r => r["seq"]!.Value<int>()) : afterSeq
            };
            return Results.Text(page.ToString(Formatting.None), "application/json");
        });

        _app.MapPost("/v2/sessions/{sessionId}/pending", async (HttpContext ctx, string sessionId) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            if (!_sessions.TryGetValue(sessionId, out var s))
            {
                return Results.NotFound();
            }

            using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var rawBody = await sr.ReadToEndAsync();
            var json = JObject.Parse(rawBody);

            var localId = json["localId"]?.Value<string>() ?? Guid.NewGuid().ToString();
            var cipher = json["ciphertext"]?.Value<string>();
            Assert.IsFalse(string.IsNullOrWhiteSpace(cipher), "Expected encrypted ciphertext in pending payload.");

            var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            var decrypted = HappierCrypto.DecryptFromBase64(encCtx, cipher) as JObject;
            Assert.IsNotNull(decrypted, "Pending message ciphertext failed AES-256-GCM decryption.");

            ReceivedPendingRecords.Enqueue(decrypted);
            AppendEncryptedMessage(s, decrypted, localId);

            var resp = new JObject
            {
                ["didWrite"] = true,
                ["pendingCount"] = 1,
                ["pendingVersion"] = 1
            };
            return Results.Text(resp.ToString(Formatting.None), "application/json");
        });

        _app.MapGet("/v1/machines", (HttpContext ctx) =>
        {
            if (!IsAuthorized(ctx))
            {
                return Results.Unauthorized();
            }

            var machineEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, _machineDek);
            var metaPlain = new JObject
            {
                ["host"] = "proart-worker",
                ["platform"] = "linux",
                ["homeDir"] = "/home/anduin"
            };

            var arr = new JArray
            {
                new JObject
                {
                    ["id"] = "machine-proart",
                    ["active"] = true,
                    ["activeAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["revokedAt"] = null,
                    ["replacedByMachineId"] = null,
                    ["dataEncryptionKey"] = _machineDekEnvelopeB64,
                    ["metadata"] = HappierCrypto.EncryptToBase64(machineEnc, metaPlain)
                }
            };
            return Results.Text(arr.ToString(Formatting.None), "application/json");
        });

        _app.Map("/v1/updates/", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await HandleSocketIoRpcSessionAsync(ws, ctx.RequestAborted);
        });

        await _app.StartAsync();
        BaseUrl = _app.Urls.First().TrimEnd('/');
    }

    private async Task HandleSocketIoRpcSessionAsync(WebSocket ws, CancellationToken ct)
    {
        await SendFrameAsync(ws, """0{"sid":"eio-test","upgrades":[],"pingInterval":25000,"pingTimeout":20000}""", ct);

        string? connectedSessionId = null;
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var frame = await ReceiveFrameAsync(ws, ct);
            if (frame is null || frame == "41")
            {
                break;
            }

            if (frame.StartsWith('3'))
            {
                continue;
            }

            if (frame.StartsWith("40", StringComparison.Ordinal))
            {
                var authJson = JObject.Parse(frame[2..]);
                var token = authJson["token"]?.Value<string>();
                if (!string.Equals(token, Token, StringComparison.Ordinal))
                {
                    await SendFrameAsync(ws, """44{"message":"invalid-token"}""", ct);
                    break;
                }

                connectedSessionId = authJson["sessionId"]?.Value<string>();
                // Exercise Engine.IO ping -> pong handling before completing namespace connect.
                await SendFrameAsync(ws, "2probe", ct);
                await SendFrameAsync(ws, """40{"sid":"sio-test"}""", ct);
                continue;
            }

            if (frame.StartsWith("421", StringComparison.Ordinal))
            {
                var arr = JArray.Parse(frame[3..]);
                var eventName = arr[0].Value<string>();
                var reqPayload = (JObject)arr[1];

                if (string.Equals(eventName, "update-metadata", StringComparison.Ordinal))
                {
                    if (SimulateSocketMetadataUnavailable)
                    {
                        var errAck = new JArray(new JObject { ["result"] = "error" });
                        await SendFrameAsync(ws, $"431{errAck.ToString(Formatting.None)}", ct);
                        continue;
                    }

                    var sid = reqPayload["sid"]?.Value<string>() ?? connectedSessionId ?? string.Empty;
                    if (!_sessions.TryGetValue(sid, out var s))
                    {
                        var notFoundAck = new JArray(new JObject { ["result"] = "error" });
                        await SendFrameAsync(ws, $"431{notFoundAck.ToString(Formatting.None)}", ct);
                        continue;
                    }

                    var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
                    if (SimulateNextSocketMetadataVersionMismatch)
                    {
                        SimulateNextSocketMetadataVersionMismatch = false;
                        s.PlainMetadata["concurrentRunnerNote"] = "preserved-across-socket-retry";
                        s.MetadataVersion++;
                    }

                    var expectedVersion = reqPayload["expectedVersion"]?.Value<int>() ?? -1;
                    if (expectedVersion != s.MetadataVersion)
                    {
                        var mismatchAck = new JArray(new JObject
                        {
                            ["result"] = "version-mismatch",
                            ["version"] = s.MetadataVersion,
                            ["metadata"] = HappierCrypto.EncryptToBase64(sEnc, s.PlainMetadata)
                        });
                        await SendFrameAsync(ws, $"431{mismatchAck.ToString(Formatting.None)}", ct);
                        continue;
                    }

                    var cipher = reqPayload["metadata"]?.Value<string>();
                    var decrypted = HappierCrypto.DecryptFromBase64(sEnc, cipher) as JObject;
                    Assert.IsNotNull(decrypted, "Socket.IO update-metadata ciphertext failed AES-256-GCM decryption.");

                    if (SimulateRunnerImmediateModelApply &&
                        s.Active &&
                        decrypted["modelOverrideV1"] is JObject overrideObj)
                    {
                        var desiredModel = overrideObj["modelId"]?.Type == JTokenType.String
                            ? overrideObj["modelId"]!.Value<string>()
                            : null;
                        var ovTs = overrideObj["updatedAt"]?.Value<long>() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        if (!string.IsNullOrWhiteSpace(desiredModel))
                        {
                            if (decrypted["sessionModelsV1"] is JObject sm)
                            {
                                sm["currentModelId"] = desiredModel;
                                sm["updatedAt"] = ovTs + 1;
                            }

                            decrypted["sessionAppliedModelV1"] = new JObject
                            {
                                ["v"] = 1,
                                ["updatedAt"] = ovTs + 1,
                                ["modelId"] = desiredModel
                            };
                        }
                    }

                    s.PlainMetadata = decrypted;
                    s.MetadataVersion++;
                    MetadataSocketCalls.Enqueue(new RecordedMetadataSocketCall(
                        sid,
                        expectedVersion,
                        s.MetadataVersion,
                        (JObject)decrypted.DeepClone()));

                    var successAck = new JArray(new JObject
                    {
                        ["result"] = "success",
                        ["version"] = s.MetadataVersion,
                        ["metadata"] = HappierCrypto.EncryptToBase64(sEnc, s.PlainMetadata)
                    });
                    await SendFrameAsync(ws, $"431{successAck.ToString(Formatting.None)}", ct);
                    continue;
                }

                var method = reqPayload["method"]!.Value<string>()!;
                var rawParams = reqPayload["params"]?.Value<string>();

                if (SimulateProviderSafeUnsupported &&
                    method.EndsWith(":spawn-happy-session.provider-safe.v1", StringComparison.Ordinal))
                {
                    var notFoundAck = new JArray(new JObject
                    {
                        ["ok"] = false,
                        ["error"] = "RPC method not found",
                        ["errorCode"] = "RPC_METHOD_NOT_FOUND"
                    });
                    await SendFrameAsync(ws, $"431{notFoundAck.ToString(Formatting.None)}", ct);
                    continue;
                }

                if (method.EndsWith(":session.pendingQueue.wake.v1", StringComparison.Ordinal))
                {
                    var s = _sessions[connectedSessionId!];
                    var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
                    var decWake = HappierCrypto.DecryptFromBase64(sEnc, rawParams);
                    RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, decWake));

                    var wakeRes = HappierCrypto.EncryptToBase64(sEnc, new JObject { ["woken"] = true });
                    var ack = new JArray(new JObject { ["ok"] = true, ["result"] = wakeRes });
                    await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
                    continue;
                }

                if (method.EndsWith(":abort", StringComparison.Ordinal))
                {
                    var sid = connectedSessionId ?? method.Split(':')[0];
                    var s = _sessions[sid];
                    var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
                    var decAbort = HappierCrypto.DecryptFromBase64(sEnc, rawParams);
                    Assert.IsNotNull(decAbort, "Session abort RPC ciphertext failed AES-256-GCM decryption.");
                    RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, decAbort));

                    s.Thinking = false;
                    s.RuntimeActivityState = "idle";
                    s.RuntimeActivityActiveCount = 0;
                    s.LatestTurnStatus = "aborted";
                    s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    // Real Happier ACP/CLI abort handlers return undefined -> { "ok": true } with no result property
                    var ack = new JArray(new JObject { ["ok"] = true });
                    await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
                    continue;
                }

                if (method.EndsWith(":stop-session", StringComparison.Ordinal))
                {
                    if (SimulateMachineStopUnsupported)
                    {
                        var notFoundAck = new JArray(new JObject
                        {
                            ["ok"] = false,
                            ["error"] = "RPC method not available",
                            ["errorCode"] = "RPC_METHOD_NOT_AVAILABLE"
                        });
                        await SendFrameAsync(ws, $"431{notFoundAck.ToString(Formatting.None)}", ct);
                        continue;
                    }

                    var machineEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, _machineDek);
                    var decStop = HappierCrypto.DecryptFromBase64(machineEnc, rawParams) as JObject;
                    Assert.IsNotNull(decStop, "Machine stop-session RPC ciphertext failed AES-256-GCM decryption.");

                    var authObj = reqPayload["authorization"] as JObject;
                    var targetSid = decStop["sessionId"]?.Value<string>() ?? string.Empty;
                    Assert.AreEqual("session.write", authObj?["kind"]?.Value<string>());
                    Assert.AreEqual(targetSid, authObj?["sessionId"]?.Value<string>());

                    RpcCalls.Enqueue(new RecordedRpcCall(
                        method,
                        connectedSessionId,
                        decStop,
                        (JObject?)authObj?.DeepClone()));

                    if (_sessions.TryGetValue(targetSid, out var targetSession))
                    {
                        targetSession.Active = false;
                        targetSession.Thinking = false;
                        targetSession.RuntimeActivityState = "idle";
                        targetSession.RuntimeActivityActiveCount = 0;
                        targetSession.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    }

                    var stopRes = HappierCrypto.EncryptToBase64(machineEnc, new JObject { ["ok"] = true });
                    var ack = new JArray(new JObject { ["ok"] = true, ["result"] = stopRes });
                    await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
                    continue;
                }

                if (method.EndsWith(":killSession", StringComparison.Ordinal))
                {
                    var sid = connectedSessionId ?? method.Split(':')[0];
                    var s = _sessions[sid];
                    var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
                    var decKill = HappierCrypto.DecryptFromBase64(sEnc, rawParams);
                    Assert.IsNotNull(decKill, "Session killSession RPC ciphertext failed AES-256-GCM decryption.");
                    RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, decKill));

                    s.Active = false;
                    s.Thinking = false;
                    s.RuntimeActivityState = "idle";
                    s.RuntimeActivityActiveCount = 0;
                    s.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                    var killRes = HappierCrypto.EncryptToBase64(sEnc, new JObject { ["status"] = "requested" });
                    var ack = new JArray(new JObject { ["ok"] = true, ["result"] = killRes });
                    await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
                    continue;
                }

                if (method.Contains(":spawn-happy-session", StringComparison.Ordinal))
                {
                    var machineEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, _machineDek);
                    var decSpawn = HappierCrypto.DecryptFromBase64(machineEnc, rawParams) as JObject;
                    RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, decSpawn));

                    if (string.Equals(decSpawn?["type"]?.Value<string>(), "resume-session", StringComparison.Ordinal))
                    {
                        var resumeSid = decSpawn!["sessionId"]!.Value<string>()!;
                        if (_sessions.TryGetValue(resumeSid, out var resumed))
                        {
                            resumed.Active = true;
                            if (decSpawn["modelId"]?.Value<string>() is { Length: > 0 } resumedModelId)
                            {
                                var resumedTs = decSpawn["modelUpdatedAt"]?.Value<long>() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                                resumed.PlainMetadata["sessionAppliedModelV1"] = new JObject
                                {
                                    ["v"] = 1,
                                    ["updatedAt"] = resumedTs,
                                    ["modelId"] = resumedModelId
                                };
                            }
                        }

                        var resumeRes = HappierCrypto.EncryptToBase64(
                            machineEnc,
                            new JObject { ["type"] = "success", ["sessionId"] = resumeSid });
                        var ack = new JArray(new JObject { ["ok"] = true, ["result"] = resumeRes });
                        await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
                        continue;
                    }

                    var newSid = $"sess-spawned-{_sessions.Count + 1}";
                    var dir = decSpawn?["directory"]?.Value<string>() ?? "/home/anduin";
                    var backend = decSpawn?["backendTarget"]?["agentId"]?.Value<string>() ?? "agy";
                    var firstText = decSpawn?["pendingFirstInput"]?["text"]?.Value<string>();
                    var firstLocalId = decSpawn?["pendingFirstInput"]?["localId"]?.Value<string>();
                    var spawnModelId = decSpawn?["modelId"]?.Value<string>();

                    var spawned = CreateSessionRecord(
                        id: newSid,
                        title: $"Spawned in {Path.GetFileName(dir.TrimEnd('/'))}",
                        path: dir,
                        backend: backend,
                        active: true,
                        thinking: !string.IsNullOrWhiteSpace(firstText));

                    if (!string.IsNullOrWhiteSpace(spawnModelId))
                    {
                        var spawnModelTs = decSpawn?["modelUpdatedAt"]?.Value<long>() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        spawned.PlainMetadata["modelOverrideV1"] = new JObject
                        {
                            ["v"] = 1,
                            ["updatedAt"] = spawnModelTs,
                            ["modelId"] = spawnModelId
                        };
                        spawned.PlainMetadata["sessionAppliedModelV1"] = new JObject
                        {
                            ["v"] = 1,
                            ["updatedAt"] = spawnModelTs,
                            ["modelId"] = spawnModelId
                        };
                    }

                    if (!string.IsNullOrWhiteSpace(firstText))
                    {
                        spawned.LatestTurnStatus = "running";
                        AppendEncryptedMessage(
                            spawned,
                            new JObject
                            {
                                ["role"] = "user",
                                ["content"] = new JObject { ["type"] = "text", ["text"] = firstText }
                            },
                            firstLocalId);
                    }

                    _sessions[newSid] = spawned;

                    var encRes = HappierCrypto.EncryptToBase64(
                        machineEnc,
                        new JObject { ["type"] = "success", ["sessionId"] = newSid });
                    var spawnAck = new JArray(new JObject { ["ok"] = true, ["result"] = encRes });
                    await SendFrameAsync(ws, $"431{spawnAck.ToString(Formatting.None)}", ct);
                }
            }
        }

        if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
    }

    private void SeedDefaultSessions()
    {
        var active = CreateSessionRecord(
            id: "sess-active",
            title: "Build Aiursoft.LightHappier",
            path: "/home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier",
            backend: "agy",
            active: true,
            thinking: false,
            agentStateBytes: 512 * 1024);

        active.PlainMetadata["sessionModelsV1"] = new JObject
        {
            ["v"] = 1,
            ["provider"] = "agy",
            ["updatedAt"] = active.UpdatedAt,
            ["currentModelId"] = "neon",
            ["availableModels"] = new JArray
            {
                new JObject
                {
                    ["id"] = "neon",
                    ["name"] = "Neon",
                    ["description"] = "Fast agentic reasoning model",
                    ["modelOptions"] = new JArray
                    {
                        new JObject { ["id"] = "reasoning_effort", ["name"] = "Reasoning Effort" }
                    }
                },
                new JObject
                {
                    ["id"] = "carbon",
                    ["name"] = "Carbon",
                    ["description"] = "Deep synthesis & architecture model"
                }
            }
        };

        // 1. CLI caveat noise (must be filtered out)
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "<local-command-caveat>internal caveat</local-command-caveat>" }
        });

        // 2. Real user prompt
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "Check why Happier GET /v2/sessions is 29 MB over 4G." }
        });

        // 3. Consecutive ACP tool calls (must collapse into a single tools summary pill)
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "run_command" }
            }
        });
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "run_command" }
            }
        });
        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject { ["type"] = "tool-call", ["name"] = "client_view_file" }
            }
        });

        // 4. Assistant response with rich GFM Markdown, file:// reference, fenced C# block, and trailing <options>
        const string richAgentMessage =
            """
            ### Root Cause Analysis

            Found the bottleneck in [HappierService.cs](file:///home/anduin/Source/Repos/Aiursoft/aspnetcore-web/LightHappier/src/Aiursoft.LightHappier/Services/Happier/HappierService.cs#L120):

            - Upstream `GET /v2/sessions` embeds multi-megabyte `agentState` blobs on every row.
            - LightHappier strips `agentState` completely on the server.

            | Endpoint | Raw Payload | LightHappier |
            | --- | --- | --- |
            | `/v2/sessions` | 29.4 MB | **~2 KB** |

            ```csharp
            public sealed record SessionSummary(string Id, bool Pinned);
            ```

            <options>
            <option>Ship LightHappier</option>
            <option>Run tests</option>
            </options>
            """;

        AppendEncryptedMessage(active, new JObject
        {
            ["role"] = "agent",
            ["content"] = new JObject
            {
                ["type"] = "acp",
                ["data"] = new JObject
                {
                    ["type"] = "message",
                    ["message"] = richAgentMessage
                }
            }
        });

        // Completed turn not yet viewed -> green "ready" dot!
        active.LatestTurnStatus = "completed";
        active.LastViewedSessionSeq = 0;
        _sessions[active.Id] = active;

        var idle = CreateSessionRecord(
            id: "sess-idle",
            title: "Proart Caddy Log Audit",
            path: "/home/anduin/CICI",
            backend: "codex",
            active: false,
            thinking: false);
        AppendEncryptedMessage(idle, new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject { ["type"] = "text", ["text"] = "Inspect recent Caddy latency spikes." }
        });
        // Already read and not working -> "quiet" (NO dot at all!)
        idle.LatestTurnStatus = "completed";
        idle.LastViewedSessionSeq = idle.Seq;
        _sessions[idle.Id] = idle;

        // Hidden system helper session (must be filtered out)
        var sys = CreateSessionRecord(
            id: "sess-system",
            title: "Internal Voice Carrier",
            path: "/tmp/sys",
            backend: "agy",
            active: true,
            thinking: false);
        sys.PlainMetadata["systemSessionV1"] = new JObject { ["v"] = 1, ["key"] = "voice" };
        _sessions[sys.Id] = sys;

        // Archived session (filtered out by default)
        var archived = CreateSessionRecord(
            id: "sess-archived",
            title: "Old Archived Investigation",
            path: "/home/anduin/old",
            backend: "claude",
            active: false,
            thinking: false,
            archivedAt: DateTimeOffset.UtcNow.AddDays(-5).ToUnixTimeMilliseconds());
        _sessions[archived.Id] = archived;
    }

    private FakeSessionRecord CreateSessionRecord(
        string id,
        string title,
        string path,
        string backend,
        bool active,
        bool thinking,
        int agentStateBytes = 1024,
        long? archivedAt = null)
    {
        var dek = Enumerable.Range(0, 32).Select(i => (byte)((i + id.GetHashCode()) & 0xff)).ToArray();
        var envelope = HappierCrypto.SealEncryptedDataKeyEnvelopeV1(dek, _accountPublicKey);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return new FakeSessionRecord
        {
            Id = id,
            Dek = dek,
            DekEnvelopeB64 = Convert.ToBase64String(envelope),
            Seq = 0,
            Active = active,
            Thinking = thinking,
            CreatedAt = now - 600_000,
            UpdatedAt = now,
            MeaningfulActivityAt = now,
            ArchivedAt = archivedAt,
            PlainMetadata = new JObject
            {
                ["summary"] = new JObject { ["text"] = title, ["updatedAt"] = now },
                ["path"] = path,
                ["host"] = "proart-worker",
                ["machineId"] = "machine-proart",
                ["flavor"] = backend,
                ["permissionMode"] = "yolo"
            },
            HugeAgentState = new string('A', agentStateBytes)
        };
    }

    private static void AppendEncryptedMessage(FakeSessionRecord session, JObject plainRecord, string? localId = null)
    {
        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, session.Dek);
        var cipher = HappierCrypto.EncryptToBase64(encCtx, plainRecord);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (session.Messages)
        {
            session.Seq++;
            session.UpdatedAt = now;
            session.MeaningfulActivityAt = now;
            session.Messages.Add(new JObject
            {
                ["id"] = $"msg-{session.Id}-{session.Seq}",
                ["seq"] = session.Seq,
                ["localId"] = localId,
                ["createdAt"] = now,
                ["updatedAt"] = now,
                ["content"] = new JObject
                {
                    ["t"] = "encrypted",
                    ["c"] = cipher
                }
            });
        }
    }

    private static JObject SerializeSessionJson(FakeSessionRecord s)
    {
        var encCtx = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
        return new JObject
        {
            ["id"] = s.Id,
            ["seq"] = s.Seq,
            ["createdAt"] = s.CreatedAt,
            ["updatedAt"] = s.UpdatedAt,
            ["meaningfulActivityAt"] = s.MeaningfulActivityAt ?? s.UpdatedAt,
            ["active"] = s.Active,
            ["activeAt"] = s.UpdatedAt,
            ["archivedAt"] = s.ArchivedAt,
            ["thinking"] = s.Thinking,
            ["lastViewedSessionSeq"] = s.LastViewedSessionSeq.HasValue
                ? new JValue(s.LastViewedSessionSeq.Value)
                : JValue.CreateNull(),
            ["unreadSince"] = s.UnreadSince.HasValue
                ? new JValue(s.UnreadSince.Value)
                : JValue.CreateNull(),
            ["latestTurnStatus"] = s.LatestTurnStatus is null
                ? JValue.CreateNull()
                : new JValue(s.LatestTurnStatus),
            ["lastRuntimeIssue"] = s.HasRuntimeIssue
                ? new JObject { ["kind"] = "error", ["message"] = "Runtime failure" }
                : JValue.CreateNull(),
            ["runtimeActivityState"] = s.RuntimeActivityState is null
                ? JValue.CreateNull()
                : new JValue(s.RuntimeActivityState),
            ["runtimeActivityActiveCount"] = s.RuntimeActivityActiveCount.HasValue
                ? new JValue(s.RuntimeActivityActiveCount.Value)
                : JValue.CreateNull(),
            ["pendingCount"] = s.PendingCount,
            ["pendingBlockedCount"] = s.PendingBlockedCount,
            ["pendingPermissionRequestCount"] = s.PendingPermissionRequestCount,
            ["pendingUserActionRequestCount"] = s.PendingUserActionRequestCount,
            ["encryptionMode"] = "e2ee",
            ["dataEncryptionKey"] = s.DekEnvelopeB64,
            ["metadataVersion"] = s.MetadataVersion,
            ["metadata"] = HappierCrypto.EncryptToBase64(encCtx, s.PlainMetadata),
            ["agentStateVersion"] = 99,
            ["agentState"] = s.HugeAgentState
        };
    }

    private bool IsAuthorized(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        return string.Equals(auth, $"Bearer {Token}", StringComparison.Ordinal);
    }

    private static async Task SendFrameAsync(WebSocket ws, string text, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string?> ReceiveFrameAsync(WebSocket ws, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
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
