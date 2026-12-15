using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierService(
    HappierConfigResolver configResolver,
    HappierRelayHttpClient relayHttp,
    HappierPinSettingsService pinSettingsService,
    HappierMetadataService metadataService,
    HappierSessionProjector sessionProjector,
    HappierLifecycleService lifecycleService,
    HappierAttachmentService attachmentService,
    HappierPendingRequestService pendingRequestService) : IScopedDependency
{
    public const int MaxAttachmentSizeBytes = HappierAttachmentService.MaxAttachmentSizeBytes;
    public static string CreateSpawnPendingFirstInputLocalId(string spawnNonce) =>
        HappierTranscriptExtractor.CreateSpawnPendingFirstInputLocalId(spawnNonce);

    public static (string CleanText, List<string> Options) ExtractTrailingOptions(string? text) =>
        HappierTranscriptExtractor.ExtractTrailingOptions(text);

    public static void ApplyModelOverrideToMetadata(JObject metaObj, string? desiredModelId, long desiredUpdatedAt) =>
        HappierMetadataService.ApplyModelOverrideToMetadata(metaObj, desiredModelId, desiredUpdatedAt);

    public Task<HappierStatusResponse> GetStatusAsync() =>
        configResolver.GetStatusAsync();

    public async Task<HappierSessionListResponse> ListSessionsAsync(
        int limit = 60,
        bool includeArchived = false,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.ResolveRuntimeConfigAsync();
        if (cfg.Credentials is null)
        {
            return new HappierSessionListResponse
            {
                Configured = false,
                ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Sessions = []
            };
        }

        var clampedLimit = Math.Clamp(limit, 1, 100);
        var upstreamLimit = Math.Clamp(clampedLimit + 20, 30, 140);

        var rawRowsTask = relayHttp.FetchRawSessionsListAsync(cfg, upstreamLimit, ct);
        var archivedRowsTask = includeArchived
            ? relayHttp.FetchRawArchivedSessionsListAsync(cfg, upstreamLimit, ct)
            : Task.FromResult<List<RawSessionRow>>([]);
        var pinnedOrderTask = pinSettingsService.FetchPinnedSessionOrderAsync(cfg, ct);
        var listPrefsTask = pinSettingsService.FetchSessionListPreferencesAsync(cfg, ct);
        await Task.WhenAll(rawRowsTask, archivedRowsTask, pinnedOrderTask, listPrefsTask);
        var listPrefs = await listPrefsTask;

        var ordered = sessionProjector.ProjectAndOrderSessions(
            cfg,
            await rawRowsTask,
            await archivedRowsTask,
            await pinnedOrderTask,
            clampedLimit,
            includeArchived,
            listPrefs.OrderingMode);

        metadataService.CacheRecentDirectories(ordered);

        return new HappierSessionListResponse
        {
            Configured = true,
            ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            OrderingMode = listPrefs.OrderingMode,
            WorkingIndicatorStyle = listPrefs.WorkingIndicatorStyle,
            MessageSendMode = listPrefs.MessageSendMode,
            BusySteerSendPolicy = listPrefs.BusySteerSendPolicy,
            DefaultBusySendBehavior = listPrefs.DefaultBusySendBehavior,
            AttachmentMaxFileBytes = listPrefs.AttachmentMaxFileBytes,
            Sessions = ordered
        };
    }

    public async Task<HappierSetReadStateResponse> SetSessionReadStateAsync(
        string sessionId,
        HappierSetReadStateRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);

        var rawState = input.State.Trim().ToLowerInvariant();
        if (rawState is not ("read" or "unread"))
        {
            throw new HappierApiException("Read state must be 'read' or 'unread'.", "invalid_read_state", 400);
        }

        var (appliedState, lastViewedSeq) = await relayHttp.PostReadStateAsync(cfg, cleanSessionId, rawState, ct);
        return new HappierSetReadStateResponse
        {
            Ok = true,
            State = appliedState,
            LastViewedSessionSeq = lastViewedSeq
        };
    }

    public async Task<HappierSetPinResponse> SetSessionPinAsync(
        string sessionId,
        HappierSetPinRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await pinSettingsService.SetSessionPinAsync(cfg, cleanSessionId, input.Pinned, ct);
    }

    public async Task<HappierRenameSessionResponse> RenameSessionAsync(
        string sessionId,
        HappierRenameSessionRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);

        var cleanTitle = input.Title.Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            throw new HappierApiException("Session title cannot be empty.", "empty_title", 400);
        }

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var (newVersion, _) = await metadataService.PatchSessionMetadataViaHttpAsync(
            cfg,
            cleanSessionId,
            rawSession,
            encCtx,
            metaObj =>
            {
                metaObj["summary"] = new JObject
                {
                    ["text"] = cleanTitle,
                    ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
            },
            "Failed to decrypt existing session metadata; aborting rename to prevent data loss.",
            ct);

        return new HappierRenameSessionResponse
        {
            Ok = true,
            Title = cleanTitle,
            MetadataVersion = newVersion
        };
    }

    public async Task<HappierSetModelResponse> SetSessionModelAsync(
        string sessionId,
        HappierSetModelRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);

        var cleanModelId = input.ModelId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModelId, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModelId = string.Empty;
        }

        var (transport, latestVersion, updatedSummary) = await MutateSessionMetadataWithSocketFallbackAsync(
            cfg,
            cleanSessionId,
            metaObj => HappierMetadataService.ApplyModelOverrideToMetadata(
                metaObj,
                cleanModelId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            "Failed to decrypt existing session metadata; aborting model switch to prevent data loss.",
            ct);

        return new HappierSetModelResponse
        {
            Ok = true,
            CurrentModelId = updatedSummary.CurrentModelId,
            ModelPendingSync = updatedSummary.ModelPendingSync,
            Transport = transport,
            MetadataVersion = latestVersion,
            Session = updatedSummary
        };
    }

    public async Task<HappierSetConfigOptionResponse> SetSessionConfigOptionAsync(
        string sessionId,
        HappierSetConfigOptionRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanConfigId = input.ConfigId.Trim();
        if (string.IsNullOrWhiteSpace(cleanConfigId))
        {
            throw new HappierApiException("Config option ID is required.", "invalid_config_option", 400);
        }

        var appliedConfigId = cleanConfigId;
        var (transport, latestVersion, updatedSummary) = await MutateSessionMetadataWithSocketFallbackAsync(
            cfg,
            cleanSessionId,
            metaObj => appliedConfigId = HappierMetadataService.ApplyConfigOptionOverrideToMetadata(
                metaObj,
                cleanConfigId,
                input.Value,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            "Failed to decrypt existing session metadata; aborting config option update to prevent data loss.",
            ct);

        var matchedOption = updatedSummary.ConfigOptions?
            .FirstOrDefault(o => string.Equals(o.Id, appliedConfigId, StringComparison.Ordinal));

        return new HappierSetConfigOptionResponse
        {
            Ok = true,
            ConfigId = appliedConfigId,
            Value = matchedOption?.CurrentValue ?? (string.IsNullOrWhiteSpace(input.Value) ? null : input.Value.Trim()),
            PendingSync = matchedOption?.PendingSync ?? false,
            Transport = transport,
            MetadataVersion = latestVersion,
            Session = updatedSummary
        };
    }

    public async Task<HappierSetSessionModeResponse> SetSessionModeAsync(
        string sessionId,
        HappierSetSessionModeRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);

        var cleanModeId = input.ModeId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModeId, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModeId = string.Empty;
        }

        var (transport, latestVersion, updatedSummary) = await MutateSessionMetadataWithSocketFallbackAsync(
            cfg,
            cleanSessionId,
            metaObj => HappierMetadataService.ApplySessionModeOverrideToMetadata(
                metaObj,
                cleanModeId,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            "Failed to decrypt existing session metadata; aborting session mode update to prevent data loss.",
            ct);

        return new HappierSetSessionModeResponse
        {
            Ok = true,
            CurrentSessionModeId = updatedSummary.CurrentSessionModeId,
            SessionModePendingSync = updatedSummary.SessionModePendingSync,
            Transport = transport,
            MetadataVersion = latestVersion,
            Session = updatedSummary
        };
    }

    public async Task<HappierSetPermissionModeResponse> SetSessionPermissionModeAsync(
        string sessionId,
        HappierSetPermissionModeRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);

        var canonicalMode = HappierMetadataService.NormalizePermissionMode(input.PermissionMode);
        if (string.IsNullOrWhiteSpace(canonicalMode))
        {
            throw new HappierApiException(
                "Permission mode must be 'default', 'read-only', 'safe-yolo', 'yolo', or 'plan'.",
                "invalid_permission_mode",
                400);
        }

        long appliedUpdatedAt = 0;
        var (transport, latestVersion, updatedSummary) = await MutateSessionMetadataWithSocketFallbackAsync(
            cfg,
            cleanSessionId,
            metaObj => appliedUpdatedAt = HappierMetadataService.ApplyPermissionModeToMetadata(
                metaObj,
                canonicalMode,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            "Failed to decrypt existing session metadata; aborting permission mode update to prevent data loss.",
            ct);

        return new HappierSetPermissionModeResponse
        {
            Ok = true,
            PermissionMode = updatedSummary.PermissionMode,
            PermissionModeUpdatedAt = appliedUpdatedAt,
            Transport = transport,
            MetadataVersion = latestVersion,
            Session = updatedSummary
        };
    }

    private async Task<(string Transport, int MetadataVersion, HappierSessionSummaryDto Summary)>
        MutateSessionMetadataWithSocketFallbackAsync(
            ResolvedHappierConfig cfg,
            string cleanSessionId,
            Action<JObject> mutateMetadata,
            string decryptFailureMessage,
            CancellationToken ct)
    {
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        string transport;
        int finalVersion;
        string finalWireMetadata;

        var socketOutcome = await metadataService.TryUpdateSessionMetadataViaSocketAsync(
            cfg,
            cleanSessionId,
            rawSession,
            encCtx,
            mutateMetadata,
            ct);

        if (socketOutcome.Succeeded)
        {
            transport = "socket";
            finalVersion = socketOutcome.NewVersion;
            finalWireMetadata = socketOutcome.NewWireMetadata;
        }
        else
        {
            var refreshed = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
            (finalVersion, finalWireMetadata) = await metadataService.PatchSessionMetadataViaHttpAsync(
                cfg,
                cleanSessionId,
                refreshed,
                encCtx,
                mutateMetadata,
                decryptFailureMessage,
                ct);
            transport = "http-patch";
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
        catch
        {
            latestRow = rawSession with
            {
                MetadataVersion = finalVersion,
                Metadata = finalWireMetadata
            };
        }

        metadataService.InvalidateSessionMetadataVersions(
            cleanSessionId,
            rawSession.MetadataVersion,
            finalVersion,
            latestRow.MetadataVersion);

        var (updatedSummary, _) = sessionProjector.BuildSessionSummary(
            cfg,
            latestRow,
            pinSettingsService.GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return (transport, latestRow.MetadataVersion, updatedSummary);
    }

    public async Task<HappierMessagesResponse> GetRecentMessagesAsync(
        string sessionId,
        int limit = 12,
        int? afterSeq = null,
        int? beforeSeq = null,
        int? refreshFromSeq = null,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var clampedLimit = Math.Clamp(limit, 1, 50);

        var includeAgentState = !beforeSeq.HasValue;
        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct, includeAgentState);
        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        List<HappierPendingRequestDto> pendingRequests = [];
        HappierSteerCapabilitiesDto? steerCapabilities = null;
        var effectiveRow = rawSession;
        if (includeAgentState)
        {
            var snapshot = pendingRequestService.GetPendingRequestsSnapshot(rawSession, encCtx);
            pendingRequests = snapshot.Requests.ToList();
            steerCapabilities = snapshot.SteerCapabilities;
            if (pendingRequests.Count > 0 || (snapshot.ParsedAgentState && !rawSession.HasProjectedPendingCounts))
            {
                effectiveRow = HappierPendingRequestService.ReconcileRowWithPendingRequests(
                    rawSession,
                    pendingRequests,
                    inspectedAgentState: snapshot.ParsedAgentState);
            }
        }

        var (sessionSummary, _) = sessionProjector.BuildSessionSummary(
            cfg,
            effectiveRow,
            pinSettingsService.GetCachedPinnedOrderMap(),
            includeAvailableModels: true,
            steerCapabilities: steerCapabilities);

        var shouldFetchPendingMessages = !beforeSeq.HasValue &&
                                         (rawSession.PendingCount > 0 ||
                                          rawSession.PendingBlockedCount > 0 ||
                                          !afterSeq.HasValue);

        Task<List<HappierPendingMessageDto>>? pendingMessagesTask = null;
        if (shouldFetchPendingMessages)
        {
            pendingMessagesTask = FetchPendingMessagesBestEffortAsync(cfg, cleanSessionId, encCtx, ct);
        }

        var shouldTailRefresh = afterSeq.HasValue &&
                                refreshFromSeq.HasValue &&
                                refreshFromSeq.Value > 0 &&
                                rawSession.Seq > 0;

        // Fast-path delta poll: when upstream session seq hasn't advanced and no in-place tail refresh is requested, zero message fetches needed!
        if (afterSeq.HasValue && !shouldTailRefresh && rawSession.Seq <= afterSeq.Value)
        {
            var pendingMessages = pendingMessagesTask is not null
                ? await pendingMessagesTask
                : [];
            return new HappierMessagesResponse
            {
                Session = sessionSummary,
                Messages = [],
                PendingRequests = pendingRequests,
                PendingMessages = pendingMessages,
                LatestSeq = Math.Max(afterSeq.Value, rawSession.Seq),
                OldestSeq = null,
                HasOlder = false
            };
        }

        if (afterSeq.HasValue)
        {
            var rawDeltaRows = new List<RawTranscriptRow>();
            var cursor = Math.Max(0, afterSeq.Value);
            if (shouldTailRefresh)
            {
                var maxKnownSeq = Math.Max(afterSeq.Value, rawSession.Seq);
                var minAllowedRefreshSeq = Math.Max(1, maxKnownSeq - 30);
                var clampedRefreshSeq = Math.Clamp(refreshFromSeq!.Value, minAllowedRefreshSeq, maxKnownSeq);
                cursor = Math.Max(0, Math.Min(cursor, clampedRefreshSeq - 1));
            }
            for (var pageIdx = 0; pageIdx < 3; pageIdx++)
            {
                var pageUrl = $"{cfg.ServerUrl}/v1/sessions/{Uri.EscapeDataString(cleanSessionId)}/messages?afterSeq={cursor}&limit=100";
                var (rows, hasMore, nextAfterSeq) = await relayHttp.FetchMessagesPageAsync(pageUrl, cfg.Credentials!.Token, ct);
                rawDeltaRows.AddRange(rows);
                if (!hasMore || nextAfterSeq is null || nextAfterSeq.Value <= cursor)
                {
                    break;
                }

                cursor = nextAfterSeq.Value;
            }

            var orderedDelta = rawDeltaRows.OrderBy(r => r.Seq).ToList();
            var latestSeq = orderedDelta.Count > 0
                ? Math.Max(rawSession.Seq, orderedDelta[^1].Seq)
                : Math.Max(rawSession.Seq, afterSeq.Value);
            var accountPrefs = pinSettingsService.GetCachedSessionListPreferences();
            var collapsedDelta = HappierTranscriptExtractor.ExtractAndCollapseMessages(
                orderedDelta,
                encCtx,
                accountPrefs.AttachmentWorkspaceRelativeDir);
            var pendingMessages = pendingMessagesTask is not null
                ? await pendingMessagesTask
                : [];

            return new HappierMessagesResponse
            {
                Session = sessionSummary,
                Messages = collapsedDelta,
                PendingRequests = pendingRequests,
                PendingMessages = pendingMessages,
                LatestSeq = latestSeq,
                OldestSeq = collapsedDelta.Count > 0 ? collapsedDelta[0].Seq : null,
                HasOlder = false
            };
        }

        var scanLimit = Math.Clamp(clampedLimit * 8, 48, 200);
        var query = $"limit={scanLimit}";
        if (beforeSeq.HasValue && beforeSeq.Value > 0)
        {
            query += $"&beforeSeq={beforeSeq.Value}";
        }

        var windowUrl = $"{cfg.ServerUrl}/v1/sessions/{Uri.EscapeDataString(cleanSessionId)}/messages?{query}";
        var (windowRows, upstreamHasMore, _) = await relayHttp.FetchMessagesPageAsync(windowUrl, cfg.Credentials!.Token, ct);

        var orderedAsc = windowRows.OrderBy(r => r.Seq).ToList();
        var windowLatestSeq = beforeSeq.HasValue
            ? rawSession.Seq
            : Math.Max(rawSession.Seq, orderedAsc.Count > 0 ? orderedAsc[^1].Seq : 0);

        var windowAccountPrefs = pinSettingsService.GetCachedSessionListPreferences();
        var allCollapsed = HappierTranscriptExtractor.ExtractAndCollapseMessages(
            orderedAsc,
            encCtx,
            windowAccountPrefs.AttachmentWorkspaceRelativeDir);
        var trimmed = allCollapsed.Count > clampedLimit;
        var window = trimmed
            ? allCollapsed.Skip(allCollapsed.Count - clampedLimit).ToList()
            : allCollapsed;

        int? oldestSeq = window.Count > 0
            ? window[0].Seq
            : orderedAsc.Count > 0 ? orderedAsc[0].Seq : null;

        List<HappierPendingMessageDto>? windowPendingMessages = pendingMessagesTask is not null
            ? await pendingMessagesTask
            : null;

        return new HappierMessagesResponse
        {
            Session = sessionSummary,
            Messages = window,
            PendingRequests = pendingRequests,
            PendingMessages = windowPendingMessages,
            LatestSeq = windowLatestSeq,
            OldestSeq = oldestSeq,
            HasOlder = upstreamHasMore || trimmed
        };
    }

    private async Task<List<HappierPendingMessageDto>> FetchPendingMessagesBestEffortAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        try
        {
            return await lifecycleService.FetchAndDecryptPendingMessagesAsync(cfg, cleanSessionId, encCtx, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HappierApiException ex) when (ex.StatusCode == 404)
        {
            return [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    public async Task<HappierPendingMessagesResponse> ListPendingMessagesAsync(
        string sessionId,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await lifecycleService.ListPendingMessagesAsync(cfg, cleanSessionId, ct);
    }

    public async Task<HappierPendingMessagesResponse> UpdatePendingMessageAsync(
        string sessionId,
        string localId,
        HappierUpdatePendingMessageRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanLocalId = HappierValueParsing.RequireLocalId(localId);
        return await lifecycleService.UpdatePendingMessageAsync(cfg, cleanSessionId, cleanLocalId, input.Text, ct);
    }

    public async Task<HappierPendingMessagesResponse> UpdatePendingMessageActionAsync(
        string sessionId,
        string localId,
        HappierUpdatePendingActionRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanLocalId = HappierValueParsing.RequireLocalId(localId);
        return await lifecycleService.UpdatePendingMessageActionAsync(cfg, cleanSessionId, cleanLocalId, input.Action, ct);
    }

    public async Task<HappierPendingMessagesResponse> DeletePendingMessageAsync(
        string sessionId,
        string localId,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanLocalId = HappierValueParsing.RequireLocalId(localId);
        return await lifecycleService.DeletePendingMessageAsync(cfg, cleanSessionId, cleanLocalId, ct);
    }

    public async Task<HappierInterruptAndRunResponse> InterruptAndRunPendingMessageAsync(
        string sessionId,
        string localId,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanLocalId = HappierValueParsing.RequireLocalId(localId);
        return await lifecycleService.InterruptAndRunPendingMessageAsync(cfg, cleanSessionId, cleanLocalId, ct);
    }

    public async Task<HappierPendingMessagesResponse> RecoverBlockedPendingMessageAsync(
        string sessionId,
        string localId,
        HappierRecoverPendingRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanLocalId = HappierValueParsing.RequireLocalId(localId);
        return await lifecycleService.RecoverBlockedPendingMessageAsync(cfg, cleanSessionId, cleanLocalId, input.Action, ct);
    }

    public async Task<HappierRespondRequestResponse> RespondToPendingRequestAsync(
        string sessionId,
        string requestId,
        HappierRespondRequestInput input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var cleanRequestId = HappierValueParsing.RequireRequestId(requestId);
        return await pendingRequestService.RespondToRequestAsync(cfg, cleanSessionId, cleanRequestId, input, ct);
    }

    public async Task<HappierSendMessageResponse> SendMessageAsync(
        string sessionId,
        HappierSendMessageRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await lifecycleService.SendMessageAsync(cfg, cleanSessionId, input, ct);
    }

    public async Task<HappierUploadAttachmentResponse> UploadSessionAttachmentAsync(
        string sessionId,
        string? rawFileName,
        byte[] fileBytes,
        string? messageLocalId = null,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await attachmentService.UploadSessionAttachmentAsync(cfg, cleanSessionId, rawFileName, fileBytes, messageLocalId, ct);
    }

    public async Task<DownloadedSessionAttachment> DownloadSessionAttachmentAsync(
        string sessionId,
        string? rawPath,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await attachmentService.DownloadSessionAttachmentAsync(cfg, cleanSessionId, rawPath, ct);
    }

    public async Task<HappierSpawnTargetsResponse> ListSpawnTargetsAsync(CancellationToken ct = default)
    {
        var cfg = await configResolver.ResolveRuntimeConfigAsync();
        var modelsByBackend = metadataService.BuildModelsByBackendCatalog();
        var configOptionsByBackend = metadataService.BuildConfigOptionsByBackendCatalog();
        var modesByBackend = metadataService.BuildModesByBackendCatalog();

        if (cfg.Credentials is null)
        {
            return new HappierSpawnTargetsResponse
            {
                Configured = false,
                Backends = HappierMetadataService.BuiltInBackends.ToList(),
                ModelsByBackend = modelsByBackend,
                ConfigOptionsByBackend = configOptionsByBackend.Count > 0 ? configOptionsByBackend : null,
                ModesByBackend = modesByBackend.Count > 0 ? modesByBackend : null,
                DefaultDirectory = cfg.DefaultDirectory,
                DefaultBackend = cfg.DefaultBackend,
                DefaultPermissionMode = cfg.DefaultPermissionMode
            };
        }

        var rawMachines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
        var orderedMachines = rawMachines
            .Where(row => row.RevokedAt is null or <= 0 && string.IsNullOrWhiteSpace(row.ReplacedByMachineId))
            .Select(row => HappierMetadataService.DecryptMachineDto(cfg.Credentials, row))
            .OrderByDescending(m => m.Active)
            .ThenByDescending(m => m.ActiveAt)
            .ToList();

        var defaultMachineId = !string.IsNullOrWhiteSpace(cfg.DefaultMachineId) &&
                               orderedMachines.Any(m => string.Equals(m.Id, cfg.DefaultMachineId, StringComparison.Ordinal))
            ? cfg.DefaultMachineId
            : orderedMachines.FirstOrDefault(m => m.Active)?.Id
              ?? orderedMachines.FirstOrDefault()?.Id
              ?? string.Empty;

        var recentDirs = metadataService.GetCachedRecentDirectories(cfg.DefaultDirectory, orderedMachines);

        return new HappierSpawnTargetsResponse
        {
            Configured = true,
            Machines = orderedMachines,
            RecentDirectories = recentDirs,
            Backends = HappierMetadataService.BuiltInBackends.ToList(),
            ModelsByBackend = modelsByBackend,
            ConfigOptionsByBackend = configOptionsByBackend.Count > 0 ? configOptionsByBackend : null,
            ModesByBackend = modesByBackend.Count > 0 ? modesByBackend : null,
            DefaultMachineId = defaultMachineId,
            DefaultDirectory = cfg.DefaultDirectory,
            DefaultBackend = cfg.DefaultBackend,
            DefaultPermissionMode = cfg.DefaultPermissionMode
        };
    }

    public async Task<HappierSpawnSessionResponse> SpawnSessionAsync(
        HappierSpawnSessionRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        return await lifecycleService.SpawnSessionAsync(cfg, input, ct);
    }

    public async Task<HappierAbortSessionResponse> AbortSessionAsync(
        string sessionId,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        var result = await lifecycleService.AbortSessionAsync(cfg, cleanSessionId, ct);
        pendingRequestService.InvalidateSessionPendingRequests(cleanSessionId);
        return result;
    }

    public async Task<HappierSetArchiveResponse> SetSessionArchiveAsync(
        string sessionId,
        HappierSetArchiveRequest input,
        CancellationToken ct = default)
    {
        var cfg = await configResolver.RequireConfiguredAsync();
        var cleanSessionId = HappierValueParsing.RequireSessionId(sessionId);
        return await lifecycleService.SetSessionArchiveAsync(cfg, cleanSessionId, input, ct);
    }
}
