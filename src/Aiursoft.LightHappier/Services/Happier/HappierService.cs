using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.LightHappier.Configuration;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public partial class HappierService(
    IHttpClientFactory httpClientFactory,
    IOptions<HappierSettings> happierOptions,
    GlobalSettingsService globalSettingsService,
    HappierSocketRpcClient socketRpcClient,
    IMemoryCache memoryCache,
    ILogger<HappierService> logger) : IScopedDependency
{
    private const string PinnedOrderCacheKey = "happier-pinned-order-map";
    private const string BackendModelsCachePrefix = "happier-backend-models:";
    private const long TerminalActivitySkewMs = 1000;

    private static readonly IReadOnlyList<HappierBackendOptionDto> BuiltInBackends =
    [
        new() { Id = "agy", Label = "Antigravity" },
        new() { Id = "codex", Label = "Codex" },
        new() { Id = "claude", Label = "Claude Code" },
        new() { Id = "gemini", Label = "Gemini CLI" },
        new() { Id = "opencode", Label = "OpenCode" }
    ];

    private static readonly IReadOnlyDictionary<string, List<HappierModelOptionDto>> StaticBackendModels =
        new Dictionary<string, List<HappierModelOptionDto>>(StringComparer.OrdinalIgnoreCase)
        {
            ["claude"] =
            [
                new() { Id = "claude-sonnet-4-6", Name = "Sonnet 4.6", Description = "Balanced Claude model for everyday coding and analysis." },
                new() { Id = "claude-opus-4-6", Name = "Opus 4.6", Description = "Highest-capability Claude model for complex reasoning." },
                new() { Id = "claude-haiku-4-5", Name = "Haiku 4.5", Description = "Fastest Claude model for lower-latency replies." }
            ],
            ["gemini"] =
            [
                new() { Id = "auto", Name = "Auto", Description = "Let Gemini CLI choose the best available model." },
                new() { Id = "gemini-2.5-pro", Name = "Gemini 2.5 Pro", Description = "Best for complex reasoning and longer-running tasks." },
                new() { Id = "gemini-2.5-flash", Name = "Gemini 2.5 Flash", Description = "Fast, balanced Gemini model for general-purpose work." },
                new() { Id = "gemini-3.1-pro-preview", Name = "Gemini 3.1 Pro Preview", Description = "Preview Gemini 3.1 model with stronger coding depth." }
            ]
        };

    [GeneratedRegex(@"(?is)<options>\s*(.*?)\s*</options>\s*$")]
    private static partial Regex TrailingOptionsBlockRegex();

    [GeneratedRegex(@"(?is)<option>(.*?)</option>")]
    private static partial Regex SingleOptionItemRegex();

    private sealed record ResolvedHappierConfig(
        string ServerUrl,
        HappierCredentials? Credentials,
        string DefaultMachineId,
        string DefaultDirectory,
        string DefaultBackend,
        string DefaultPermissionMode);

    private sealed record CachedSessionMetadata(
        string Title,
        string Path,
        string Host,
        string MachineId,
        string Backend,
        string PermissionMode,
        JObject? BackendTarget,
        bool IsSystemSession,
        string? CurrentModelId,
        bool ModelPendingSync,
        string? OverrideState,
        string? OverrideModelId,
        long OverrideUpdatedAt,
        IReadOnlyList<HappierModelOptionDto> AvailableModels);

    private sealed record ParsedModelsState(
        string CurrentModelId,
        long UpdatedAt,
        List<HappierModelOptionDto> AvailableModels,
        JArray RawAvailableModels);

    private sealed record RawSessionRow(
        string Id,
        int Seq,
        long CreatedAt,
        long UpdatedAt,
        long? MeaningfulActivityAt,
        bool Active,
        long ActiveAt,
        long? ArchivedAt,
        bool Thinking,
        int? LastViewedSessionSeq,
        long? UnreadSince,
        string? LatestTurnStatus,
        long? LatestTurnStatusObservedAt,
        int? LatestReadyEventSeq,
        bool HasRuntimeIssue,
        string? RuntimeActivityState,
        int? RuntimeActivityActiveCount,
        int PendingCount,
        int PendingBlockedCount,
        int PendingPermissionRequestCount,
        int PendingUserActionRequestCount,
        string? EncryptionMode,
        string? DataEncryptionKey,
        int MetadataVersion,
        string? Metadata);

    private sealed record RawTranscriptRow(
        string Id,
        int Seq,
        string? LocalId,
        long CreatedAt,
        JObject? Content);

    private sealed record RawMachineRow(
        string Id,
        bool Active,
        long ActiveAt,
        long? RevokedAt,
        string? ReplacedByMachineId,
        string? DataEncryptionKey,
        string? Metadata);

    private sealed record RawPinEntry(
        string SessionId,
        string? SortKey,
        long PinnedAt);

    public async Task<HappierStatusResponse> GetStatusAsync()
    {
        var cfg = await ResolveRuntimeConfigAsync();
        var variant = cfg.Credentials?.AccountVariant switch
        {
            HappierEncryptionVariant.DataKey => "dataKey",
            HappierEncryptionVariant.Legacy => "legacy",
            HappierEncryptionVariant.Plain => "plain",
            _ => "unconfigured"
        };

        return new HappierStatusResponse
        {
            Configured = cfg.Credentials is not null,
            ServerUrl = cfg.ServerUrl,
            EncryptionVariant = variant,
            DefaultDirectory = cfg.DefaultDirectory,
            DefaultBackend = cfg.DefaultBackend,
            DefaultPermissionMode = cfg.DefaultPermissionMode
        };
    }

    public async Task<HappierSessionListResponse> ListSessionsAsync(
        int limit = 60,
        bool includeArchived = false,
        CancellationToken ct = default)
    {
        var cfg = await ResolveRuntimeConfigAsync();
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

        var rawRowsTask = FetchRawSessionsListAsync(cfg, upstreamLimit, ct);
        var archivedRowsTask = includeArchived
            ? FetchRawArchivedSessionsListAsync(cfg, upstreamLimit, ct)
            : Task.FromResult<List<RawSessionRow>>([]);
        var pinnedOrderTask = FetchPinnedSessionOrderAsync(cfg, ct);
        await Task.WhenAll(rawRowsTask, archivedRowsTask, pinnedOrderTask);

        var rawRows = await rawRowsTask;
        var archivedRows = await archivedRowsTask;
        var pinnedOrderMap = await pinnedOrderTask;

        var pinnedList = new List<HappierSessionSummaryDto>();
        var activeList = new List<HappierSessionSummaryDto>();
        var inactiveList = new List<HappierSessionSummaryDto>();
        var archivedList = new List<HappierSessionSummaryDto>();

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in archivedRows.Concat(rawRows))
        {
            if (string.IsNullOrWhiteSpace(row.Id) || !seenIds.Add(row.Id))
            {
                continue;
            }

            if (!includeArchived && row.ArchivedAt is > 0)
            {
                continue;
            }

            var (summary, isSystemSession) = BuildSessionSummary(cfg, row, pinnedOrderMap, includeAvailableModels: false);
            if (isSystemSession)
            {
                continue;
            }

            switch (summary.Section)
            {
                case "pinned":
                    pinnedList.Add(summary);
                    break;
                case "active":
                    activeList.Add(summary);
                    break;
                case "archived":
                    archivedList.Add(summary);
                    break;
                default:
                    inactiveList.Add(summary);
                    break;
            }
        }

        var orderedPinned = pinnedList
            .OrderBy(s => GetAttentionPromotionRank(s.AttentionState))
            .ThenByDescending(s => GetAttentionPromotionRank(s.AttentionState) < 10 ? s.MeaningfulActivityAt : 0)
            .ThenBy(s => s.PinnedOrder ?? int.MaxValue)
            .ThenByDescending(s => s.MeaningfulActivityAt)
            .ToList();

        var orderedActive = activeList
            .OrderBy(s => GetAttentionPromotionRank(s.AttentionState))
            .ThenByDescending(s => s.MeaningfulActivityAt)
            .ThenByDescending(s => s.CreatedAt)
            .ToList();

        var orderedInactive = inactiveList
            .OrderBy(s => GetAttentionPromotionRank(s.AttentionState))
            .ThenByDescending(s => s.MeaningfulActivityAt)
            .ThenByDescending(s => s.CreatedAt)
            .ToList();

        var orderedArchived = archivedList
            .OrderByDescending(s => s.ArchivedAt ?? s.MeaningfulActivityAt)
            .ThenByDescending(s => s.MeaningfulActivityAt)
            .ThenByDescending(s => s.CreatedAt)
            .ToList();

        var maxTake = Math.Max(clampedLimit, orderedPinned.Count);
        var orderedNonArchived = orderedPinned
            .Concat(orderedActive)
            .Concat(orderedInactive)
            .Take(maxTake);

        var ordered = includeArchived
            ? orderedNonArchived.Concat(orderedArchived.Take(clampedLimit)).ToList()
            : orderedNonArchived.ToList();

        CacheRecentDirectories(ordered);

        return new HappierSessionListResponse
        {
            Configured = true,
            ServerTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Sessions = ordered
        };
    }

    public async Task<HappierSetReadStateResponse> SetSessionReadStateAsync(
        string sessionId,
        HappierSetReadStateRequest input,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);

        var rawState = input.State.Trim().ToLowerInvariant();
        if (rawState is not ("read" or "unread"))
        {
            throw new HappierApiException("Read state must be 'read' or 'unread'.", "invalid_read_state", 400);
        }

        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/read-state";
        var body = new JObject
        {
            ["state"] = rawState
        };

        using var req = CreateAuthorizedRequest(HttpMethod.Post, url, cfg.Credentials!.Token, body);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v2/sessions/:id/read-state", ct);

        var respBody = await resp.Content.ReadAsStringAsync(ct);
        var parsed = ParseLooseJson(respBody) as JObject;
        var appliedState = parsed?["state"]?.Value<string>() ?? rawState;
        var lastViewedSeq = parsed?["lastViewedSessionSeq"]?.Type is JTokenType.Integer
            ? parsed["lastViewedSessionSeq"]!.Value<int>()
            : (int?)null;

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
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);

        var url = $"{cfg.ServerUrl}/v2/session-organization/pins/{Uri.EscapeDataString(cleanSessionId)}";
        var body = new JObject
        {
            ["pinned"] = input.Pinned
        };

        using var req = CreateAuthorizedRequest(HttpMethod.Put, url, cfg.Credentials!.Token, body);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "Maximum pinned sessions limit reached on Happier server.",
                "pin_limit_exceeded",
                409);
        }

        await EnsureSuccessAsync(resp, "/v2/session-organization/pins/:id", ct);

        UpdateCachedPinnedOrderMap(cleanSessionId, input.Pinned);

        return new HappierSetPinResponse
        {
            Ok = true,
            Pinned = input.Pinned
        };
    }

    public async Task<HappierRenameSessionResponse> RenameSessionAsync(
        string sessionId,
        HappierRenameSessionRequest input,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);

        var cleanTitle = input.Title.Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            throw new HappierApiException("Session title cannot be empty.", "empty_title", 400);
        }

        var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var (newVersion, _) = await PatchSessionMetadataViaHttpAsync(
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
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);

        var cleanModelId = input.ModelId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModelId, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModelId = string.Empty;
        }

        var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        void ApplyOverride(JObject metaObj)
        {
            ApplyModelOverrideToMetadata(metaObj, cleanModelId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        string transport;
        int finalVersion;
        string finalWireMetadata;

        // 1. Prefer session-scoped Socket.IO "update-metadata" so live ACP / CLI runners receive an immediate
        //    "update-session" broadcast and hot-switch runtime models (e.g. neon -> carbon) without restart.
        var socketOutcome = await TryUpdateSessionMetadataViaSocketAsync(
            cfg,
            cleanSessionId,
            rawSession,
            encCtx,
            ApplyOverride,
            ct);

        if (socketOutcome.Succeeded)
        {
            transport = "socket";
            finalVersion = socketOutcome.NewVersion;
            finalWireMetadata = socketOutcome.NewWireMetadata;
        }
        else
        {
            // 2. Resilient HTTP PATCH fallback when WebSocket upgrade is unavailable or timed out.
            var refreshed = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
            (finalVersion, finalWireMetadata) = await PatchSessionMetadataViaHttpAsync(
                cfg,
                cleanSessionId,
                refreshed,
                encCtx,
                ApplyOverride,
                "Failed to decrypt existing session metadata; aborting model switch to prevent data loss.",
                ct);
            transport = "http-patch";
        }

        // Re-fetch latest session row so if a live runner immediately acknowledged and updated sessionModelsV1 /
        // sessionAppliedModelV1, we reflect the settled state right away.
        RawSessionRow latestRow;
        try
        {
            latestRow = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        }
        catch
        {
            latestRow = rawSession with
            {
                MetadataVersion = finalVersion,
                Metadata = finalWireMetadata
            };
        }

        memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{rawSession.MetadataVersion}");
        memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{finalVersion}");
        memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{latestRow.MetadataVersion}");

        var (updatedSummary, _) = BuildSessionSummary(
            cfg,
            latestRow,
            GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return new HappierSetModelResponse
        {
            Ok = true,
            CurrentModelId = updatedSummary.CurrentModelId,
            ModelPendingSync = updatedSummary.ModelPendingSync,
            Transport = transport,
            MetadataVersion = latestRow.MetadataVersion,
            Session = updatedSummary
        };
    }

    public async Task<HappierMessagesResponse> GetRecentMessagesAsync(
        string sessionId,
        int limit = 12,
        int? afterSeq = null,
        int? beforeSeq = null,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);
        var clampedLimit = Math.Clamp(limit, 1, 50);

        var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var (sessionSummary, _) = BuildSessionSummary(
            cfg,
            rawSession,
            GetCachedPinnedOrderMap(),
            includeAvailableModels: true);
        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        // Fast-path delta poll: when upstream session seq hasn't advanced, zero message fetches needed!
        if (afterSeq.HasValue && rawSession.Seq <= afterSeq.Value)
        {
            return new HappierMessagesResponse
            {
                Session = sessionSummary,
                Messages = [],
                LatestSeq = Math.Max(afterSeq.Value, rawSession.Seq),
                OldestSeq = null,
                HasOlder = false
            };
        }

        var client = httpClientFactory.CreateClient("Happier");
        if (afterSeq.HasValue)
        {
            var rawDeltaRows = new List<RawTranscriptRow>();
            var cursor = Math.Max(0, afterSeq.Value);
            for (var pageIdx = 0; pageIdx < 3; pageIdx++)
            {
                var pageUrl = $"{cfg.ServerUrl}/v1/sessions/{Uri.EscapeDataString(cleanSessionId)}/messages?afterSeq={cursor}&limit=100";
                var (rows, hasMore, nextAfterSeq) = await FetchMessagesPageAsync(client, pageUrl, cfg.Credentials!.Token, ct);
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
            var collapsedDelta = ExtractAndCollapseMessages(orderedDelta, encCtx);

            return new HappierMessagesResponse
            {
                Session = sessionSummary,
                Messages = collapsedDelta,
                LatestSeq = latestSeq,
                OldestSeq = collapsedDelta.Count > 0 ? collapsedDelta[0].Seq : null,
                HasOlder = false
            };
        }
        else
        {
            var scanLimit = Math.Clamp(clampedLimit * 8, 48, 200);
            var query = $"limit={scanLimit}";
            if (beforeSeq.HasValue && beforeSeq.Value > 0)
            {
                query += $"&beforeSeq={beforeSeq.Value}";
            }

            var pageUrl = $"{cfg.ServerUrl}/v1/sessions/{Uri.EscapeDataString(cleanSessionId)}/messages?{query}";
            var (rows, upstreamHasMore, _) = await FetchMessagesPageAsync(client, pageUrl, cfg.Credentials!.Token, ct);

            var orderedAsc = rows.OrderBy(r => r.Seq).ToList();
            var latestSeq = beforeSeq.HasValue
                ? rawSession.Seq
                : Math.Max(rawSession.Seq, orderedAsc.Count > 0 ? orderedAsc[^1].Seq : 0);

            var allCollapsed = ExtractAndCollapseMessages(orderedAsc, encCtx);
            var trimmed = allCollapsed.Count > clampedLimit;
            var window = trimmed
                ? allCollapsed.Skip(allCollapsed.Count - clampedLimit).ToList()
                : allCollapsed;

            int? oldestSeq = window.Count > 0
                ? window[0].Seq
                : orderedAsc.Count > 0 ? orderedAsc[0].Seq : null;

            return new HappierMessagesResponse
            {
                Session = sessionSummary,
                Messages = window,
                LatestSeq = latestSeq,
                OldestSeq = oldestSeq,
                HasOlder = upstreamHasMore || trimmed
            };
        }
    }

    public async Task<HappierSendMessageResponse> SendMessageAsync(
        string sessionId,
        HappierSendMessageRequest input,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);
        var text = input.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new HappierApiException("Message text cannot be empty.", "empty_message", 400);
        }

        var localId = string.IsNullOrWhiteSpace(input.LocalId)
            ? Guid.NewGuid().ToString()
            : input.LocalId.Trim();

        var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = GetOrDecryptSessionMetadata(cfg, rawSession);
        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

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

        var record = new JObject
        {
            ["role"] = "user",
            ["content"] = new JObject
            {
                ["type"] = "text",
                ["text"] = text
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

        var pendingUrl = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending";
        using var httpReq = CreateAuthorizedRequest(HttpMethod.Post, pendingUrl, cfg.Credentials!.Token, pendingBody);
        var client = httpClientFactory.CreateClient("Happier");
        using var httpResp = await client.SendAsync(httpReq, ct);
        await EnsureSuccessAsync(httpResp, "/v2/sessions/:id/pending", ct);

        var respBody = await httpResp.Content.ReadAsStringAsync(ct);
        int? pendingCount = null;
        if (!string.IsNullOrWhiteSpace(respBody))
        {
            try
            {
                var parsed = JObject.Parse(respBody);
                pendingCount = parsed["pendingCount"]?.Value<int?>();
            }
            catch
            {
                // Ignore optional response fields.
            }
        }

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
                    token: cfg.Credentials.Token,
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
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Best-effort pending queue wake skipped for active session {SessionId}.", cleanSessionId);
            }
        }
        else if (!string.IsNullOrWhiteSpace(cachedMeta.MachineId) && !string.IsNullOrWhiteSpace(cachedMeta.Path))
        {
            try
            {
                var machines = await FetchRawMachinesAsync(cfg, ct);
                var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, cachedMeta.MachineId, StringComparison.Ordinal));
                var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials, targetMachine?.DataEncryptionKey);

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

    public async Task<HappierSpawnTargetsResponse> ListSpawnTargetsAsync(CancellationToken ct = default)
    {
        var cfg = await ResolveRuntimeConfigAsync();
        var modelsByBackend = BuildModelsByBackendCatalog();

        if (cfg.Credentials is null)
        {
            return new HappierSpawnTargetsResponse
            {
                Configured = false,
                Backends = BuiltInBackends.ToList(),
                ModelsByBackend = modelsByBackend,
                DefaultDirectory = cfg.DefaultDirectory,
                DefaultBackend = cfg.DefaultBackend,
                DefaultPermissionMode = cfg.DefaultPermissionMode
            };
        }

        var rawMachines = await FetchRawMachinesAsync(cfg, ct);
        var machines = new List<HappierMachineDto>(rawMachines.Count);
        foreach (var row in rawMachines)
        {
            if (row.RevokedAt is > 0 || !string.IsNullOrWhiteSpace(row.ReplacedByMachineId))
            {
                continue;
            }

            machines.Add(DecryptMachineDto(cfg.Credentials, row));
        }

        var orderedMachines = machines
            .OrderByDescending(m => m.Active)
            .ThenByDescending(m => m.ActiveAt)
            .ToList();

        var defaultMachineId = !string.IsNullOrWhiteSpace(cfg.DefaultMachineId) &&
                               orderedMachines.Any(m => string.Equals(m.Id, cfg.DefaultMachineId, StringComparison.Ordinal))
            ? cfg.DefaultMachineId
            : orderedMachines.FirstOrDefault(m => m.Active)?.Id
              ?? orderedMachines.FirstOrDefault()?.Id
              ?? string.Empty;

        var recentDirs = GetCachedRecentDirectories(cfg.DefaultDirectory, orderedMachines);

        return new HappierSpawnTargetsResponse
        {
            Configured = true,
            Machines = orderedMachines,
            RecentDirectories = recentDirs,
            Backends = BuiltInBackends.ToList(),
            ModelsByBackend = modelsByBackend,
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
        var cfg = await RequireConfiguredAsync();
        var directory = input.Directory.Trim();
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new HappierApiException("Workspace directory is required.", "invalid_directory", 400);
        }

        var rawMachines = await FetchRawMachinesAsync(cfg, ct);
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
                ["localId"] = CreateSpawnPendingFirstInputLocalId(spawnNonce)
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
            ? ParseLooseJson(rpcAck.Result)
            : HappierCrypto.DecryptFromBase64(machineEnc, rpcAck.Result) ?? ParseLooseJson(rpcAck.Result);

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
        var pinnedMap = GetCachedPinnedOrderMap();
        for (var attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                var rawSession = await FetchSingleSessionAsync(cfg, sessionId, ct);
                (createdSummary, _) = BuildSessionSummary(cfg, rawSession, pinnedMap, includeAvailableModels: true);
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

    public static void ApplyModelOverrideToMetadata(JObject metaObj, string? desiredModelId, long desiredUpdatedAt)
    {
        var cleanModel = desiredModelId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModel, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModel = string.Empty;
        }

        var prevOverrideUpdatedAt = ConvertToLong(metaObj["modelOverrideV1"]?["updatedAt"] is JValue jv ? jv.Value : null);
        var emittedUpdatedAt = Math.Max(desiredUpdatedAt, prevOverrideUpdatedAt + 1);

        metaObj["modelOverrideV1"] = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = emittedUpdatedAt,
            ["modelId"] = string.IsNullOrEmpty(cleanModel) ? JValue.CreateNull() : new JValue(cleanModel)
        };

        // Retire config option overrides owned by the provider-confirmed previous model (matching Happier publish.ts).
        var modelsState = ReadNewestModelsState(metaObj);
        if (modelsState is null ||
            string.IsNullOrWhiteSpace(modelsState.CurrentModelId) ||
            string.Equals(modelsState.CurrentModelId, cleanModel, StringComparison.Ordinal))
        {
            return;
        }

        var prevModelObj = modelsState.RawAvailableModels
            .OfType<JObject>()
            .FirstOrDefault(m => string.Equals(m["id"]?.Value<string>()?.Trim(), modelsState.CurrentModelId, StringComparison.Ordinal));
        if (prevModelObj?["modelOptions"] is not JArray modelOptsArr || modelOptsArr.Count == 0)
        {
            return;
        }

        var optionIds = modelOptsArr
            .OfType<JObject>()
            .Select(o => o["id"]?.Value<string>()?.Trim())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (optionIds.Count == 0)
        {
            return;
        }

        var prevRoot = ReadNewestConfigOptionOverridesRoot(metaObj);
        var prevRootUpdatedAt = prevRoot is not null
            ? ConvertToLong(prevRoot["updatedAt"] is JValue rJv ? rJv.Value : null)
            : 0;
        var nextOverrides = prevRoot?["overrides"] is JObject existingOverrides
            ? (JObject)existingOverrides.DeepClone()
            : new JObject();

        var maxEntryUpdatedAt = prevRootUpdatedAt;
        var mutatedAny = false;
        foreach (var configId in optionIds)
        {
            var existingEntry = nextOverrides[configId] as JObject;
            var entryUpdatedAt = existingEntry is not null
                ? ConvertToLong(existingEntry["updatedAt"] is JValue eJv ? eJv.Value : null)
                : 0;
            if (entryUpdatedAt > emittedUpdatedAt)
            {
                continue;
            }

            var tombstoneTs = Math.Max(emittedUpdatedAt + 1, entryUpdatedAt + 1);
            nextOverrides[configId] = new JObject
            {
                ["updatedAt"] = tombstoneTs,
                ["value"] = JValue.CreateNull()
            };
            maxEntryUpdatedAt = Math.Max(maxEntryUpdatedAt, tombstoneTs);
            mutatedAny = true;
        }

        if (!mutatedAny)
        {
            return;
        }

        var nextRoot = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = maxEntryUpdatedAt,
            ["overrides"] = nextOverrides
        };
        metaObj["sessionConfigOptionOverridesV1"] = nextRoot;
        metaObj["acpConfigOptionOverridesV1"] = (JObject)nextRoot.DeepClone();
    }

    private async Task<(bool Succeeded, int NewVersion, string NewWireMetadata)> TryUpdateSessionMetadataViaSocketAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        RawSessionRow rawSession,
        HappierEncryptionContext encCtx,
        Action<JObject> mutateMetadata,
        CancellationToken ct)
    {
        var currentVersion = rawSession.MetadataVersion;
        var currentMetadataRaw = rawSession.Metadata;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var metaObj = DecryptOrCloneMetadataForMutation(
                encCtx,
                currentMetadataRaw,
                "Failed to decrypt existing session metadata; aborting model switch to prevent data loss.");
            mutateMetadata(metaObj);

            var wirePayload = SerializeMetadataForWire(encCtx, metaObj);
            HappierMetadataUpdateAck ack;
            try
            {
                ack = await socketRpcClient.EmitUpdateMetadataAsync(
                    serverUrl: cfg.ServerUrl,
                    token: cfg.Credentials!.Token,
                    sessionId: cleanSessionId,
                    expectedVersion: currentVersion,
                    metadataWirePayload: wirePayload,
                    timeoutMs: 5000,
                    cancellationToken: ct);
            }
            catch (HappierApiException ex) when (string.Equals(ex.Code, "socket_auth_error", StringComparison.Ordinal))
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HappierApiException or WebSocketException or HttpRequestException or TimeoutException or TaskCanceledException)
            {
                logger.LogDebug(ex, "Socket.IO update-metadata unavailable for session {SessionId}; falling back to HTTP PATCH.", cleanSessionId);
                return (false, currentVersion, wirePayload);
            }

            if (string.Equals(ack.Result, "success", StringComparison.OrdinalIgnoreCase))
            {
                var newVersion = ack.Version ?? (currentVersion + 1);
                var nextWire = !string.IsNullOrWhiteSpace(ack.Metadata) ? ack.Metadata! : wirePayload;
                return (true, newVersion, nextWire);
            }

            if (string.Equals(ack.Result, "version-mismatch", StringComparison.OrdinalIgnoreCase) && attempt < 2)
            {
                if (ack.Version.HasValue && !string.IsNullOrWhiteSpace(ack.Metadata))
                {
                    currentVersion = ack.Version.Value;
                    currentMetadataRaw = ack.Metadata;
                }
                else
                {
                    var refreshed = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
                    currentVersion = refreshed.MetadataVersion;
                    currentMetadataRaw = refreshed.Metadata;
                }

                continue;
            }

            logger.LogDebug("Socket.IO update-metadata returned '{Result}' for session {SessionId}; falling back to HTTP PATCH.", ack.Result, cleanSessionId);
            return (false, currentVersion, wirePayload);
        }

        return (false, currentVersion, currentMetadataRaw ?? string.Empty);
    }

    private async Task<(int NewVersion, string NewWireMetadata)> PatchSessionMetadataViaHttpAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        RawSessionRow rawSession,
        HappierEncryptionContext encCtx,
        Action<JObject> mutateMetadata,
        string decryptFailureMessage,
        CancellationToken ct)
    {
        var currentVersion = rawSession.MetadataVersion;
        var currentMetadataRaw = rawSession.Metadata;
        var client = httpClientFactory.CreateClient("Happier");
        var patchUrl = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}";

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var metaObj = DecryptOrCloneMetadataForMutation(encCtx, currentMetadataRaw, decryptFailureMessage);
            mutateMetadata(metaObj);

            var wirePayload = SerializeMetadataForWire(encCtx, metaObj);
            var patchBody = new JObject
            {
                ["metadata"] = new JObject
                {
                    ["ciphertext"] = wirePayload,
                    ["expectedVersion"] = currentVersion
                }
            };

            using var patchReq = CreateAuthorizedRequest(HttpMethod.Patch, patchUrl, cfg.Credentials!.Token, patchBody);
            using var patchResp = await client.SendAsync(patchReq, ct);
            await EnsureSuccessAsync(patchResp, "/v2/sessions/:id", ct);

            var respRaw = await patchResp.Content.ReadAsStringAsync(ct);
            var respObj = ParseLooseJson(respRaw) as JObject;
            if (respObj?["success"]?.Value<bool>() == true)
            {
                var newVersion = respObj["metadata"]?["version"]?.Value<int>() ?? (currentVersion + 1);
                memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{currentVersion}");
                memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{newVersion}");
                return (newVersion, wirePayload);
            }

            if (attempt == 0 &&
                string.Equals(respObj?["error"]?.Value<string>(), "version-mismatch", StringComparison.Ordinal))
            {
                currentVersion = respObj?["metadata"]?["version"]?.Value<int>() ?? currentVersion;
                if (respObj?["metadata"]?["value"] is { Type: JTokenType.String } latestVal)
                {
                    currentMetadataRaw = latestVal.Value<string>();
                }
                else
                {
                    var refreshed = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
                    currentVersion = refreshed.MetadataVersion;
                    currentMetadataRaw = refreshed.Metadata;
                }

                continue;
            }

            throw new HappierApiException(
                "Session metadata version conflict on Happier server; please retry.",
                "version_mismatch",
                409);
        }

        throw new HappierApiException(
            "Session metadata version conflict on Happier server; please retry.",
            "version_mismatch",
            409);
    }

    private static JObject DecryptOrCloneMetadataForMutation(
        HappierEncryptionContext encCtx,
        string? currentMetadataRaw,
        string decryptFailureMessage)
    {
        if (string.IsNullOrWhiteSpace(currentMetadataRaw))
        {
            return new JObject();
        }

        var decrypted = HappierCrypto.DecryptFromBase64(encCtx, currentMetadataRaw) as JObject
                        ?? ParseLooseJson(currentMetadataRaw) as JObject;
        if (decrypted is null)
        {
            throw new HappierApiException(decryptFailureMessage, "metadata_decrypt_failed", 502);
        }

        return (JObject)decrypted.DeepClone();
    }

    private static string SerializeMetadataForWire(HappierEncryptionContext encCtx, JObject metaObj)
    {
        return encCtx.Variant == HappierEncryptionVariant.Plain
            ? metaObj.ToString(Formatting.None)
            : HappierCrypto.EncryptToBase64(encCtx, metaObj);
    }

    public static string CreateSpawnPendingFirstInputLocalId(string spawnNonce)
    {
        var inputBytes = Encoding.UTF8.GetBytes($"happier:pending-first-input:v1\0{spawnNonce.Trim()}");
        var digest = SHA256.HashData(inputBytes);
        return $"spawn-first:{Convert.ToHexStringLower(digest)}";
    }

    public static (string CleanText, List<string> Options) ExtractTrailingOptions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (string.Empty, []);
        }

        var match = TrailingOptionsBlockRegex().Match(text);
        if (!match.Success)
        {
            return (text.Trim(), []);
        }

        var options = new List<string>();
        foreach (Match item in SingleOptionItemRegex().Matches(match.Groups[1].Value))
        {
            var optionText = WebUtility.HtmlDecode(item.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(optionText))
            {
                options.Add(optionText);
            }
        }

        if (options.Count == 0)
        {
            return (text.Trim(), []);
        }

        var stripped = text[..match.Index].Trim();
        return (stripped, options);
    }

    private async Task<List<RawSessionRow>> FetchRawSessionsListAsync(
        ResolvedHappierConfig cfg,
        int upstreamLimit,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions?limit={upstreamLimit}&includeActive=true";
        using var request = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, "/v2/sessions", ct);

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await ReadSessionRowsStreamingAsync(stream, ct);
    }

    private async Task<IReadOnlyDictionary<string, int>> FetchPinnedSessionOrderAsync(
        ResolvedHappierConfig cfg,
        CancellationToken ct)
    {
        const string orgQuery =
            "includeFolders=false&includeTags=false&includeLabels=false&includeAllFolderAssignments=false&includeAllTagAssignments=false&includeAttentionStandings=false&includeSessionAppearances=false";
        var url = $"{cfg.ServerUrl}/v2/session-organization?{orgQuery}";

        try
        {
            using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
            var client = httpClientFactory.CreateClient("Happier");
            using var resp = await client.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                var empty = new Dictionary<string, int>(StringComparer.Ordinal);
                memoryCache.Set(PinnedOrderCacheKey, empty, TimeSpan.FromMinutes(15));
                return empty;
            }

            if (!resp.IsSuccessStatusCode)
            {
                return GetCachedPinnedOrderMap();
            }

            var rawBody = await resp.Content.ReadAsStringAsync(ct);
            var root = ParseLooseJson(rawBody) as JObject;
            var snapshot = root?["snapshot"] as JObject;
            if (snapshot is null)
            {
                return GetCachedPinnedOrderMap();
            }

            var pinsArr = snapshot["pins"] as JArray ?? [];
            var pins = new List<RawPinEntry>(pinsArr.Count);
            foreach (var item in pinsArr.OfType<JObject>())
            {
                var sid = item["sessionId"]?.Value<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(sid))
                {
                    continue;
                }

                var sortKey = item["sortKey"]?.Type == JTokenType.String
                    ? item["sortKey"]!.Value<string>()
                    : null;
                var pinnedAt = item["pinnedAt"]?.Value<long>() ?? 0;
                pins.Add(new RawPinEntry(sid, sortKey, pinnedAt));
            }

            var sortedPinIds = pins
                .OrderBy(p => string.IsNullOrEmpty(p.SortKey) ? 1 : 0)
                .ThenBy(p => p.SortKey, StringComparer.Ordinal)
                .ThenBy(p => p.PinnedAt)
                .ThenBy(p => p.SessionId, StringComparer.Ordinal)
                .Select(p => p.SessionId)
                .ToList();

            var pinnedSet = new HashSet<string>(sortedPinIds, StringComparer.Ordinal);
            var orderArr = snapshot["orderEntries"] as JArray ?? [];
            var explicitOrderKeys = orderArr
                .OfType<JObject>()
                .Where(e =>
                    string.Equals(e["scopeKind"]?.Value<string>(), "pinned", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e["itemKind"]?.Value<string>(), "session", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e["position"]?.Value<int>() ?? int.MaxValue)
                .Select(e => e["itemKey"]?.Value<string>()?.Trim())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k!)
                .ToList();

            var finalIds = new List<string>(sortedPinIds.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in explicitOrderKeys)
            {
                if (pinnedSet.Contains(key) && seen.Add(key))
                {
                    finalIds.Add(key);
                }
            }

            foreach (var key in sortedPinIds)
            {
                if (seen.Add(key))
                {
                    finalIds.Add(key);
                }
            }

            var map = new Dictionary<string, int>(finalIds.Count, StringComparer.Ordinal);
            for (var i = 0; i < finalIds.Count; i++)
            {
                map[finalIds[i]] = i;
            }

            memoryCache.Set(PinnedOrderCacheKey, map, TimeSpan.FromMinutes(15));
            return map;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Skipping optional session-organization snapshot due to upstream error.");
            return GetCachedPinnedOrderMap();
        }
    }

    private IReadOnlyDictionary<string, int> GetCachedPinnedOrderMap()
    {
        if (memoryCache.TryGetValue(PinnedOrderCacheKey, out Dictionary<string, int>? cached) && cached is not null)
        {
            return cached;
        }

        return new Dictionary<string, int>(StringComparer.Ordinal);
    }

    private void UpdateCachedPinnedOrderMap(string sessionId, bool pinned)
    {
        var current = GetCachedPinnedOrderMap();
        var updated = new Dictionary<string, int>(current, StringComparer.Ordinal);
        if (pinned)
        {
            if (!updated.ContainsKey(sessionId))
            {
                var nextOrder = updated.Count > 0 ? updated.Values.Max() + 1 : 0;
                updated[sessionId] = nextOrder;
            }
        }
        else
        {
            updated.Remove(sessionId);
        }

        memoryCache.Set(PinnedOrderCacheKey, updated, TimeSpan.FromMinutes(15));
    }

    private static int GetAttentionPromotionRank(string attentionState) => attentionState switch
    {
        "action" => 0,
        "permission" => 1,
        "failed" => 2,
        "working" => 3,
        "ready" => 4,
        "unread" => 5,
        "pending" => 6,
        _ => 10
    };

    private static (string AttentionState, bool HasUnread, long MeaningfulActivityAt) DeriveSessionAttention(RawSessionRow row)
    {
        var meaningfulAt = row.MeaningfulActivityAt is > 0
            ? row.MeaningfulActivityAt.Value
            : row.UpdatedAt > 0
                ? row.UpdatedAt
                : row.CreatedAt;

        var isRuntimeWorking = row.Active &&
                               row.RuntimeActivityActiveCount is > 0 &&
                               !string.IsNullOrWhiteSpace(row.RuntimeActivityState) &&
                               !string.Equals(row.RuntimeActivityState, "idle", StringComparison.OrdinalIgnoreCase);

        var isWorking = row.Thinking ||
                        isRuntimeWorking ||
                        (row.Active && string.Equals(row.LatestTurnStatus, "running", StringComparison.OrdinalIgnoreCase));

        var lastViewedSeq = Math.Max(0, row.LastViewedSessionSeq ?? 0);
        var hasExplicitUnread = row.UnreadSince is > 0 ||
                                (row.LastViewedSessionSeq.HasValue && row.Seq > row.LastViewedSessionSeq.Value);

        bool hasUnseenTurnCompletion;
        if (row.LatestReadyEventSeq.HasValue)
        {
            hasUnseenTurnCompletion = row.LatestReadyEventSeq.Value > lastViewedSeq;
        }
        else if (string.Equals(row.LatestTurnStatus, "completed", StringComparison.OrdinalIgnoreCase))
        {
            if (row.LatestTurnStatusObservedAt is > 0 &&
                meaningfulAt > row.LatestTurnStatusObservedAt.Value + TerminalActivitySkewMs)
            {
                hasUnseenTurnCompletion = false;
            }
            else
            {
                hasUnseenTurnCompletion = row.Seq > lastViewedSeq;
            }
        }
        else
        {
            hasUnseenTurnCompletion = false;
        }

        var isReadyForReview = !isRuntimeWorking && hasUnseenTurnCompletion;
        var hasUnread = hasExplicitUnread || hasUnseenTurnCompletion;

        string attentionState;
        if (row.Active && (row.PendingUserActionRequestCount > 0 || row.PendingBlockedCount > 0))
        {
            attentionState = "action";
        }
        else if (row.Active && row.PendingPermissionRequestCount > 0)
        {
            attentionState = "permission";
        }
        else if (isWorking)
        {
            attentionState = "working";
        }
        else if (row.HasRuntimeIssue ||
                 (string.Equals(row.LatestTurnStatus, "failed", StringComparison.OrdinalIgnoreCase) &&
                  (hasExplicitUnread || row.Seq > lastViewedSeq)))
        {
            attentionState = "failed";
        }
        else if (isReadyForReview)
        {
            attentionState = "ready";
        }
        else if (hasUnread)
        {
            attentionState = "unread";
        }
        else if (row.Active && row.PendingCount > 0)
        {
            attentionState = "pending";
        }
        else
        {
            attentionState = "quiet";
        }

        return (attentionState, hasUnread, meaningfulAt);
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

        if (first.Ok || !IsMethodUnavailable(first))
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

    private static bool IsMethodUnavailable(HappierRpcEnvelope ack)
    {
        if (string.Equals(ack.ErrorCode, "RPC_METHOD_NOT_FOUND", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ack.ErrorCode, "RPC_METHOD_NOT_AVAILABLE", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ack.Error is not null &&
               (ack.Error.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("not available", StringComparison.OrdinalIgnoreCase));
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
                if (IsMethodUnavailable(ack))
                {
                    return null;
                }

                continue;
            }

            var resolved = machineEnc.Variant == HappierEncryptionVariant.Plain
                ? ParseLooseJson(ack.Result)
                : HappierCrypto.DecryptFromBase64(machineEnc, ack.Result) ?? ParseLooseJson(ack.Result);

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

    private static JToken? ParseLooseJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var stringReader = new StringReader(raw);
            using var reader = new JsonTextReader(stringReader);
            reader.DateParseHandling = DateParseHandling.None;
            return JToken.Load(reader);
        }
        catch
        {
            return null;
        }
    }

    private async Task<List<RawMachineRow>> FetchRawMachinesAsync(ResolvedHappierConfig cfg, CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v1/machines";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v1/machines", ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        var token = ParseLooseJson(body);
        var array = token switch
        {
            JArray arr => arr,
            JObject obj when obj["machines"] is JArray inner => inner,
            _ => []
        };

        var list = new List<RawMachineRow>(array.Count);
        foreach (var item in array.OfType<JObject>())
        {
            var id = item["id"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            list.Add(new RawMachineRow(
                Id: id,
                Active: item["active"]?.Value<bool>() ?? false,
                ActiveAt: item["activeAt"]?.Value<long>() ?? 0,
                RevokedAt: item["revokedAt"]?.Value<long?>(),
                ReplacedByMachineId: item["replacedByMachineId"]?.Value<string>(),
                DataEncryptionKey: item["dataEncryptionKey"]?.Value<string>(),
                Metadata: item["metadata"]?.Type == JTokenType.String
                    ? item["metadata"]!.Value<string>()
                    : item["metadata"]?.ToString(Formatting.None)));
        }

        return list;
    }

    private static HappierMachineDto DecryptMachineDto(HappierCredentials credentials, RawMachineRow row)
    {
        var encCtx = HappierCrypto.ResolveMachineEncryptionContext(credentials, row.DataEncryptionKey);
        var meta = HappierCrypto.DecryptFromBase64(encCtx, row.Metadata) as JObject
                   ?? ParseLooseJson(row.Metadata) as JObject;

        var host = meta?["host"]?.Value<string>()?.Trim();
        var platform = meta?["platform"]?.Value<string>()?.Trim() ?? string.Empty;
        var homeDir = meta?["homeDir"]?.Value<string>()?.Trim() ?? string.Empty;

        return new HappierMachineDto
        {
            Id = row.Id,
            Host = !string.IsNullOrWhiteSpace(host) ? host : ShortId(row.Id),
            Platform = platform,
            HomeDir = homeDir,
            Active = row.Active,
            ActiveAt = row.ActiveAt
        };
    }

    private async Task<RawSessionRow> FetchSingleSessionAsync(
        ResolvedHappierConfig cfg,
        string sessionId,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(sessionId)}";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(resp, "/v2/sessions/:id", ct);

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var sr = new StreamReader(stream, Encoding.UTF8);
        await using var reader = new JsonTextReader(sr);
        reader.DateParseHandling = DateParseHandling.None;

        RawSessionRow? found = null;
        while (await reader.ReadAsync(ct))
        {
            if (reader.TokenType == JsonToken.PropertyName &&
                string.Equals((string?)reader.Value, "session", StringComparison.Ordinal))
            {
                await reader.ReadAsync(ct);
                if (reader.TokenType == JsonToken.StartObject)
                {
                    found = await ReadSingleSessionObjectStreamingAsync(reader, ct);
                }

                break;
            }
        }

        return found ?? throw new HappierApiException("Session payload missing from upstream response.", "invalid_upstream_response", 502);
    }

    private static async Task<List<RawSessionRow>> ReadSessionRowsStreamingAsync(Stream stream, CancellationToken ct)
    {
        var rows = new List<RawSessionRow>();
        using var sr = new StreamReader(stream, Encoding.UTF8);
        await using var reader = new JsonTextReader(sr);
        reader.DateParseHandling = DateParseHandling.None;

        while (await reader.ReadAsync(ct))
        {
            if (reader.TokenType == JsonToken.PropertyName &&
                string.Equals((string?)reader.Value, "sessions", StringComparison.Ordinal))
            {
                await reader.ReadAsync(ct);
                if (reader.TokenType != JsonToken.StartArray)
                {
                    break;
                }

                while (await reader.ReadAsync(ct) && reader.TokenType != JsonToken.EndArray)
                {
                    if (reader.TokenType == JsonToken.StartObject)
                    {
                        var row = await ReadSingleSessionObjectStreamingAsync(reader, ct);
                        if (!string.IsNullOrWhiteSpace(row.Id))
                        {
                            rows.Add(row);
                        }
                    }
                }

                break;
            }
        }

        return rows;
    }

    private static async Task<RawSessionRow> ReadSingleSessionObjectStreamingAsync(JsonTextReader reader, CancellationToken ct)
    {
        var id = string.Empty;
        var seq = 0;
        long createdAt = 0;
        long updatedAt = 0;
        long? meaningfulActivityAt = null;
        var active = false;
        long activeAt = 0;
        long? archivedAt = null;
        var thinking = false;
        int? lastViewedSessionSeq = null;
        long? unreadSince = null;
        string? latestTurnStatus = null;
        long? latestTurnStatusObservedAt = null;
        int? latestReadyEventSeq = null;
        var hasRuntimeIssue = false;
        string? runtimeActivityState = null;
        int? runtimeActivityActiveCount = null;
        var pendingCount = 0;
        var pendingBlockedCount = 0;
        var pendingPermCount = 0;
        var pendingActionCount = 0;
        string? encryptionMode = null;
        string? dataEncryptionKey = null;
        var metadataVersion = 0;
        string? metadata = null;

        while (await reader.ReadAsync(ct) && reader.TokenType != JsonToken.EndObject)
        {
            if (reader.TokenType != JsonToken.PropertyName)
            {
                continue;
            }

            var prop = (string?)reader.Value;
            // CRITICAL: Skip multi-megabyte agentState blobs directly in the stream without allocating strings!
            if (string.Equals(prop, "agentState", StringComparison.Ordinal))
            {
                await reader.ReadAsync(ct);
                if (reader.TokenType is JsonToken.StartObject or JsonToken.StartArray)
                {
                    await reader.SkipAsync(ct);
                }

                continue;
            }

            await reader.ReadAsync(ct);
            switch (prop)
            {
                case "id":
                    id = reader.Value?.ToString() ?? string.Empty;
                    break;
                case "seq":
                    seq = ConvertToInt(reader.Value);
                    break;
                case "createdAt":
                    createdAt = ConvertToLong(reader.Value);
                    break;
                case "updatedAt":
                    updatedAt = ConvertToLong(reader.Value);
                    break;
                case "meaningfulActivityAt":
                    meaningfulActivityAt = reader.TokenType == JsonToken.Null ? null : ConvertToLong(reader.Value);
                    break;
                case "active":
                    active = reader.Value is true || string.Equals(reader.Value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "activeAt":
                    activeAt = ConvertToLong(reader.Value);
                    break;
                case "archivedAt":
                    archivedAt = reader.TokenType == JsonToken.Null ? null : ConvertToLong(reader.Value);
                    break;
                case "thinking":
                    thinking = reader.Value is true || string.Equals(reader.Value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "lastViewedSessionSeq":
                    lastViewedSessionSeq = reader.TokenType == JsonToken.Null ? null : ConvertToInt(reader.Value);
                    break;
                case "unreadSince":
                    unreadSince = reader.TokenType == JsonToken.Null ? null : ConvertToLong(reader.Value);
                    break;
                case "latestTurnStatus":
                    latestTurnStatus = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "latestTurnStatusObservedAt":
                    latestTurnStatusObservedAt = reader.TokenType == JsonToken.Null ? null : ConvertToLong(reader.Value);
                    break;
                case "latestReadyEventSeq":
                    latestReadyEventSeq = reader.TokenType == JsonToken.Null ? null : ConvertToInt(reader.Value);
                    break;
                case "lastRuntimeIssue":
                    hasRuntimeIssue = reader.TokenType != JsonToken.Null;
                    if (reader.TokenType is JsonToken.StartObject or JsonToken.StartArray)
                    {
                        await reader.SkipAsync(ct);
                    }

                    break;
                case "runtimeActivityState":
                    runtimeActivityState = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "runtimeActivityActiveCount":
                    runtimeActivityActiveCount = reader.TokenType == JsonToken.Null ? null : ConvertToInt(reader.Value);
                    break;
                case "pendingCount":
                    pendingCount = ConvertToInt(reader.Value);
                    break;
                case "pendingBlockedCount":
                    pendingBlockedCount = ConvertToInt(reader.Value);
                    break;
                case "pendingPermissionRequestCount":
                    pendingPermCount = ConvertToInt(reader.Value);
                    break;
                case "pendingUserActionRequestCount":
                    pendingActionCount = ConvertToInt(reader.Value);
                    break;
                case "encryptionMode":
                    encryptionMode = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "dataEncryptionKey":
                    dataEncryptionKey = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "metadataVersion":
                    metadataVersion = ConvertToInt(reader.Value);
                    break;
                case "metadata":
                    if (reader.TokenType == JsonToken.String)
                    {
                        metadata = reader.Value?.ToString();
                    }
                    else if (reader.TokenType == JsonToken.StartObject)
                    {
                        var metaObj = await JObject.LoadAsync(reader, ct);
                        metadata = metaObj.ToString(Formatting.None);
                    }

                    break;
                default:
                    if (reader.TokenType is JsonToken.StartObject or JsonToken.StartArray)
                    {
                        await reader.SkipAsync(ct);
                    }

                    break;
            }
        }

        return new RawSessionRow(
            Id: id,
            Seq: seq,
            CreatedAt: createdAt,
            UpdatedAt: updatedAt,
            MeaningfulActivityAt: meaningfulActivityAt,
            Active: active,
            ActiveAt: activeAt,
            ArchivedAt: archivedAt,
            Thinking: thinking,
            LastViewedSessionSeq: lastViewedSessionSeq,
            UnreadSince: unreadSince,
            LatestTurnStatus: latestTurnStatus,
            LatestTurnStatusObservedAt: latestTurnStatusObservedAt,
            LatestReadyEventSeq: latestReadyEventSeq,
            HasRuntimeIssue: hasRuntimeIssue,
            RuntimeActivityState: runtimeActivityState,
            RuntimeActivityActiveCount: runtimeActivityActiveCount,
            PendingCount: pendingCount,
            PendingBlockedCount: pendingBlockedCount,
            PendingPermissionRequestCount: pendingPermCount,
            PendingUserActionRequestCount: pendingActionCount,
            EncryptionMode: encryptionMode,
            DataEncryptionKey: dataEncryptionKey,
            MetadataVersion: metadataVersion,
            Metadata: metadata);
    }

    private static async Task<(List<RawTranscriptRow> Rows, bool HasMore, int? NextAfterSeq)> FetchMessagesPageAsync(
        HttpClient client,
        string url,
        string token,
        CancellationToken ct)
    {
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, token);
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v1/sessions/:id/messages", ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        var page = ParseLooseJson(body) as JObject
                   ?? throw new HappierApiException("Invalid messages response from Happier server.", "invalid_messages_page", 502);

        var rawArray = page["messages"] as JArray ?? [];
        var rows = new List<RawTranscriptRow>(rawArray.Count);
        foreach (var item in rawArray.OfType<JObject>())
        {
            rows.Add(new RawTranscriptRow(
                Id: item["id"]?.Value<string>() ?? string.Empty,
                Seq: item["seq"]?.Value<int>() ?? 0,
                LocalId: item["localId"]?.Value<string>(),
                CreatedAt: item["createdAt"]?.Value<long>() ?? 0,
                Content: item["content"] as JObject));
        }

        var hasMore = page["hasMore"]?.Value<bool>() ?? false;
        var nextAfterSeq = page["nextAfterSeq"]?.Value<int?>();
        return (rows, hasMore, nextAfterSeq);
    }

    private static List<HappierMessageDto> ExtractAndCollapseMessages(
        IReadOnlyList<RawTranscriptRow> orderedRows,
        HappierEncryptionContext encCtx)
    {
        var result = new List<HappierMessageDto>();
        var pendingToolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pendingToolOrder = new List<string>();
        RawTranscriptRow? lastToolRow = null;

        void FlushPendingTools()
        {
            if (lastToolRow is null || pendingToolOrder.Count == 0)
            {
                return;
            }

            var formattedTools = pendingToolOrder
                .Select(name => pendingToolCounts.TryGetValue(name, out var count) && count > 1
                    ? $"{name} \u00d7{count}"
                    : name)
                .ToList();

            result.Add(new HappierMessageDto
            {
                Id = $"tools-{lastToolRow.Seq}",
                Seq = lastToolRow.Seq,
                Role = "agent",
                Kind = "tools",
                Text = string.Empty,
                Tools = formattedTools,
                Options = [],
                CreatedAt = lastToolRow.CreatedAt
            });

            pendingToolCounts.Clear();
            pendingToolOrder.Clear();
            lastToolRow = null;
        }

        void AddToolCall(RawTranscriptRow row, string toolName)
        {
            var clean = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName.Trim();
            if (!pendingToolCounts.TryAdd(clean, 1))
            {
                pendingToolCounts[clean]++;
            }
            else
            {
                pendingToolOrder.Add(clean);
            }

            lastToolRow = row;
        }

        foreach (var row in orderedRows)
        {
            var decrypted = DecryptTranscriptContent(row.Content, encCtx);
            if (decrypted is not JObject msgObj)
            {
                continue;
            }

            if (IsNoiseArtifactMessage(msgObj))
            {
                continue;
            }

            var role = msgObj["role"]?.Value<string>()?.Trim() ?? string.Empty;
            var body = msgObj["content"];

            if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
            {
                var userText = ExtractUserMessageText(body);
                if (!string.IsNullOrWhiteSpace(userText) && !IsCliCaveatNoise(userText))
                {
                    FlushPendingTools();
                    result.Add(new HappierMessageDto
                    {
                        Id = row.Id,
                        Seq = row.Seq,
                        LocalId = row.LocalId,
                        Role = "user",
                        Kind = "message",
                        Text = userText,
                        Tools = [],
                        Options = [],
                        CreatedAt = row.CreatedAt
                    });
                }

                continue;
            }

            ExtractAgentItems(body, role, out var agentText, out var toolNames, out var eventText);

            foreach (var tool in toolNames)
            {
                AddToolCall(row, tool);
            }

            if (!string.IsNullOrWhiteSpace(agentText) && !IsCliCaveatNoise(agentText))
            {
                FlushPendingTools();
                var (cleanText, options) = ExtractTrailingOptions(agentText);
                if (!string.IsNullOrWhiteSpace(cleanText) || options.Count > 0)
                {
                    result.Add(new HappierMessageDto
                    {
                        Id = row.Id,
                        Seq = row.Seq,
                        LocalId = row.LocalId,
                        Role = "agent",
                        Kind = "message",
                        Text = cleanText,
                        Tools = [],
                        Options = options,
                        CreatedAt = row.CreatedAt
                    });
                }
            }
            else if (!string.IsNullOrWhiteSpace(eventText))
            {
                FlushPendingTools();
                result.Add(new HappierMessageDto
                {
                    Id = row.Id,
                    Seq = row.Seq,
                    LocalId = row.LocalId,
                    Role = "system",
                    Kind = "event",
                    Text = eventText,
                    Tools = [],
                    Options = [],
                    CreatedAt = row.CreatedAt
                });
            }
        }

        FlushPendingTools();
        return result;
    }

    private static JToken? DecryptTranscriptContent(JObject? contentWrapper, HappierEncryptionContext encCtx)
    {
        if (contentWrapper is null)
        {
            return null;
        }

        var t = contentWrapper["t"]?.Value<string>();
        if (string.Equals(t, "plain", StringComparison.OrdinalIgnoreCase))
        {
            return contentWrapper["v"];
        }

        if (string.Equals(t, "encrypted", StringComparison.OrdinalIgnoreCase))
        {
            var cipher = contentWrapper["c"]?.Value<string>();
            return HappierCrypto.DecryptFromBase64(encCtx, cipher);
        }

        return contentWrapper;
    }

    private static bool IsNoiseArtifactMessage(JObject msgObj)
    {
        var happierKind = msgObj["meta"]?["happier"]?["kind"]?.Value<string>();
        if (!string.IsNullOrWhiteSpace(happierKind) &&
            (happierKind.Contains("memory", StringComparison.OrdinalIgnoreCase) ||
             happierKind.Contains("artifact", StringComparison.OrdinalIgnoreCase) ||
             happierKind.Contains("marker", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var dataObj = msgObj["content"]?["data"] as JObject;
        if (dataObj is not null)
        {
            if (dataObj["isSidechain"]?.Value<bool>() == true ||
                dataObj["isMeta"]?.Value<bool>() == true)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCliCaveatNoise(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("<local-command-caveat>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<command-name>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<local-command-stdout>", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractUserMessageText(JToken? body)
    {
        if (body is null)
        {
            return string.Empty;
        }

        if (body.Type == JTokenType.String)
        {
            return body.Value<string>()?.Trim() ?? string.Empty;
        }

        if (body is not JObject obj)
        {
            return string.Empty;
        }

        var type = obj["type"]?.Value<string>();
        if (string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
        {
            return obj["text"]?.Value<string>()?.Trim() ?? string.Empty;
        }

        return ExtractTextBlocks(obj["content"] ?? obj["text"]);
    }

    private static void ExtractAgentItems(
        JToken? body,
        string role,
        out string agentText,
        out List<string> toolNames,
        out string eventText)
    {
        agentText = string.Empty;
        toolNames = [];
        eventText = string.Empty;

        if (body is null)
        {
            return;
        }

        if (body.Type == JTokenType.String)
        {
            agentText = body.Value<string>()?.Trim() ?? string.Empty;
            return;
        }

        if (body is not JObject bodyObj)
        {
            return;
        }

        var bodyType = bodyObj["type"]?.Value<string>();
        if (string.Equals(bodyType, "text", StringComparison.OrdinalIgnoreCase))
        {
            agentText = bodyObj["text"]?.Value<string>()?.Trim() ?? string.Empty;
            return;
        }

        if (string.Equals(bodyType, "acp", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(bodyType, "codex", StringComparison.OrdinalIgnoreCase))
        {
            if (bodyObj["data"] is not JObject dataObj)
            {
                return;
            }

            var dataType = dataObj["type"]?.Value<string>();
            if (string.Equals(dataType, "message", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dataType, "agent_message", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(dataType, "text", StringComparison.OrdinalIgnoreCase))
            {
                agentText = (dataObj["message"]?.Value<string>() ?? dataObj["text"]?.Value<string>())?.Trim() ?? string.Empty;
            }
            else if (string.Equals(dataType, "tool-call", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(dataType, "tool_call", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(dataType, "command_execution", StringComparison.OrdinalIgnoreCase))
            {
                var toolName = dataObj["name"]?.Value<string>()
                               ?? dataObj["toolName"]?.Value<string>()
                               ?? dataObj["command"]?.Value<string>()
                               ?? "tool";
                toolNames.Add(ShortToolLabel(toolName));
            }

            return;
        }

        if (string.Equals(bodyType, "output", StringComparison.OrdinalIgnoreCase))
        {
            if (bodyObj["data"] is not JObject dataObj)
            {
                return;
            }

            var innerType = dataObj["type"]?.Value<string>();
            if (string.Equals(innerType, "user", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var messageContent = dataObj["message"]?["content"] ?? dataObj["text"];
            if (messageContent is JArray blocks)
            {
                var textParts = new List<string>();
                foreach (var block in blocks.OfType<JObject>())
                {
                    var blockType = block["type"]?.Value<string>();
                    if (string.Equals(blockType, "text", StringComparison.OrdinalIgnoreCase))
                    {
                        var part = block["text"]?.Value<string>()?.Trim();
                        if (!string.IsNullOrWhiteSpace(part))
                        {
                            textParts.Add(part);
                        }
                    }
                    else if (string.Equals(blockType, "tool_use", StringComparison.OrdinalIgnoreCase))
                    {
                        var toolName = block["name"]?.Value<string>() ?? "tool";
                        toolNames.Add(ShortToolLabel(toolName));
                    }
                }

                agentText = string.Join("\n\n", textParts);
            }
            else
            {
                agentText = ExtractTextBlocks(messageContent);
            }

            return;
        }

        if (string.Equals(bodyType, "event", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, "event", StringComparison.OrdinalIgnoreCase))
        {
            var evtData = bodyObj["data"] as JObject;
            var evtType = evtData?["type"]?.Value<string>();
            if (string.Equals(evtType, "message", StringComparison.OrdinalIgnoreCase))
            {
                eventText = evtData?["message"]?.Value<string>()?.Trim() ?? string.Empty;
            }
        }
    }

    private static string ExtractTextBlocks(JToken? token)
    {
        if (token is null)
        {
            return string.Empty;
        }

        if (token.Type == JTokenType.String)
        {
            return token.Value<string>()?.Trim() ?? string.Empty;
        }

        if (token is JArray array)
        {
            var parts = array
                .OfType<JObject>()
                .Where(b => string.Equals(b["type"]?.Value<string>(), "text", StringComparison.OrdinalIgnoreCase))
                .Select(b => b["text"]?.Value<string>()?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s));
            return string.Join("\n\n", parts);
        }

        return string.Empty;
    }

    private static string ShortToolLabel(string rawName)
    {
        var trimmed = rawName.Trim();
        return trimmed.Length <= 40 ? trimmed : $"{trimmed[..37]}...";
    }

    private (HappierSessionSummaryDto Summary, bool IsSystemSession) BuildSessionSummary(
        ResolvedHappierConfig cfg,
        RawSessionRow row,
        IReadOnlyDictionary<string, int> pinnedOrderMap,
        bool includeAvailableModels = false)
    {
        var meta = GetOrDecryptSessionMetadata(cfg, row);
        var archived = row.ArchivedAt is > 0;
        var pinOrder = 0;
        var isPinned = !archived && pinnedOrderMap.TryGetValue(row.Id, out pinOrder);
        var section = archived
            ? "archived"
            : isPinned
                ? "pinned"
                : row.Active
                    ? "active"
                    : "inactive";

        var (attentionState, hasUnread, meaningfulAt) = DeriveSessionAttention(row);
        if (archived)
        {
            attentionState = "quiet";
            hasUnread = false;
        }

        var isWorking = !archived && string.Equals(attentionState, "working", StringComparison.Ordinal);

        var summary = new HappierSessionSummaryDto
        {
            Id = row.Id,
            Title = meta.Title,
            Path = meta.Path,
            Host = meta.Host,
            MachineId = meta.MachineId,
            Backend = meta.Backend,
            PermissionMode = meta.PermissionMode,
            CurrentModelId = meta.CurrentModelId,
            ModelPendingSync = meta.ModelPendingSync,
            AvailableModels = includeAvailableModels
                ? ResolveAvailableModels(meta.Backend, meta.AvailableModels)
                : null,
            Section = section,
            Pinned = isPinned,
            PinnedOrder = isPinned ? pinOrder : null,
            AttentionState = attentionState,
            HasUnread = hasUnread,
            LastViewedSessionSeq = row.LastViewedSessionSeq,
            Active = row.Active,
            Thinking = !archived && (row.Thinking || isWorking),
            LatestTurnStatus = row.LatestTurnStatus,
            PendingCount = row.PendingCount,
            PendingAttentionCount = row.PendingPermissionRequestCount + row.PendingUserActionRequestCount + row.PendingBlockedCount,
            Seq = row.Seq,
            CreatedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt,
            ActiveAt = row.ActiveAt,
            MeaningfulActivityAt = meaningfulAt,
            Archived = archived,
            ArchivedAt = archived ? row.ArchivedAt : null
        };
        return (summary, meta.IsSystemSession);
    }

    private CachedSessionMetadata GetOrDecryptSessionMetadata(ResolvedHappierConfig cfg, RawSessionRow row)
    {
        var cacheKey = $"happier-session-meta:{row.Id}:v{row.MetadataVersion}";
        if (memoryCache.TryGetValue(cacheKey, out CachedSessionMetadata? cached) && cached is not null)
        {
            return cached;
        }

        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, row);
        var metaObj = HappierCrypto.DecryptFromBase64(encCtx, row.Metadata) as JObject
                      ?? ParseLooseJson(row.Metadata) as JObject;

        var isSystemSession = metaObj?["systemSessionV1"] is { Type: not JTokenType.Null };
        var path = metaObj?["path"]?.Value<string>()?.Trim() ?? string.Empty;
        var host = metaObj?["host"]?.Value<string>()?.Trim() ?? string.Empty;
        var machineId = metaObj?["machineId"]?.Value<string>()?.Trim() ?? string.Empty;
        var permissionMode = metaObj?["permissionMode"]?.Value<string>()?.Trim() ?? cfg.DefaultPermissionMode;

        var summaryText = metaObj?["summary"]?["text"]?.Value<string>()?.Trim()
                          ?? metaObj?["name"]?.Value<string>()?.Trim();
        var title = !string.IsNullOrWhiteSpace(summaryText)
            ? summaryText
            : !string.IsNullOrWhiteSpace(path)
                ? GetPathTail(path)
                : $"Session {ShortId(row.Id)}";

        var backend = metaObj?["flavor"]?.Value<string>()?.Trim()
                      ?? metaObj?["acpConfiguredBackendV1"]?["backendId"]?.Value<string>()?.Trim()
                      ?? metaObj?["agentRuntimeDescriptorV1"]?["providerId"]?.Value<string>()?.Trim()
                      ?? string.Empty;

        JObject? backendTarget = null;
        if (metaObj?["acpConfiguredBackendV1"]?["backendId"]?.Value<string>() is { Length: > 0 } configuredBackendId)
        {
            backendTarget = new JObject
            {
                ["kind"] = "configuredAcpBackend",
                ["backendId"] = configuredBackendId
            };
        }
        else if (!string.IsNullOrWhiteSpace(backend))
        {
            backendTarget = new JObject
            {
                ["kind"] = "builtInAgent",
                ["agentId"] = backend
            };
        }

        var (currentModelId, modelPendingSync, overrideState, overrideModelId, overrideUpdatedAt, availableModels) =
            ExtractSessionModelState(metaObj);

        if (!isSystemSession && !string.IsNullOrWhiteSpace(backend) && availableModels.Count > 0)
        {
            memoryCache.Set($"{BackendModelsCachePrefix}{backend.ToLowerInvariant()}", availableModels, TimeSpan.FromHours(12));
        }

        var parsed = new CachedSessionMetadata(
            Title: title,
            Path: path,
            Host: host,
            MachineId: machineId,
            Backend: backend,
            PermissionMode: permissionMode,
            BackendTarget: backendTarget,
            IsSystemSession: isSystemSession,
            CurrentModelId: currentModelId,
            ModelPendingSync: modelPendingSync,
            OverrideState: overrideState,
            OverrideModelId: overrideModelId,
            OverrideUpdatedAt: overrideUpdatedAt,
            AvailableModels: availableModels);

        memoryCache.Set(cacheKey, parsed, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromHours(6)
        });

        return parsed;
    }

    private static (
        string? CurrentModelId,
        bool ModelPendingSync,
        string? OverrideState,
        string? OverrideModelId,
        long OverrideUpdatedAt,
        List<HappierModelOptionDto> AvailableModels)
        ExtractSessionModelState(JObject? metaObj)
    {
        if (metaObj is null)
        {
            return (null, false, null, null, 0, []);
        }

        var modelsState = ReadNewestModelsState(metaObj);
        var availableModels = modelsState?.AvailableModels ?? [];

        string? providerModelId = null;
        long providerUpdatedAt = 0;

        if (modelsState is not null && !string.IsNullOrWhiteSpace(modelsState.CurrentModelId))
        {
            providerModelId = modelsState.CurrentModelId;
            providerUpdatedAt = modelsState.UpdatedAt;
        }

        if (metaObj["sessionAppliedModelV1"] is JObject appliedObj &&
            appliedObj["v"]?.Value<int>() == 1)
        {
            var appliedModel = appliedObj["modelId"]?.Value<string>()?.Trim();
            var appliedTs = ConvertToLong(appliedObj["updatedAt"] is JValue aJv ? aJv.Value : null);
            if (!string.IsNullOrWhiteSpace(appliedModel) && appliedTs >= providerUpdatedAt)
            {
                providerModelId = appliedModel;
                providerUpdatedAt = appliedTs;
            }
        }

        if (string.Equals(providerModelId, "default", StringComparison.OrdinalIgnoreCase))
        {
            providerModelId = null;
        }

        string? overrideState = null;
        string? overrideModelId = null;
        long overrideUpdatedAt = 0;

        if (metaObj["modelOverrideV1"] is JObject ovObj &&
            ovObj["v"]?.Value<int>() == 1 &&
            ovObj.ContainsKey("modelId"))
        {
            overrideUpdatedAt = ConvertToLong(ovObj["updatedAt"] is JValue oJv ? oJv.Value : null);
            var rawModel = ovObj["modelId"]?.Type == JTokenType.Null
                ? null
                : ovObj["modelId"]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawModel) &&
                !string.Equals(rawModel, "default", StringComparison.OrdinalIgnoreCase))
            {
                overrideState = "set";
                overrideModelId = rawModel;
            }
            else
            {
                overrideState = "cleared";
            }
        }

        string? currentModelId;
        var modelPendingSync = false;

        if (string.Equals(overrideState, "set", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(overrideModelId) &&
            (overrideUpdatedAt >= providerUpdatedAt || string.IsNullOrWhiteSpace(providerModelId)))
        {
            currentModelId = overrideModelId;
            modelPendingSync = !string.IsNullOrWhiteSpace(providerModelId) &&
                               !string.Equals(overrideModelId, providerModelId, StringComparison.Ordinal);
        }
        else if (string.Equals(overrideState, "cleared", StringComparison.Ordinal) &&
                 overrideUpdatedAt > providerUpdatedAt)
        {
            currentModelId = null;
        }
        else
        {
            currentModelId = providerModelId;
        }

        return (currentModelId, modelPendingSync, overrideState, overrideModelId, overrideUpdatedAt, availableModels);
    }

    private static ParsedModelsState? ReadNewestModelsState(JObject metaObj)
    {
        ParsedModelsState? best = null;
        foreach (var key in new[] { "sessionModelsV1", "acpSessionModelsV1" })
        {
            if (metaObj[key] is not JObject candidateObj || candidateObj["v"]?.Value<int>() != 1)
            {
                continue;
            }

            var updatedAt = ConvertToLong(candidateObj["updatedAt"] is JValue jv ? jv.Value : null);
            var currentModelId = candidateObj["currentModelId"]?.Value<string>()?.Trim() ?? string.Empty;
            var rawAvailable = candidateObj["availableModels"] as JArray ?? [];

            var parsedModels = new List<HappierModelOptionDto>(rawAvailable.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in rawAvailable.OfType<JObject>())
            {
                var id = item["id"]?.Value<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(id) ||
                    string.Equals(id, "default", StringComparison.OrdinalIgnoreCase) ||
                    !seen.Add(id))
                {
                    continue;
                }

                var name = item["name"]?.Value<string>()?.Trim();
                var desc = item["description"]?.Value<string>()?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length > 140)
                {
                    desc = $"{desc[..137]}...";
                }

                parsedModels.Add(new HappierModelOptionDto
                {
                    Id = id,
                    Name = !string.IsNullOrWhiteSpace(name) ? name : id,
                    Description = string.IsNullOrWhiteSpace(desc) ? null : desc
                });
            }

            if (best is null || updatedAt > best.UpdatedAt)
            {
                best = new ParsedModelsState(currentModelId, updatedAt, parsedModels, rawAvailable);
            }
        }

        return best;
    }

    private static JObject? ReadNewestConfigOptionOverridesRoot(JObject metaObj)
    {
        JObject? best = null;
        long bestTs = -1;
        foreach (var key in new[] { "sessionConfigOptionOverridesV1", "acpConfigOptionOverridesV1" })
        {
            if (metaObj[key] is not JObject candidate ||
                candidate["v"]?.Value<int>() != 1 ||
                candidate["overrides"] is not JObject)
            {
                continue;
            }

            var ts = ConvertToLong(candidate["updatedAt"] is JValue jv ? jv.Value : null);
            if (best is null || ts > bestTs)
            {
                best = candidate;
                bestTs = ts;
            }
        }

        return best;
    }

    private List<HappierModelOptionDto> ResolveAvailableModels(
        string backend,
        IReadOnlyList<HappierModelOptionDto> sessionModels)
    {
        if (sessionModels.Count > 0)
        {
            return sessionModels.ToList();
        }

        if (!string.IsNullOrWhiteSpace(backend))
        {
            var cacheKey = $"{BackendModelsCachePrefix}{backend.ToLowerInvariant()}";
            if (memoryCache.TryGetValue(cacheKey, out List<HappierModelOptionDto>? cached) &&
                cached is { Count: > 0 })
            {
                return cached.ToList();
            }

            if (StaticBackendModels.TryGetValue(backend, out var staticModels))
            {
                return staticModels.ToList();
            }
        }

        return [];
    }

    private Dictionary<string, List<HappierModelOptionDto>> BuildModelsByBackendCatalog()
    {
        var dict = new Dictionary<string, List<HappierModelOptionDto>>(StringComparer.Ordinal);
        foreach (var b in BuiltInBackends)
        {
            dict[b.Id] = ResolveAvailableModels(b.Id, []);
        }

        return dict;
    }

    private HappierEncryptionContext GetOrResolveSessionEncryptionContext(
        HappierCredentials credentials,
        RawSessionRow row)
    {
        var cacheKey = $"happier-session-enc:{row.Id}:{row.EncryptionMode}:{row.DataEncryptionKey?.GetHashCode() ?? 0}";
        if (memoryCache.TryGetValue(cacheKey, out HappierEncryptionContext? cached) && cached is not null)
        {
            return cached;
        }

        var resolved = HappierCrypto.ResolveSessionEncryptionContext(credentials, row.EncryptionMode, row.DataEncryptionKey);
        memoryCache.Set(cacheKey, resolved, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromHours(6)
        });
        return resolved;
    }

    private void CacheRecentDirectories(IEnumerable<HappierSessionSummaryDto> sessions)
    {
        var dirs = sessions
            .Select(s => s.Path.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .Take(12)
            .ToList();
        if (dirs.Count > 0)
        {
            memoryCache.Set("happier-recent-dirs", dirs, TimeSpan.FromHours(12));
        }
    }

    private List<string> GetCachedRecentDirectories(string defaultDirectory, IReadOnlyList<HappierMachineDto> machines)
    {
        var set = new List<string>();
        void AddDir(string? candidate)
        {
            var clean = candidate?.Trim();
            if (!string.IsNullOrWhiteSpace(clean) && !set.Contains(clean, StringComparer.Ordinal))
            {
                set.Add(clean);
            }
        }

        AddDir(defaultDirectory);
        if (memoryCache.TryGetValue("happier-recent-dirs", out List<string>? cached) && cached is not null)
        {
            foreach (var dir in cached)
            {
                AddDir(dir);
            }
        }

        foreach (var machine in machines)
        {
            AddDir(machine.HomeDir);
        }

        return set.Take(12).ToList();
    }

    private async Task<ResolvedHappierConfig> RequireConfiguredAsync()
    {
        var cfg = await ResolveRuntimeConfigAsync();
        if (cfg.Credentials is null)
        {
            throw new HappierApiException(
                "Happier credentials are not configured yet. Set Happier:AccessKeyJson in configuration or Global Settings.",
                "happier_unconfigured",
                503);
        }

        return cfg;
    }

    private async Task<ResolvedHappierConfig> ResolveRuntimeConfigAsync()
    {
        var opt = happierOptions.Value;

        var globalServerUrl = await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierServerUrl);
        var serverUrl = FirstNonBlank(opt.ServerUrl, globalServerUrl, "https://happier.aiursoft.com")
            .TrimEnd('/');

        var globalAccessKeyJson = await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierAccessKeyJson);
        var accessKeyJson = FirstNonBlank(opt.AccessKeyJson, globalAccessKeyJson, string.Empty);

        var credentials = HappierCrypto.TryParseCredentials(
            accessKeyJson: accessKeyJson,
            token: opt.Token,
            machineKeyBase64: opt.MachineKey,
            publicKeyBase64: opt.PublicKey,
            legacySecretBase64: opt.LegacySecret);

        var defaultMachineId = FirstNonBlank(
            opt.DefaultMachineId,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultMachineId),
            string.Empty);
        var defaultDirectory = FirstNonBlank(
            opt.DefaultDirectory,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultDirectory),
            "/home/anduin");
        var defaultBackend = FirstNonBlank(
            opt.DefaultBackend,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultBackend),
            "agy");
        var defaultPermissionMode = FirstNonBlank(
            opt.DefaultPermissionMode,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierDefaultPermissionMode),
            "yolo");

        return new ResolvedHappierConfig(
            ServerUrl: serverUrl,
            Credentials: credentials,
            DefaultMachineId: defaultMachineId,
            DefaultDirectory: defaultDirectory,
            DefaultBackend: defaultBackend,
            DefaultPermissionMode: defaultPermissionMode);
    }

    private static HttpRequestMessage CreateAuthorizedRequest(
        HttpMethod method,
        string url,
        string token,
        JToken? jsonBody = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (jsonBody is not null)
        {
            req.Content = new StringContent(jsonBody.ToString(Formatting.None), Encoding.UTF8, "application/json");
        }

        return req;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string endpointName, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new HappierApiException(
                $"Upstream Happier server rejected credentials ({(int)response.StatusCode}) on {endpointName}.",
                "upstream_unauthorized",
                502);
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new HappierApiException(
                $"Happier resource not found on {endpointName}.",
                "not_found",
                404);
        }

        var snippet = await response.Content.ReadAsStringAsync(ct);
        if (snippet.Length > 240)
        {
            snippet = snippet[..240];
        }

        throw new HappierApiException(
            $"Upstream Happier request to {endpointName} failed with HTTP {(int)response.StatusCode}: {snippet}",
            "upstream_http_error",
            502);
    }

    private static string RequireSessionId(string? sessionId)
    {
        var clean = sessionId?.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 128)
        {
            throw new HappierApiException("Invalid session ID.", "invalid_session_id", 400);
        }

        return clean;
    }

    private static string FirstNonBlank(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return string.Empty;
    }

    private static string GetPathTail(string path)
    {
        var trimmed = path.Trim().TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(trimmed))
        {
            return "/";
        }

        var idx = trimmed.LastIndexOfAny(['/', '\\']);
        return idx >= 0 && idx < trimmed.Length - 1 ? trimmed[(idx + 1)..] : trimmed;
    }

    private static string ShortId(string id)
    {
        return id.Length <= 8 ? id : id[..8];
    }

    private static int ConvertToInt(object? value)
    {
        return value switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }

    private static long ConvertToLong(object? value)
    {
        return value switch
        {
            long l => l,
            int i => i,
            string s when long.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }
}
