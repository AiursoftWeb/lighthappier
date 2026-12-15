using System.Net.WebSockets;
using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierLifecycleService(
    HappierRelayHttpClient relayHttp,
    HappierMetadataService metadataService,
    HappierPinSettingsService pinSettingsService,
    HappierPendingRequestService pendingRequestService,
    HappierSessionProjector sessionProjector,
    HappierSocketRpcClient socketRpcClient,
    ILogger<HappierLifecycleService> logger) : IScopedDependency
{
    private static readonly HashSet<string> AllowedPendingActionKinds = new(StringComparer.Ordinal)
    {
        "enqueue",
        "steer_if_active",
        "steer_now",
        "send_now"
    };

    internal async Task<HappierSendMessageResponse> SendMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierSendMessageRequest input,
        CancellationToken ct)
    {
        var accountPrefs = pinSettingsService.GetCachedSessionListPreferences();
        var validatedAttachments = HappierAttachmentService.ValidateUploadedAttachmentsForSend(
            input.Attachments,
            accountPrefs.AttachmentMaxFileBytes,
            accountPrefs.AttachmentWorkspaceRelativeDir);
        var cleanText = (input.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanText) && validatedAttachments.Count == 0)
        {
            throw new HappierApiException("Message text cannot be empty.", "empty_message", 400);
        }

        var composedText = HappierAttachmentService.ComposeUserMessageWithAttachments(cleanText, validatedAttachments);
        var localId = HappierAttachmentService.NormalizeOrCreateMessageLocalId(input.LocalId);

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct, includeAgentState: true);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        HappierSteerCapabilitiesDto? steerCapabilities = null;
        if (rawSession.Active && rawSession.ArchivedAt is null or <= 0)
        {
            var agentSnapshot = pendingRequestService.GetPendingRequestsSnapshot(rawSession, encCtx);
            steerCapabilities = agentSnapshot.SteerCapabilities;
        }

        var (requestedActionKind, deliveryIntent) = ResolveSendActionAndIntent(
            rawSession,
            input.SendMode,
            cleanText,
            steerCapabilities,
            accountPrefs);

        var permissionMode = !string.IsNullOrWhiteSpace(cachedMeta.PermissionMode)
            ? cachedMeta.PermissionMode
            : cfg.DefaultPermissionMode;

        var msgMeta = new JObject
        {
            ["sentFrom"] = "web",
            ["source"] = "ui",
            ["permissionMode"] = permissionMode,
            ["happierDeliveryIntentV1"] = deliveryIntent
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
                ["kind"] = requestedActionKind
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
            var isBusy = rawSession.Thinking ||
                         string.Equals(rawSession.LatestTurnStatus, "running", StringComparison.OrdinalIgnoreCase);

            if (string.Equals(requestedActionKind, "send_now", StringComparison.Ordinal) && isBusy)
            {
                var (interrupted, unsupported) = await TryInterruptAndRunRpcAsync(cfg, cleanSessionId, localId, encCtx, ct);
                if (interrupted)
                {
                    deliveryStatus = "interrupted";
                }
                else
                {
                    if (unsupported)
                    {
                        await TryBestEffortAbortAsync(cfg, cleanSessionId, encCtx, ct);
                    }

                    if (await TryWakePendingQueueAsync(cfg, cleanSessionId, encCtx, ct))
                    {
                        deliveryStatus = unsupported ? "interrupted" : "woken";
                    }
                }
            }
            else if (await TryWakePendingQueueAsync(cfg, cleanSessionId, encCtx, ct))
            {
                deliveryStatus = "woken";
            }
        }
        else if (!string.IsNullOrWhiteSpace(cachedMeta.MachineId) && !string.IsNullOrWhiteSpace(cachedMeta.Path))
        {
            if (await TryResumeInactiveSessionAsync(cfg, cleanSessionId, rawSession, cachedMeta, ct))
            {
                deliveryStatus = "resumed";
            }
        }

        return new HappierSendMessageResponse
        {
            Ok = true,
            LocalId = localId,
            DeliveryStatus = deliveryStatus,
            RequestedAction = requestedActionKind,
            PendingCount = pendingCount
        };
    }

    internal static (string RequestedActionKind, string DeliveryIntent) ResolveSendActionAndIntent(
        RawSessionRow rawSession,
        string? rawSendMode,
        string cleanText,
        HappierSteerCapabilitiesDto? steerCapabilities,
        HappierSessionListPreferences accountPrefs)
    {
        if (!rawSession.Active)
        {
            return ("send_now", "default");
        }

        var isNonSteerable = HappierValueParsing.IsNonSteerablePromptPayload(cleanText);
        var steerAllowed = !isNonSteerable &&
                           (steerCapabilities is null ||
                            (steerCapabilities.InFlightSteerSupported &&
                             steerCapabilities.InFlightSteerAvailable &&
                             !steerCapabilities.ControlledByUser));

        var normalizedMode = rawSendMode?.Trim().ToLowerInvariant();
        if (string.Equals(normalizedMode, "queue", StringComparison.Ordinal))
        {
            return ("enqueue", "explicit_pending");
        }

        if (string.Equals(normalizedMode, "interrupt", StringComparison.Ordinal))
        {
            return ("send_now", "interrupt");
        }

        if (string.Equals(normalizedMode, "steer", StringComparison.Ordinal))
        {
            return steerAllowed
                ? ("steer_if_active", "explicit_immediate")
                : ("enqueue", "explicit_pending");
        }

        // Auto mode follows synced account preferences (sessionMessageSendMode + sessionBusySteerSendPolicy)
        if (string.Equals(accountPrefs.DefaultBusySendBehavior, "interrupt", StringComparison.Ordinal))
        {
            return ("send_now", "interrupt");
        }

        if (string.Equals(accountPrefs.DefaultBusySendBehavior, "wait_for_turn", StringComparison.Ordinal))
        {
            return ("enqueue", "default");
        }

        return steerAllowed
            ? ("steer_if_active", "default")
            : ("enqueue", "default");
    }

    internal async Task<List<HappierPendingMessageDto>> FetchAndDecryptPendingMessagesAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        var rawRows = await relayHttp.FetchPendingMessagesAsync(cfg, cleanSessionId, ct);
        var customDir = pinSettingsService.GetCachedSessionListPreferences().AttachmentWorkspaceRelativeDir;
        return DecryptPendingRows(rawRows, encCtx, customDir);
    }

    internal async Task<HappierPendingMessagesResponse> ListPendingMessagesAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        CancellationToken ct)
    {
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);
        var items = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return BuildPendingMessagesResponse(items);
    }

    internal async Task<HappierPendingMessagesResponse> UpdatePendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanLocalId,
        string newText,
        CancellationToken ct)
    {
        var trimmed = newText.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new HappierApiException("Pending message text cannot be empty.", "empty_message", 400);
        }

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var rawRows = await relayHttp.FetchPendingMessagesAsync(cfg, cleanSessionId, ct);
        var existingRow = rawRows.FirstOrDefault(r => string.Equals(r.LocalId, cleanLocalId, StringComparison.Ordinal))
                          ?? throw new HappierApiException("Pending message was not found or has already been delivered.", "not_found", 404);

        JObject record;
        if (HappierTranscriptExtractor.DecryptTranscriptContent(existingRow.Content, encCtx) is JObject existingObj)
        {
            record = (JObject)existingObj.DeepClone();
            var customDir = pinSettingsService.GetCachedSessionListPreferences().AttachmentWorkspaceRelativeDir;
            var (_, existingAttachments) = HappierAttachmentService.ExtractUserMessageAndAttachments(existingObj, customDir);
            var composedText = trimmed;
            if (existingAttachments.Count > 0)
            {
                var uploadedInputs = existingAttachments
                    .Where(a => !string.IsNullOrWhiteSpace(a.Path) && !string.IsNullOrWhiteSpace(a.Sha256))
                    .Select(a => new HappierUploadedAttachmentInput
                    {
                        Name = a.Name,
                        Path = a.Path,
                        MimeType = a.MimeType,
                        SizeBytes = a.SizeBytes,
                        Sha256 = a.Sha256!
                    })
                    .ToList();
                if (uploadedInputs.Count > 0)
                {
                    composedText = HappierAttachmentService.ComposeUserMessageWithAttachments(trimmed, uploadedInputs);
                }
            }

            record["role"] = "user";
            record["content"] = new JObject
            {
                ["type"] = "text",
                ["text"] = composedText
            };
        }
        else
        {
            record = new JObject
            {
                ["role"] = "user",
                ["content"] = new JObject
                {
                    ["type"] = "text",
                    ["text"] = trimmed
                },
                ["meta"] = new JObject
                {
                    ["sentFrom"] = "web",
                    ["source"] = "ui",
                    ["permissionMode"] = !string.IsNullOrWhiteSpace(cachedMeta.PermissionMode)
                        ? cachedMeta.PermissionMode
                        : cfg.DefaultPermissionMode
                }
            };
        }

        var patchBody = new JObject
        {
            ["messageRole"] = "user"
        };
        if (encCtx.Variant == HappierEncryptionVariant.Plain)
        {
            patchBody["content"] = new JObject
            {
                ["t"] = "plain",
                ["v"] = record
            };
        }
        else
        {
            patchBody["ciphertext"] = HappierCrypto.EncryptToBase64(encCtx, record);
        }

        await relayHttp.PatchPendingMessageAsync(cfg, cleanSessionId, cleanLocalId, patchBody, ct);
        var updatedItems = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return BuildPendingMessagesResponse(updatedItems);
    }

    internal async Task<HappierPendingMessagesResponse> UpdatePendingMessageActionAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanLocalId,
        string rawAction,
        CancellationToken ct)
    {
        var normalizedAction = rawAction.Trim().ToLowerInvariant();
        if (!AllowedPendingActionKinds.Contains(normalizedAction))
        {
            throw new HappierApiException(
                "Action must be 'enqueue', 'steer_if_active', 'steer_now', or 'send_now'.",
                "invalid_pending_action",
                400);
        }

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        await relayHttp.PatchPendingRequestedActionAsync(cfg, cleanSessionId, cleanLocalId, normalizedAction, ct);

        if (rawSession.Active)
        {
            await TryWakePendingQueueAsync(cfg, cleanSessionId, encCtx, ct);
        }
        else if (string.Equals(normalizedAction, "send_now", StringComparison.Ordinal) &&
                 !string.IsNullOrWhiteSpace(cachedMeta.MachineId) &&
                 !string.IsNullOrWhiteSpace(cachedMeta.Path))
        {
            await TryResumeInactiveSessionAsync(cfg, cleanSessionId, rawSession, cachedMeta, ct);
        }

        var updatedItems = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return BuildPendingMessagesResponse(updatedItems);
    }

    internal async Task<HappierPendingMessagesResponse> DeletePendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanLocalId,
        CancellationToken ct)
    {
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        await relayHttp.DeletePendingMessageAsync(cfg, cleanSessionId, cleanLocalId, ct);
        var updatedItems = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return BuildPendingMessagesResponse(updatedItems);
    }

    internal async Task<HappierInterruptAndRunResponse> InterruptAndRunPendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanLocalId,
        CancellationToken ct)
    {
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        if (!rawSession.Active)
        {
            var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
            await relayHttp.PatchPendingRequestedActionAsync(cfg, cleanSessionId, cleanLocalId, "send_now", ct);
            if (!string.IsNullOrWhiteSpace(cachedMeta.MachineId) && !string.IsNullOrWhiteSpace(cachedMeta.Path))
            {
                await TryResumeInactiveSessionAsync(cfg, cleanSessionId, rawSession, cachedMeta, ct);
            }

            var afterResume = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
            return new HappierInterruptAndRunResponse
            {
                Ok = true,
                Status = "resumed",
                FallbackUsed = true,
                PendingMessages = afterResume
            };
        }

        var payload = new JObject
        {
            ["sessionId"] = cleanSessionId,
            ["localId"] = cleanLocalId
        };
        var encodedParams = encCtx.Variant == HappierEncryptionVariant.Plain
            ? (JToken)payload
            : new JValue(HappierCrypto.EncryptToBase64(encCtx, payload));

        HappierRpcEnvelope ack;
        try
        {
            ack = await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{cleanSessionId}:session.pendingInput.interruptAndRun",
                encodedParams: encodedParams,
                sessionId: cleanSessionId,
                timeoutMs: 12000,
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or TimeoutException or TaskCanceledException)
        {
            logger.LogWarning(ex, "interruptAndRun RPC transport failure for session {SessionId}.", cleanSessionId);
            throw new HappierApiException("Failed to reach live session runner.", "runner_unreachable", 502);
        }

        if (ack.Ok)
        {
            var decoded = DecodeSessionRpcResult(ack.Result, encCtx);
            if (decoded is JObject resObj)
            {
                var innerOk = resObj["ok"]?.Value<bool>() != false;
                var innerStatus = resObj["status"]?.Value<string>()?.Trim() ?? (innerOk ? "interrupted" : "interrupt_failed");
                if (innerOk)
                {
                    var items = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
                    return new HappierInterruptAndRunResponse
                    {
                        Ok = true,
                        Status = innerStatus,
                        PendingMessages = items
                    };
                }

                if (!string.Equals(innerStatus, "unsupported", StringComparison.OrdinalIgnoreCase))
                {
                    var errCode = resObj["errorCode"]?.Value<string>()?.Trim() ?? innerStatus;
                    var errMsg = resObj["error"]?.Value<string>()?.Trim()
                                 ?? $"Runner could not interrupt and run queued message ({innerStatus}).";
                    var httpStatus = innerStatus is "stale_state" or "not_safe" or "no_live_terminal" ? 409 : 502;
                    throw new HappierApiException(errMsg, errCode, httpStatus);
                }
            }
            else
            {
                var items = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
                return new HappierInterruptAndRunResponse
                {
                    Ok = true,
                    Status = "interrupted",
                    PendingMessages = items
                };
            }
        }
        else if (!HappierValueParsing.IsMethodUnavailable(ack))
        {
            throw new HappierApiException(
                ack.Error ?? "Failed to interrupt active turn for queued message.",
                ack.ErrorCode ?? "interrupt_and_run_failed",
                502);
        }

        // Clean fallback for older runners without session.pendingInput.interruptAndRun:
        // promote to send_now, best-effort abort current turn, and wake pending queue.
        await relayHttp.PatchPendingRequestedActionAsync(cfg, cleanSessionId, cleanLocalId, "send_now", ct);
        await TryBestEffortAbortAsync(cfg, cleanSessionId, encCtx, ct);
        await TryWakePendingQueueAsync(cfg, cleanSessionId, encCtx, ct);

        var remaining = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return new HappierInterruptAndRunResponse
        {
            Ok = true,
            Status = "interrupted",
            FallbackUsed = true,
            PendingMessages = remaining
        };
    }

    internal async Task<HappierPendingMessagesResponse> RecoverBlockedPendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanLocalId,
        string rawAction,
        CancellationToken ct)
    {
        var normalized = rawAction.Trim().ToLowerInvariant();
        var segment = normalized switch
        {
            "send_as_new" or "send-as-new" => "send-as-new",
            "dismiss" => "dismiss",
            _ => throw new HappierApiException(
                "Recovery action must be 'send_as_new' or 'dismiss'.",
                "invalid_recovery_action",
                400)
        };

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        await relayHttp.PostPendingDeliveryRecoveryAsync(cfg, cleanSessionId, cleanLocalId, segment, ct);

        if (string.Equals(segment, "send-as-new", StringComparison.Ordinal) && rawSession.Active)
        {
            await TryWakePendingQueueAsync(cfg, cleanSessionId, encCtx, ct);
        }

        var updatedItems = await FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        return BuildPendingMessagesResponse(updatedItems);
    }

    private async Task<bool> TryWakePendingQueueAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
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
            return wakeAck.Ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Best-effort pending queue wake skipped for active session {SessionId}.", cleanSessionId);
            return false;
        }
    }

    private async Task<(bool Interrupted, bool Unsupported)> TryInterruptAndRunRpcAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string localId,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        try
        {
            var payload = new JObject
            {
                ["sessionId"] = cleanSessionId,
                ["localId"] = localId
            };
            var encoded = encCtx.Variant == HappierEncryptionVariant.Plain
                ? (JToken)payload
                : new JValue(HappierCrypto.EncryptToBase64(encCtx, payload));

            var ack = await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{cleanSessionId}:session.pendingInput.interruptAndRun",
                encodedParams: encoded,
                sessionId: cleanSessionId,
                timeoutMs: 8000,
                cancellationToken: ct);

            if (!ack.Ok)
            {
                return (false, HappierValueParsing.IsMethodUnavailable(ack));
            }

            var decoded = DecodeSessionRpcResult(ack.Result, encCtx);
            if (decoded is JObject resObj && resObj["ok"]?.Value<bool>() == false)
            {
                var status = resObj["status"]?.Value<string>()?.Trim();
                return (false, string.Equals(status, "unsupported", StringComparison.OrdinalIgnoreCase));
            }

            return (true, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Best-effort interruptAndRun RPC skipped for active session {SessionId}.", cleanSessionId);
            return (false, false);
        }
    }

    private async Task TryBestEffortAbortAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        try
        {
            var emptyPayload = new JObject();
            var encoded = encCtx.Variant == HappierEncryptionVariant.Plain
                ? (JToken)emptyPayload
                : new JValue(HappierCrypto.EncryptToBase64(encCtx, emptyPayload));

            await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{cleanSessionId}:abort",
                encodedParams: encoded,
                sessionId: cleanSessionId,
                timeoutMs: 6000,
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Best-effort abort fallback skipped for session {SessionId}.", cleanSessionId);
        }
    }

    private async Task<bool> TryResumeInactiveSessionAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        RawSessionRow rawSession,
        CachedSessionMetadata cachedMeta,
        CancellationToken ct)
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

            if (!string.IsNullOrWhiteSpace(cachedMeta.VendorResumeId))
            {
                resumePayload["resume"] = cachedMeta.VendorResumeId;
            }

            if (cachedMeta.AgentRuntimeDescriptorV1 is not null)
            {
                resumePayload["agentRuntimeDescriptorV1"] = cachedMeta.AgentRuntimeDescriptorV1.DeepClone();
            }

            if (!string.IsNullOrWhiteSpace(cachedMeta.PermissionMode))
            {
                resumePayload["permissionMode"] = cachedMeta.PermissionMode;
                if (cachedMeta.PermissionModeUpdatedAt > 0)
                {
                    resumePayload["permissionModeUpdatedAt"] = cachedMeta.PermissionModeUpdatedAt;
                }
            }

            if (!string.IsNullOrWhiteSpace(cachedMeta.AgentModeId))
            {
                resumePayload["agentModeId"] = cachedMeta.AgentModeId;
                if (cachedMeta.AgentModeUpdatedAt > 0)
                {
                    resumePayload["agentModeUpdatedAt"] = cachedMeta.AgentModeUpdatedAt;
                }
            }

            if (!string.IsNullOrWhiteSpace(cachedMeta.TranscriptStorage))
            {
                resumePayload["transcriptStorage"] = cachedMeta.TranscriptStorage;
            }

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
            return resumeAck.Ok;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Best-effort session resume failed for inactive session {SessionId}.", cleanSessionId);
            return false;
        }
    }

    private static JToken? DecodeSessionRpcResult(string? rawResult, HappierEncryptionContext encCtx)
    {
        if (string.IsNullOrWhiteSpace(rawResult))
        {
            return null;
        }

        return encCtx.Variant == HappierEncryptionVariant.Plain
            ? HappierValueParsing.ParseLooseJson(rawResult)
            : HappierCrypto.DecryptFromBase64(encCtx, rawResult) ?? HappierValueParsing.ParseLooseJson(rawResult);
    }

    private static List<HappierPendingMessageDto> DecryptPendingRows(
        IReadOnlyList<RawPendingMessageRow> rawRows,
        HappierEncryptionContext encCtx,
        string? customWorkspaceRelativeDir)
    {
        var items = new List<HappierPendingMessageDto>(rawRows.Count);
        foreach (var row in rawRows.OrderBy(r => r.Position).ThenBy(r => r.CreatedAt))
        {
            if (string.Equals(row.Status, "discarded", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.MessageRole) &&
                !string.Equals(row.MessageRole, "user", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var decrypted = HappierTranscriptExtractor.DecryptTranscriptContent(row.Content, encCtx) as JObject;
            string text;
            List<HappierAttachmentDto>? attachments = null;
            var decryptFailed = false;

            if (decrypted is not null)
            {
                var (cleanText, parsedAttachments) = HappierAttachmentService.ExtractUserMessageAndAttachments(
                    decrypted,
                    customWorkspaceRelativeDir);
                text = cleanText;
                if (parsedAttachments.Count > 0)
                {
                    attachments = parsedAttachments;
                }
            }
            else
            {
                text = string.Empty;
                decryptFailed = true;
            }

            items.Add(new HappierPendingMessageDto
            {
                LocalId = row.LocalId,
                Text = text,
                Attachments = attachments,
                Status = row.Status,
                DeliveryState = row.DeliveryState,
                DeliveryBlockedReason = row.DeliveryBlockedReason,
                DeliveryStatus = row.DeliveryStatus,
                RequestedAction = !string.IsNullOrWhiteSpace(row.RequestedActionKind)
                    ? row.RequestedActionKind!
                    : "enqueue",
                Position = row.Position,
                CreatedAt = row.CreatedAt,
                UpdatedAt = row.UpdatedAt,
                DecryptFailed = decryptFailed
            });
        }

        return items;
    }

    private static HappierPendingMessagesResponse BuildPendingMessagesResponse(List<HappierPendingMessageDto> items)
    {
        var blockedCount = items.Count(i => string.Equals(i.DeliveryState, "blocked", StringComparison.OrdinalIgnoreCase));
        return new HappierPendingMessagesResponse
        {
            Ok = true,
            PendingMessages = items,
            PendingCount = items.Count,
            PendingBlockedCount = blockedCount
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
        var rawPermissionMode = !string.IsNullOrWhiteSpace(input.PermissionMode)
            ? input.PermissionMode.Trim()
            : cfg.DefaultPermissionMode;
        var permissionMode = HappierMetadataService.NormalizePermissionMode(rawPermissionMode) ?? rawPermissionMode;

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

        var configOverrides = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input.ConfigOptions is { Count: > 0 })
        {
            foreach (var (rawKey, rawVal) in input.ConfigOptions)
            {
                var k = rawKey.Trim();
                var v = rawVal.Trim();
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v) && k.Length <= 128 && v.Length <= 256)
                {
                    configOverrides[k] = v;
                }
            }
        }

        var requestedModelId = input.ModelId?.Trim();
        if (!string.IsNullOrWhiteSpace(requestedModelId) &&
            !string.Equals(requestedModelId, "default", StringComparison.OrdinalIgnoreCase))
        {
            var knownBackendModels = metadataService.ResolveAvailableModels(backend, []);
            var (normalizedModelId, extractedEffort) = HappierMetadataService.SplitLegacyFamilyEffortModelId(
                requestedModelId,
                knownBackendModels);
            if (!string.IsNullOrWhiteSpace(extractedEffort))
            {
                var effortKey = string.Equals(backend, "agy", StringComparison.OrdinalIgnoreCase)
                    ? "thought_level"
                    : "reasoning_effort";
                if (!configOverrides.ContainsKey("thought_level") &&
                    !configOverrides.ContainsKey("reasoning_effort"))
                {
                    configOverrides[effortKey] = extractedEffort;
                }

                requestedModelId = normalizedModelId;
            }

            spawnPayload["modelId"] = requestedModelId;
            spawnPayload["modelUpdatedAt"] = nowMs;
        }

        var requestedModeId = input.AgentModeId?.Trim();
        if (!string.IsNullOrWhiteSpace(requestedModeId) &&
            !string.Equals(requestedModeId, "default", StringComparison.OrdinalIgnoreCase))
        {
            spawnPayload["agentModeId"] = requestedModeId;
            spawnPayload["agentModeUpdatedAt"] = nowMs;
        }

        if (configOverrides.Count > 0)
        {
            var overridesObj = new JObject();
            foreach (var (cfgKey, cfgVal) in configOverrides)
            {
                overridesObj[cfgKey] = new JObject
                {
                    ["updatedAt"] = nowMs,
                    ["value"] = cfgVal
                };
            }

            spawnPayload["sessionConfigOptionOverrides"] = new JObject
            {
                ["v"] = 1,
                ["updatedAt"] = nowMs,
                ["overrides"] = overridesObj
            };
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
