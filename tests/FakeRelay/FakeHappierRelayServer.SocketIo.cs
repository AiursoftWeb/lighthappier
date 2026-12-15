using System.Net.WebSockets;
using System.Text;
using Aiursoft.LightHappier.Services.Happier;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Tests.FakeRelay;

public sealed partial class FakeHappierRelayServer
{
    private void MapSocketIoEndpoint(WebApplication app)
    {
        app.Map("/v1/updates/", async ctx =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await HandleSocketIoRpcSessionAsync(ws, ctx.RequestAborted);
        });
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

            if (frame.StartsWith("42", StringComparison.Ordinal))
            {
                var bracketIdx = frame.IndexOf('[');
                if (bracketIdx <= 2)
                {
                    continue;
                }

                var ackId = frame[2..bracketIdx];
                var arr = JArray.Parse(frame[bracketIdx..]);
                var eventName = arr[0].Value<string>();
                var reqPayload = (JObject)arr[1];

                if (string.Equals(eventName, "update-metadata", StringComparison.Ordinal))
                {
                    await HandleUpdateMetadataSocketEventAsync(ws, ackId, reqPayload, connectedSessionId, ct);
                    continue;
                }

                await HandleRpcMethodSocketEventAsync(ws, ackId, reqPayload, connectedSessionId, ct);
            }
        }

        if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
    }

    private async Task HandleUpdateMetadataSocketEventAsync(
        WebSocket ws,
        string ackId,
        JObject reqPayload,
        string? connectedSessionId,
        CancellationToken ct)
    {
        if (SimulateSocketMetadataUnavailable)
        {
            var errAck = new JArray(new JObject { ["result"] = "error" });
            await SendFrameAsync(ws, $"43{ackId}{errAck.ToString(Formatting.None)}", ct);
            return;
        }

        var sid = reqPayload["sid"]?.Value<string>() ?? connectedSessionId ?? string.Empty;
        if (!_sessions.TryGetValue(sid, out var s))
        {
            var notFoundAck = new JArray(new JObject { ["result"] = "error" });
            await SendFrameAsync(ws, $"43{ackId}{notFoundAck.ToString(Formatting.None)}", ct);
            return;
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
            await SendFrameAsync(ws, $"43{ackId}{mismatchAck.ToString(Formatting.None)}", ct);
            return;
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

        if (SimulateRunnerImmediateModelApply &&
            s.Active &&
            decrypted["sessionConfigOptionOverridesV1"] is JObject cfgOvRoot &&
            cfgOvRoot["overrides"] is JObject cfgOverrides &&
            decrypted["sessionConfigOptionsV1"] is JObject cfgState &&
            cfgState["configOptions"] is JArray cfgArr)
        {
            var maxTs = cfgState["updatedAt"]?.Value<long>() ?? 0;
            foreach (var opt in cfgArr.OfType<JObject>())
            {
                var optId = opt["id"]?.Value<string>();
                if (string.IsNullOrWhiteSpace(optId) || cfgOverrides[optId] is not JObject entry)
                {
                    continue;
                }

                var entryTs = entry["updatedAt"]?.Value<long>() ?? 0;
                if (entryTs >= maxTs && entry["value"] is { Type: not JTokenType.Null } valToken)
                {
                    opt["currentValue"] = valToken.DeepClone();
                    maxTs = Math.Max(maxTs, entryTs + 1);
                }
            }

            cfgState["updatedAt"] = maxTs;
        }

        if (SimulateRunnerImmediateModelApply &&
            s.Active &&
            decrypted["sessionModeOverrideV1"] is JObject modeOv &&
            decrypted["sessionModesV1"] is JObject modeState)
        {
            var modeOvTs = modeOv["updatedAt"]?.Value<long>() ?? 0;
            var desiredMode = modeOv["modeId"]?.Type == JTokenType.String ? modeOv["modeId"]!.Value<string>() : null;
            if (!string.IsNullOrWhiteSpace(desiredMode))
            {
                modeState["currentModeId"] = desiredMode;
                modeState["updatedAt"] = Math.Max(modeState["updatedAt"]?.Value<long>() ?? 0, modeOvTs + 1);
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
        await SendFrameAsync(ws, $"43{ackId}{successAck.ToString(Formatting.None)}", ct);
    }

    private async Task HandleRpcMethodSocketEventAsync(
        WebSocket ws,
        string ackId,
        JObject reqPayload,
        string? connectedSessionId,
        CancellationToken ct)
    {
        var method = reqPayload["method"]!.Value<string>()!;
        var rawParams = reqPayload["params"]?.Value<string>();

        if (method.Contains(":daemon.bulkTransfer.", StringComparison.Ordinal))
        {
            var bulkAck = HandleBulkTransferRpc(method, rawParams, connectedSessionId);
            await SendFrameAsync(ws, $"43{ackId}{bulkAck.ToString(Formatting.None)}", ct);
            return;
        }

        if (SimulateProviderSafeUnsupported &&
            method.EndsWith(":spawn-happy-session.provider-safe.v1", StringComparison.Ordinal))
        {
            var notFoundAck = new JArray(new JObject
            {
                ["ok"] = false,
                ["error"] = "RPC method not found",
                ["errorCode"] = "RPC_METHOD_NOT_FOUND"
            });
            await SendFrameAsync(ws, $"43{ackId}{notFoundAck.ToString(Formatting.None)}", ct);
            return;
        }

        if (method.EndsWith(":session.permission.respondToOccurrence.v1", StringComparison.Ordinal) ||
            method.EndsWith(":session.structuredQuestion.respond.v1", StringComparison.Ordinal) ||
            method.EndsWith(":permission", StringComparison.Ordinal))
        {
            await HandleSessionPermissionOrQuestionRpcAsync(ws, method, rawParams, connectedSessionId, ct);
            return;
        }

        if (method.EndsWith(":session.pendingQueue.wake.v1", StringComparison.Ordinal))
        {
            var s = _sessions[connectedSessionId!];
            var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            var decWake = HappierCrypto.DecryptFromBase64(sEnc, rawParams);
            RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, decWake));

            var wakeRes = HappierCrypto.EncryptToBase64(sEnc, new JObject { ["woken"] = true });
            var ack = new JArray(new JObject { ["ok"] = true, ["result"] = wakeRes });
            await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
            return;
        }

        if (method.EndsWith(":session.pendingInput.interruptAndRun", StringComparison.Ordinal))
        {
            if (SimulateInterruptAndRunUnsupported)
            {
                var unavailableAck = new JArray(new JObject
                {
                    ["ok"] = false,
                    ["error"] = "RPC method not available",
                    ["errorCode"] = "RPC_METHOD_NOT_AVAILABLE"
                });
                await SendFrameAsync(ws, $"43{ackId}{unavailableAck.ToString(Formatting.None)}", ct);
                return;
            }

            var sid = connectedSessionId ?? method.Split(':')[0];
            var s = _sessions[sid];
            var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
            var decInterrupt = HappierCrypto.DecryptFromBase64(sEnc, rawParams) as JObject;
            Assert.IsNotNull(decInterrupt, "interruptAndRun RPC ciphertext failed AES-256-GCM decryption.");
            RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, (JObject)decInterrupt.DeepClone()));

            if (!string.IsNullOrWhiteSpace(SimulateInterruptAndRunErrorStatus))
            {
                var errPayload = HappierCrypto.EncryptToBase64(sEnc, new JObject
                {
                    ["ok"] = false,
                    ["status"] = SimulateInterruptAndRunErrorStatus,
                    ["errorCode"] = SimulateInterruptAndRunErrorStatus,
                    ["error"] = $"Interrupt rejected: {SimulateInterruptAndRunErrorStatus}"
                });
                var errAck = new JArray(new JObject { ["ok"] = true, ["result"] = errPayload });
                await SendFrameAsync(ws, $"43{ackId}{errAck.ToString(Formatting.None)}", ct);
                return;
            }

            var targetLocalId = decInterrupt["localId"]?.Value<string>() ?? string.Empty;
            FakePendingMessageRecord? popped;
            lock (s.PendingQueue)
            {
                popped = s.PendingQueue.FirstOrDefault(x => string.Equals(x.LocalId, targetLocalId, StringComparison.Ordinal));
                if (popped is not null)
                {
                    s.PendingQueue.Remove(popped);
                    RecomputePendingQueueCounts(s);
                }
            }

            if (popped is not null &&
                HappierCrypto.DecryptFromBase64(sEnc, popped.Ciphertext) is JObject plainMsg)
            {
                AppendEncryptedMessage(s, plainMsg, popped.LocalId);
            }

            var intRes = HappierCrypto.EncryptToBase64(sEnc, new JObject
            {
                ["ok"] = true,
                ["status"] = "interrupted",
                ["localId"] = targetLocalId
            });
            var ack = new JArray(new JObject { ["ok"] = true, ["result"] = intRes });
            await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
            return;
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
            await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
            return;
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
                await SendFrameAsync(ws, $"43{ackId}{notFoundAck.ToString(Formatting.None)}", ct);
                return;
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
            await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
            return;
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
            await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
            return;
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
                await SendFrameAsync(ws, $"43{ackId}{ack.ToString(Formatting.None)}", ct);
                return;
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

            if (decSpawn?["permissionMode"]?.Value<string>() is { Length: > 0 } spawnPerm)
            {
                spawned.PlainMetadata["permissionMode"] = spawnPerm;
                if (decSpawn["permissionModeUpdatedAt"]?.Value<long>() is > 0 and var permTs)
                {
                    spawned.PlainMetadata["permissionModeUpdatedAt"] = permTs;
                }
            }

            if (decSpawn?["agentModeId"]?.Value<string>() is { Length: > 0 } spawnModeId)
            {
                var modeTs = decSpawn["agentModeUpdatedAt"]?.Value<long>() ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                spawned.PlainMetadata["sessionModeOverrideV1"] = new JObject
                {
                    ["v"] = 1,
                    ["updatedAt"] = modeTs,
                    ["modeId"] = spawnModeId
                };
            }

            if (decSpawn?["sessionConfigOptionOverrides"] is JObject spawnCfgOv)
            {
                spawned.PlainMetadata["sessionConfigOptionOverridesV1"] = spawnCfgOv.DeepClone();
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
            await SendFrameAsync(ws, $"43{ackId}{spawnAck.ToString(Formatting.None)}", ct);
        }
    }

    private async Task HandleSessionPermissionOrQuestionRpcAsync(
        WebSocket ws,
        string method,
        string? rawParams,
        string? connectedSessionId,
        CancellationToken ct)
    {
        if ((SimulateOccurrencePermissionV1Unsupported &&
             method.EndsWith(":session.permission.respondToOccurrence.v1", StringComparison.Ordinal)) ||
            (SimulateStructuredQuestionV1Unsupported &&
             method.EndsWith(":session.structuredQuestion.respond.v1", StringComparison.Ordinal)))
        {
            var unavailableAck = new JArray(new JObject
            {
                ["ok"] = false,
                ["error"] = "RPC method not available",
                ["errorCode"] = "RPC_METHOD_NOT_AVAILABLE"
            });
            await SendFrameAsync(ws, $"431{unavailableAck.ToString(Formatting.None)}", ct);
            return;
        }

        var sid = connectedSessionId ?? method.Split(':')[0];
        var s = _sessions[sid];
        var sEnc = new HappierEncryptionContext(HappierEncryptionVariant.DataKey, s.Dek);
        var decObj = HappierCrypto.DecryptFromBase64(sEnc, rawParams) as JObject;
        Assert.IsNotNull(decObj, $"Session permission/question RPC ({method}) failed AES-256-GCM decryption.");
        RpcCalls.Enqueue(new RecordedRpcCall(method, connectedSessionId, (JObject)decObj.DeepClone()));

        var reqId = decObj["id"]?.Value<string>() ?? string.Empty;
        var reqOcc = decObj["occurrenceId"]?.Value<string>();
        var requestsObj = s.PlainAgentState?["requests"] as JObject;
        var completedObj = s.PlainAgentState?["completedRequests"] as JObject;
        var entry = requestsObj?[reqId] as JObject;

        var entryOcc = entry?["occurrenceId"]?.Value<string>();
        var occMismatch = !string.IsNullOrWhiteSpace(reqOcc) &&
                          !string.IsNullOrWhiteSpace(entryOcc) &&
                          !string.Equals(reqOcc, entryOcc, StringComparison.Ordinal);

        if (entry is null || occMismatch)
        {
            var notFoundPayload = HappierCrypto.EncryptToBase64(sEnc, new JObject
            {
                ["ok"] = false,
                ["errorCode"] = "permission_request_not_found",
                ["errorMessage"] = "Pending permission request was not found.",
                ["requestId"] = reqId
            });
            var errAck = new JArray(new JObject { ["ok"] = true, ["result"] = notFoundPayload });
            await SendFrameAsync(ws, $"431{errAck.ToString(Formatting.None)}", ct);
            return;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var completedRecord = new JObject
        {
            ["tool"] = entry["tool"],
            ["completedAt"] = now,
            ["status"] = decObj["approved"]?.Value<bool>() == false ? "denied" : "approved"
        };
        if (!string.IsNullOrWhiteSpace(entryOcc))
        {
            completedRecord["occurrenceId"] = entryOcc;
        }

        if (decObj["decision"] is not null)
        {
            completedRecord["decision"] = decObj["decision"];
        }

        if (decObj["structuredAnswersV1"] is not null)
        {
            completedRecord["structuredAnswersV1"] = decObj["structuredAnswersV1"];
        }

        if (decObj["answers"] is not null)
        {
            completedRecord["answers"] = decObj["answers"];
        }

        requestsObj!.Remove(reqId);
        completedObj![reqId] = completedRecord;
        s.AgentStateVersion++;
        s.UpdatedAt = now;
        RecomputePendingRequestCounts(s);

        var okPayload = HappierCrypto.EncryptToBase64(sEnc, new JObject { ["ok"] = true });
        var ack = new JArray(new JObject { ["ok"] = true, ["result"] = okPayload });
        await SendFrameAsync(ws, $"431{ack.ToString(Formatting.None)}", ct);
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
}
