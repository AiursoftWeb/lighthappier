using System.Net.WebSockets;
using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierLifecycleService(
    HappierRelayHttpClient relayHttp,
    HappierMetadataService metadataService,
    HappierPinSettingsService pinSettingsService,
    HappierSessionProjector sessionProjector,
    HappierSocketRpcClient socketRpcClient,
    ILogger<HappierLifecycleService> logger) : IScopedDependency
{
    internal async Task<HappierSendMessageResponse> SendMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierSendMessageRequest input,
        CancellationToken ct)
    {
        var validatedAttachments = HappierAttachmentService.ValidateUploadedAttachmentsForSend(input.Attachments);
        var cleanText = (input.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanText) && validatedAttachments.Count == 0)
        {
            throw new HappierApiException("Message text cannot be empty.", "empty_message", 400);
        }

        var composedText = HappierAttachmentService.ComposeUserMessageWithAttachments(cleanText, validatedAttachments);
        var localId = HappierAttachmentService.NormalizeOrCreateMessageLocalId(input.LocalId);

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var permissionMode = !string.IsNullOrWhiteSpace(cachedMeta.PermissionMode)
            ? cachedMeta.PermissionMode
            : cfg.DefaultPermissionMode;

        var msgMeta = new JObject
        {
            ["sentFrom"] = "cli",
            ["source"] = "ui",
            ["permissionMode"] = permissionMode
        };

        if (string.Equals(cachedMeta.OverrideState, "set", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(cachedMeta.OverrideModelId))
        {
            msgMeta["model"] = cachedMeta.OverrideModelId;
        }
        else if (string.Equals(cachedMeta.OverrideState, "cleared", StringComparison.Ordinal) &&
                 cachedMeta.OverrideUpdatedAt > 0)
        {
            msgMeta["model"] = JValue.CreateNull();
        }

        HappierAttachmentService.PopulateAttachmentMetadata(msgMeta, validatedAttachments);

        var record = new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject
            {
                ["type"] = "text",
                ["text"] = composedText
            },
            ["meta"] = msgMeta
        };

        var pendingBody = new JObject
        {
            ["localId"] = localId,
            ["messageRole"] = "user",
            ["requestedAction"] = new JObject
            {
                ["v"] = 1,
                ["kind"] = rawSession.Active ? "steer_if_active" : "send_now"
            }
        };

        if (encCtx.Variant == HappierEncryptionVariant.Plain)
        {
            pendingBody["content"] = new JObject
            {
                ["t"] = "plain",
                ["v"] = record
            };
        }
        else
        {
            pendingBody["ciphertext"] = HappierCrypto.EncryptToBase64(encCtx, record);
        }

        var pendingCount = await relayHttp.PostPendingMessageAsync(cfg, cleanSessionId, pendingBody, ct);

        var deliveryStatus = "queued";
        if (rawSession.Active)
        {
            try
            {
                var wakeParams = encCtx.Variant == HappierEncryptionVariant.Plain
                    ? new JObject { ["protocolVersion"] = 1 }
                    : (JToken)new JValue(HappierCrypto.EncryptToBase64(encCtx, new JObject { ["protocolVersion"] = 1 }));

                var wakeAck = await socketRpcClient.CallRpcAsync(
                    serverUrl: cfg.ServerUrl,
                    token: cfg.Credentials!.Token,
                    method: $"{cleanSessionId}:session.pendingQueue.wake.v1",
                    encodedParams: wakeParams,
                    sessionId: cleanSessionId,
                    timeoutMs: 4000,
                    cancellationToken: ct);
                if (wakeAck.Ok)
                {
                    deliveryStatus = "woken";
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Best-effort pending queue wake skipped for active session {SessionId}.", cleanSessionId);
            }
        }
        else if (!string.IsNullOrWhiteSpace(cachedMeta.MachineId) && !string.IsNullOrWhiteSpace(cachedMeta.Path))
        {
            try
            {
                var machines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
                var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, cachedMeta.MachineId, StringComparison.Ordinal));
                var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, targetMachine?.DataEncryptionKey);

                var backendTarget = cachedMeta.BackendTarget ?? new JObject
                {
                    ["kind"] = "builtInAgent",
                    ["agentId"] = !string.IsNullOrWhiteSpace(cachedMeta.Backend) ? cachedMeta.Backend : cfg.DefaultBackend
                };

                var resumePayload = new JObject
                {
                    ["type"] = "resume-session",
                    ["sessionId"] = cleanSessionId,
                    ["directory"] = cachedMeta.Path,
                    ["backendTarget"] = backendTarget,
                    ["approvedNewDirectoryCreation"] = true,
                    ["initialTranscriptAfterSeq"] = Math.Max(0, rawSession.Seq)
                };

                if (string.Equals(cachedMeta.OverrideState, "set", StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(cachedMeta.OverrideModelId))
                {
                    resumePayload["modelId"] = cachedMeta.OverrideModelId;
                    if (cachedMeta.OverrideUpdatedAt > 0)
                    {
                        resumePayload["modelUpdatedAt"] = cachedMeta.OverrideUpdatedAt;
                    }
                }

                var encodedResume = machineEnc.Variant == HappierEncryptionVariant.Plain
                    ? (JToken)resumePayload
                    : new JValue(HappierCrypto.EncryptToBase64(machineEnc, resumePayload));

                var resumeAck = await CallMachineSpawnRpcWithFallbackAsync(
                    cfg,
                    cachedMeta.MachineId,
                    encodedResume,
                    timeoutMs: 15000,
                    ct);
                if (resumeAck.Ok)
                {
                    deliveryStatus = "resumed";
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Best-effort session resume failed for inactive session {SessionId}.", cleanSessionId);
            }
        }

        return new HappierSendMessageResponse
        {
            Ok = true,
            LocalId = localId,
            DeliveryStatus = deliveryStatus,
            PendingCount = pendingCount
        };
    }

    internal async Task<HappierSpawnSessionResponse> SpawnSessionAsync(
        ResolvedHappierConfig cfg,
        HappierSpawnSessionRequest input,
        CancellationToken ct)
    {
        var directory = input.Directory.Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new HappierApiException("Workspace directory is required.", "invalid_directory", 400);
        }

        var rawMachines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
        var validMachines = rawMachines
            .Where(m => m.RevokedAt is null or <= 0 && string.IsNullOrWhiteSpace(m.ReplacedByMachineId))
            .ToList();

        if (validMachines.Count == 0)
        {
            throw new HappierApiException("No active Happier machines are registered on this account.", "no_machines", 503);
        }

        var requestedMachineId = !string.IsNullOrWhiteSpace(input.MachineId)
            ? input.MachineId.Trim()
            : !string.IsNullOrWhiteSpace(cfg.DefaultMachineId)
                ? cfg.DefaultMachineId
                : null;

        var machine = !string.IsNullOrWhiteSpace(requestedMachineId)
            ? validMachines.FirstOrDefault(m => string.Equals(m.Id, requestedMachineId, StringComparison.Ordinal))
            : validMachines.OrderByDescending(m => m.Active).ThenByDescending(m => m.ActiveAt).FirstOrDefault();

        if (machine is null)
        {
            throw new HappierApiException($"Machine '{requestedMachineId}' was not found.", "machine_not_found", 404);
        }

        var backend = !string.IsNullOrWhiteSpace(input.Backend)
            ? input.Backend.Trim()
            : cfg.DefaultBackend;
        var permissionMode = !string.IsNullOrWhiteSpace(input.PermissionMode)
            ? input.PermissionMode.Trim()
            : cfg.DefaultPermissionMode;

        var spawnNonce = Guid.NewGuid().ToString();
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var spawnPayload = new JObject
        {
            ["directory"] = directory,
            ["spawnNonce"] = spawnNonce,
            ["machineId"] = machine.Id,
            ["backendTarget"] = new JObject
            {
                ["kind"] = "builtInAgent",
                ["agentId"] = backend
            },
            ["permissionMode"] = permissionMode,
            ["permissionModeUpdatedAt"] = nowMs,
            ["approvedNewDirectoryCreation"] = true
        };

        var requestedModelId = input.ModelId?.Trim();
        if (!string.IsNullOrWhiteSpace(requestedModelId) &&
            !string.Equals(requestedModelId, "default", StringComparison.OrdinalIgnoreCase))
        {
            spawnPayload["modelId"] = requestedModelId;
            spawnPayload["modelUpdatedAt"] = nowMs;
        }

        var initialMessage = input.InitialMessage?.Trim();
        if (!string.IsNullOrWhiteSpace(initialMessage))
        {
            spawnPayload["pendingFirstInput"] = new JObject
            {
                ["text"] = initialMessage,
                ["localId"] = HappierTranscriptExtractor.CreateSpawnPendingFirstInputLocalId(spawnNonce)
            };
        }

        var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, machine.DataEncryptionKey);
        var encodedSpawn = machineEnc.Variant == HappierEncryptionVariant.Plain
            ? (JToken)spawnPayload
            : new JValue(HappierCrypto.EncryptToBase64(machineEnc, spawnPayload));

        var rpcAck = await CallMachineSpawnRpcWithFallbackAsync(
            cfg,
            machine.Id,
            encodedSpawn,
            timeoutMs: 25000,
            ct);

        if (!rpcAck.Ok)
        {
            throw new HappierApiException(
                rpcAck.Error ?? "Machine daemon failed to spawn session.",
                rpcAck.ErrorCode ?? "spawn_rpc_failed",
                502);
        }

        var spawnResultToken = machineEnc.Variant == HappierEncryptionVariant.Plain
            ? HappierValueParsing.ParseLooseJson(rpcAck.Result)
            : HappierCrypto.DecryptFromBase64(machineEnc, rpcAck.Result) ?? HappierValueParsing.ParseLooseJson(rpcAck.Result);

        var sessionId = ExtractSpawnedSessionId(spawnResultToken, out var isPending, out var spawnError);
        if (!string.IsNullOrWhiteSpace(spawnError))
        {
            throw new HappierApiException(spawnError, "spawn_rejected", 502);
        }

        if (string.IsNullOrWhiteSpace(sessionId) && isPending)
        {
            sessionId = await PollPendingSpawnSessionIdAsync(cfg, machine.Id, machineEnc, spawnNonce, ct);
        }

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new HappierApiException("Daemon accepted spawn request but did not return a session ID.", "spawn_missing_session_id", 502);
        }

        HappierSessionSummaryDto? createdSummary = null;
        var pinnedMap = pinSettingsService.GetCachedPinnedOrderMap();
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, sessionId, ct);
                (createdSummary, _) = sessionProjector.BuildSessionSummary(cfg, rawSession, pinnedMap, includeAvailableModels: true);
                break;
            }
            catch (HappierApiException ex) when (ex.StatusCode == 404 && attempt < 11)
            {
                await Task.Delay(350, ct);
            }
        }

        return new HappierSpawnSessionResponse
        {
            Ok = true,
            SessionId = sessionId,
            Session = createdSummary
        };
    }

    internal async Task<HappierAbortSessionResponse> AbortSessionAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        CancellationToken ct)
    {
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var emptyPayload = new JObject();
        var encodedParams = encCtx.Variant == HappierEncryptionVariant.Plain
            ? (JToken)emptyPayload
            : new JValue(HappierCrypto.EncryptToBase64(encCtx, emptyPayload));

        var ack = await socketRpcClient.CallRpcAsync(
            serverUrl: cfg.ServerUrl,
            token: cfg.Credentials!.Token,
            method: $"{cleanSessionId}:abort",
            encodedParams: encodedParams,
            sessionId: cleanSessionId,
            timeoutMs: 10000,
            cancellationToken: ct);

        if (!ack.Ok)
        {
            var statusCode = HappierValueParsing.IsMethodUnavailable(ack) ? 409 : 502;
            throw new HappierApiException(
                ack.Error ?? "Session runner could not abort the active turn (runner may already be idle or offline).",
                ack.ErrorCode ?? "abort_rpc_failed",
                statusCode);
        }

        RawSessionRow latestRow;
        try
        {
            latestRow = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Refreshing session {SessionId} after abort failed; returning optimistic idle summary.", cleanSessionId);
            latestRow = rawSession with { Thinking = false };
        }

        var (updatedSummary, _) = sessionProjector.BuildSessionSummary(
            cfg,
            latestRow,
            pinSettingsService.GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return new HappierAbortSessionResponse
        {
            Ok = true,
            Session = updatedSummary
        };
    }

    internal async Task<HappierSetArchiveResponse> SetSessionArchiveAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierSetArchiveRequest input,
        CancellationToken ct)
    {
        var targetArchived = input.Archived
                             ?? throw new HappierApiException("Archived flag is required.", "invalid_request", 400);

        var attemptResult = await relayHttp.TryPostArchiveMutationAsync(cfg, cleanSessionId, targetArchived, ct);

        var stoppedActiveRunner = false;
        if (targetArchived && attemptResult.Conflict)
        {
            var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
            var meta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
            var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

            await RequestActiveSessionStopAsync(cfg, cleanSessionId, meta, encCtx, ct);
            stoppedActiveRunner = true;

            var archivedAfterStop = false;
            for (var retry = 0; retry < 16; retry++)
            {
                if (retry > 0)
                {
                    await Task.Delay(250, ct);
                }

                attemptResult = await relayHttp.TryPostArchiveMutationAsync(cfg, cleanSessionId, targetArchived: true, ct);
                if (!attemptResult.Conflict)
                {
                    archivedAfterStop = true;
                    break;
                }
            }

            if (!archivedAfterStop)
            {
                throw new HappierApiException(
                    "Session stop was requested, but the session is still active on the Happier server. Please retry archiving in a moment.",
                    "session_active",
                    409);
            }
        }

        var fallbackArchivedAt = targetArchived
            ? attemptResult.ArchivedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            : (long?)null;

        var latestRow = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        if (targetArchived && latestRow.ArchivedAt is null or <= 0)
        {
            latestRow = latestRow with { ArchivedAt = fallbackArchivedAt };
        }
        else if (!targetArchived && latestRow.ArchivedAt is > 0)
        {
            latestRow = latestRow with { ArchivedAt = null };
        }

        var (updatedSummary, _) = sessionProjector.BuildSessionSummary(
            cfg,
            latestRow,
            pinSettingsService.GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return new HappierSetArchiveResponse
        {
            Ok = true,
            Archived = updatedSummary.Archived,
            ArchivedAt = updatedSummary.ArchivedAt,
            StoppedActiveRunner = stoppedActiveRunner,
            Session = updatedSummary
        };
    }

    private async Task<HappierRpcEnvelope> CallMachineSpawnRpcWithFallbackAsync(
        ResolvedHappierConfig cfg,
        string machineId,
        JToken encodedParams,
        int timeoutMs,
        CancellationToken ct)
    {
        var first = await socketRpcClient.CallRpcAsync(
            serverUrl: cfg.ServerUrl,
            token: cfg.Credentials!.Token,
            method: $"{machineId}:spawn-happy-session.provider-safe.v1",
            encodedParams: encodedParams,
            sessionId: null,
            timeoutMs: timeoutMs,
            cancellationToken: ct);

        if (first.Ok || !HappierValueParsing.IsMethodUnavailable(first))
        {
            return first;
        }

        return await socketRpcClient.CallRpcAsync(
            serverUrl: cfg.ServerUrl,
            token: cfg.Credentials.Token,
            method: $"{machineId}:spawn-happy-session",
            encodedParams: encodedParams,
            sessionId: null,
            timeoutMs: timeoutMs,
            cancellationToken: ct);
    }

    private async Task<string?> PollPendingSpawnSessionIdAsync(
        ResolvedHappierConfig cfg,
        string machineId,
        HappierEncryptionContext machineEnc,
        string spawnNonce,
        CancellationToken ct)
    {
        var reqObj = new JObject { ["spawnNonce"] = spawnNonce };
        var encodedReq = machineEnc.Variant == HappierEncryptionVariant.Plain
            ? (JToken)reqObj
            : new JValue(HappierCrypto.EncryptToBase64(machineEnc, reqObj));

        for (var attempt = 0; attempt < 24; attempt++)
        {
            await Task.Delay(500, ct);
            var ack = await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{machineId}:daemon.spawnSession.resolve",
                encodedParams: encodedReq,
                sessionId: null,
                timeoutMs: 8000,
                cancellationToken: ct);

            if (!ack.Ok)
            {
                if (HappierValueParsing.IsMethodUnavailable(ack))
                {
                    return null;
                }

                continue;
            }

            var resolved = machineEnc.Variant == HappierEncryptionVariant.Plain
                ? HappierValueParsing.ParseLooseJson(ack.Result)
                : HappierCrypto.DecryptFromBase64(machineEnc, ack.Result) ?? HappierValueParsing.ParseLooseJson(ack.Result);

            if (resolved is JObject obj)
            {
                var sid = obj["sessionId"]?.Value<string>()?.Trim();
                if (!string.IsNullOrWhiteSpace(sid))
                {
                    return sid;
                }

                var status = obj["status"]?.Value<string>();
                if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(obj["type"]?.Value<string>(), "error", StringComparison.OrdinalIgnoreCase))
                {
                    var err = obj["errorMessage"]?.Value<string>() ?? obj["error"]?.Value<string>() ?? "Daemon failed to resolve spawned session.";
                    throw new HappierApiException(err, "spawn_resolve_failed", 502);
                }
            }
        }

        return null;
    }

    private static string? ExtractSpawnedSessionId(JToken? token, out bool isPending, out string? errorMessage)
    {
        isPending = false;
        errorMessage = null;

        if (token is not JObject obj)
        {
            errorMessage = "Invalid spawn response from machine daemon.";
            return null;
        }

        var type = obj["type"]?.Value<string>();
        var successFlag = obj["success"]?.Value<bool>();
        var sessionId = obj["sessionId"]?.Value<string>()?.Trim();

        if (!string.IsNullOrWhiteSpace(sessionId) &&
            (string.Equals(type, "success", StringComparison.OrdinalIgnoreCase) || successFlag == true || type is null))
        {
            return sessionId;
        }

        var status = obj["status"]?.Value<string>();
        var sessionIdStatus = obj["sessionIdStatus"]?.Value<string>();
        if (string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(sessionIdStatus, "pending", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(type, "success", StringComparison.OrdinalIgnoreCase))
        {
            isPending = true;
            return null;
        }

        errorMessage = obj["errorMessage"]?.Value<string>()
                       ?? obj["error"]?.Value<string>()
                       ?? "Failed to spawn session.";
        return null;
    }

    private async Task RequestActiveSessionStopAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        CachedSessionMetadata meta,
        HappierEncryptionContext sessionEncCtx,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(meta.MachineId))
        {
            try
            {
                var machines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
                var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, meta.MachineId, StringComparison.Ordinal));
                var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, targetMachine?.DataEncryptionKey);

                var stopPayload = new JObject { ["sessionId"] = cleanSessionId };
                var encodedStop = machineEnc.Variant == HappierEncryptionVariant.Plain
                    ? (JToken)stopPayload
                    : new JValue(HappierCrypto.EncryptToBase64(machineEnc, stopPayload));

                var authorization = new JObject
                {
                    ["kind"] = "session.write",
                    ["sessionId"] = cleanSessionId
                };

                var stopAck = await socketRpcClient.CallRpcAsync(
                    serverUrl: cfg.ServerUrl,
                    token: cfg.Credentials!.Token,
                    method: $"{meta.MachineId}:stop-session",
                    encodedParams: encodedStop,
                    sessionId: null,
                    timeoutMs: 10000,
                    cancellationToken: ct,
                    authorization: authorization);

                if (stopAck.Ok)
                {
                    var stopResult = machineEnc.Variant == HappierEncryptionVariant.Plain
                        ? HappierValueParsing.ParseLooseJson(stopAck.Result)
                        : HappierCrypto.DecryptFromBase64(machineEnc, stopAck.Result) ?? HappierValueParsing.ParseLooseJson(stopAck.Result);
                    var innerFailed = stopResult is JObject resObj &&
                                      (resObj["ok"]?.Value<bool>() == false ||
                                       !string.IsNullOrWhiteSpace(resObj["error"]?.Value<string>()));
                    if (!innerFailed)
                    {
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HappierApiException or WebSocketException or HttpRequestException or TimeoutException or TaskCanceledException)
            {
                logger.LogDebug(ex, "Machine stop-session RPC failed for session {SessionId}; falling back to session killSession.", cleanSessionId);
            }
        }

        try
        {
            var emptyPayload = new JObject();
            var encodedKill = sessionEncCtx.Variant == HappierEncryptionVariant.Plain
                ? (JToken)emptyPayload
                : new JValue(HappierCrypto.EncryptToBase64(sessionEncCtx, emptyPayload));

            var killAck = await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{cleanSessionId}:killSession",
                encodedParams: encodedKill,
                sessionId: cleanSessionId,
                timeoutMs: 8000,
                cancellationToken: ct);

            if (killAck.Ok)
            {
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HappierApiException or WebSocketException or HttpRequestException or TimeoutException or TaskCanceledException)
        {
            logger.LogDebug(ex, "Fallback killSession RPC failed for active session {SessionId}.", cleanSessionId);
        }

        throw new HappierApiException(
            "Cannot archive an active session because its runner could not be stopped.",
            "session_active",
            409);
    }
}
