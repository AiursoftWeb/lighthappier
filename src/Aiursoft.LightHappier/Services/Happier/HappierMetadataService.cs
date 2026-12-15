using System.Net.WebSockets;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierMetadataService(
    HappierRelayHttpClient relayHttp,
    HappierSocketRpcClient socketRpcClient,
    IMemoryCache memoryCache,
    ILogger<HappierMetadataService> logger) : IScopedDependency
{
    private const string BackendModelsCachePrefix = "happier-backend-models:";
    private const string BackendConfigOptionsCachePrefix = "happier-backend-config-options:";
    private const string BackendModesCachePrefix = "happier-backend-modes:";
    private const string RecentDirsCacheKey = "happier-recent-dirs";

    internal static readonly IReadOnlyList<HappierBackendOptionDto> BuiltInBackends =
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

    public static string? NormalizePermissionMode(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        return trimmed.ToLowerInvariant() switch
        {
            "default" => "default",
            "yolo" or "bypasspermissions" or "bypass-permissions" or "bypass_permissions" or "full-access" or "full_access" => "yolo",
            "safe-yolo" or "safe_yolo" or "acceptedits" or "accept-edits" or "accept_edits" or "auto" => "safe-yolo",
            "read-only" or "read_only" or "readonly" or "ro" or "dontask" or "dont-ask" => "read-only",
            "plan" => "plan",
            _ => null
        };
    }

    public static (string ModelId, string? ExtractedEffort) SplitLegacyFamilyEffortModelId(
        string modelId,
        IReadOnlyList<HappierModelOptionDto> availableModels)
    {
        var clean = modelId.Trim();
        if (string.IsNullOrEmpty(clean) || availableModels.Count == 0)
        {
            return (clean, null);
        }

        if (availableModels.Any(m => string.Equals(m.Id, clean, StringComparison.Ordinal)))
        {
            return (clean, null);
        }

        var matchedFamily = availableModels
            .Select(m => m.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id) &&
                         clean.Length > id.Length + 1 &&
                         clean.StartsWith($"{id}-", StringComparison.Ordinal))
            .OrderByDescending(id => id.Length)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(matchedFamily))
        {
            return (clean, null);
        }

        var suffix = clean[(matchedFamily.Length + 1)..].Trim();
        return string.IsNullOrWhiteSpace(suffix)
            ? (clean, null)
            : (matchedFamily, suffix);
    }

    public static void ApplyModelOverrideToMetadata(JObject metaObj, string? desiredModelId, long desiredUpdatedAt)
    {
        var cleanModel = desiredModelId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModel, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModel = string.Empty;
        }

        var modelsState = ReadNewestModelsState(metaObj);
        string? normalizedEffortConfigId = null;
        string? normalizedEffortValue = null;
        if (!string.IsNullOrEmpty(cleanModel) && modelsState is not null)
        {
            var (familyId, extractedEffort) = SplitLegacyFamilyEffortModelId(cleanModel, modelsState.AvailableModels);
            if (!string.IsNullOrWhiteSpace(extractedEffort))
            {
                var effortConfigId = ResolveEffortConfigOptionId(metaObj, modelsState, familyId);
                if (!string.IsNullOrWhiteSpace(effortConfigId))
                {
                    cleanModel = familyId;
                    normalizedEffortConfigId = effortConfigId;
                    normalizedEffortValue = extractedEffort;
                }
            }
        }

        var prevOverrideUpdatedAt = HappierValueParsing.ConvertToLong(
            metaObj["modelOverrideV1"]?["updatedAt"] is JValue jv ? jv.Value : null);
        var emittedUpdatedAt = Math.Max(desiredUpdatedAt, prevOverrideUpdatedAt + 1);

        metaObj["modelOverrideV1"] = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = emittedUpdatedAt,
            ["modelId"] = string.IsNullOrEmpty(cleanModel) ? JValue.CreateNull() : new JValue(cleanModel)
        };

        // Retire config option overrides owned by the provider-confirmed previous model (matching Happier publish.ts).
        if (modelsState is not null &&
            !string.IsNullOrWhiteSpace(modelsState.CurrentModelId) &&
            !string.Equals(modelsState.CurrentModelId, cleanModel, StringComparison.Ordinal))
        {
            var prevModelObj = modelsState.RawAvailableModels
                .OfType<JObject>()
                .FirstOrDefault(m => string.Equals(m["id"]?.Value<string>()?.Trim(), modelsState.CurrentModelId, StringComparison.Ordinal));
            if (prevModelObj?["modelOptions"] is JArray modelOptsArr && modelOptsArr.Count > 0)
            {
                var optionIds = modelOptsArr
                    .OfType<JObject>()
                    .Select(o => o["id"]?.Value<string>()?.Trim())
                    .Where(id => !string.IsNullOrWhiteSpace(id) &&
                                 !string.Equals(id, normalizedEffortConfigId, StringComparison.Ordinal))
                    .Select(id => id!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (optionIds.Count > 0)
                {
                    var prevRoot = ReadNewestConfigOptionOverridesRoot(metaObj);
                    var prevRootUpdatedAt = prevRoot is not null
                        ? HappierValueParsing.ConvertToLong(prevRoot["updatedAt"] is JValue rJv ? rJv.Value : null)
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
                            ? HappierValueParsing.ConvertToLong(existingEntry["updatedAt"] is JValue eJv ? eJv.Value : null)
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

                    if (mutatedAny)
                    {
                        var nextRoot = new JObject
                        {
                            ["v"] = 1,
                            ["updatedAt"] = maxEntryUpdatedAt,
                            ["overrides"] = nextOverrides
                        };
                        metaObj["sessionConfigOptionOverridesV1"] = nextRoot;
                        metaObj["acpConfigOptionOverridesV1"] = (JObject)nextRoot.DeepClone();
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(normalizedEffortConfigId) && !string.IsNullOrWhiteSpace(normalizedEffortValue))
        {
            ApplyConfigOptionOverrideToMetadata(metaObj, normalizedEffortConfigId, normalizedEffortValue, emittedUpdatedAt + 2);
        }
    }

    public static string ApplyConfigOptionOverrideToMetadata(
        JObject metaObj,
        string configId,
        string? desiredValue,
        long desiredUpdatedAt)
    {
        var cleanConfigId = configId.Trim();
        if (string.IsNullOrWhiteSpace(cleanConfigId))
        {
            throw new HappierApiException("Config option ID is required.", "invalid_config_option", 400);
        }

        // Map provider-neutral reasoning_effort to thought_level when the session advertises thought_level (e.g. agy).
        if (string.Equals(cleanConfigId, "reasoning_effort", StringComparison.Ordinal) &&
            SessionAdvertisesConfigOptionId(metaObj, "thought_level"))
        {
            cleanConfigId = "thought_level";
        }

        var cleanVal = desiredValue?.Trim();
        var isClear = string.IsNullOrWhiteSpace(cleanVal);

        var prevRoot = ReadNewestConfigOptionOverridesRoot(metaObj);
        var prevRootUpdatedAt = prevRoot is not null
            ? HappierValueParsing.ConvertToLong(prevRoot["updatedAt"] is JValue rJv ? rJv.Value : null)
            : 0;
        var nextOverrides = prevRoot?["overrides"] is JObject existingOverrides
            ? (JObject)existingOverrides.DeepClone()
            : new JObject();

        var existingEntry = nextOverrides[cleanConfigId] as JObject;
        var prevEntryUpdatedAt = existingEntry is not null
            ? HappierValueParsing.ConvertToLong(existingEntry["updatedAt"] is JValue eJv ? eJv.Value : null)
            : 0;

        var nextEntryUpdatedAt = Math.Max(desiredUpdatedAt, prevEntryUpdatedAt + 1);
        nextOverrides[cleanConfigId] = new JObject
        {
            ["updatedAt"] = nextEntryUpdatedAt,
            ["value"] = isClear ? JValue.CreateNull() : ConvertConfigOverrideValueToken(metaObj, cleanConfigId, cleanVal!)
        };

        var nextRootUpdatedAt = Math.Max(prevRootUpdatedAt, nextEntryUpdatedAt);
        var nextRoot = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = nextRootUpdatedAt,
            ["overrides"] = nextOverrides
        };

        metaObj["sessionConfigOptionOverridesV1"] = nextRoot;
        metaObj["acpConfigOptionOverridesV1"] = (JObject)nextRoot.DeepClone();
        return cleanConfigId;
    }

    public static void ApplySessionModeOverrideToMetadata(
        JObject metaObj,
        string? desiredModeId,
        long desiredUpdatedAt)
    {
        var cleanMode = desiredModeId?.Trim() ?? string.Empty;
        if (string.Equals(cleanMode, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanMode = string.Empty;
        }

        long prevUpdatedAt = 0;
        foreach (var key in new[] { "sessionModeOverrideV1", "acpSessionModeOverrideV1" })
        {
            if (metaObj[key] is JObject existing)
            {
                var ts = HappierValueParsing.ConvertToLong(existing["updatedAt"] is JValue jv ? jv.Value : null);
                if (ts > prevUpdatedAt)
                {
                    prevUpdatedAt = ts;
                }
            }
        }

        var emittedUpdatedAt = Math.Max(desiredUpdatedAt, prevUpdatedAt + 1);
        var nextOverride = new JObject
        {
            ["v"] = 1,
            ["updatedAt"] = emittedUpdatedAt,
            ["modeId"] = string.IsNullOrEmpty(cleanMode) ? JValue.CreateNull() : new JValue(cleanMode)
        };

        metaObj["sessionModeOverrideV1"] = nextOverride;
        metaObj["acpSessionModeOverrideV1"] = (JObject)nextOverride.DeepClone();
    }

    public static long ApplyPermissionModeToMetadata(
        JObject metaObj,
        string canonicalPermissionMode,
        long desiredUpdatedAt)
    {
        var prevUpdatedAt = HappierValueParsing.ConvertToLong(
            metaObj["permissionModeUpdatedAt"] is JValue jv ? jv.Value : null);
        var nextUpdatedAt = Math.Max(desiredUpdatedAt, prevUpdatedAt + 1);
        metaObj["permissionMode"] = canonicalPermissionMode;
        metaObj["permissionModeUpdatedAt"] = nextUpdatedAt;
        return nextUpdatedAt;
    }

    internal HappierEncryptionContext GetOrResolveSessionEncryptionContext(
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

    internal CachedSessionMetadata GetOrDecryptSessionMetadata(ResolvedHappierConfig cfg, RawSessionRow row)
    {
        var cacheKey = $"happier-session-meta:{row.Id}:v{row.MetadataVersion}";
        if (memoryCache.TryGetValue(cacheKey, out CachedSessionMetadata? cached) && cached is not null)
        {
            return cached;
        }

        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, row);
        var metaObj = HappierCrypto.DecryptFromBase64(encCtx, row.Metadata) as JObject
                      ?? HappierValueParsing.ParseLooseJson(row.Metadata) as JObject;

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
                ? HappierValueParsing.GetPathTail(path)
                : $"Session {HappierValueParsing.ShortId(row.Id)}";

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
        var configOptions = ExtractSessionConfigOptions(metaObj, currentModelId);
        var (agentModeId, agentModeUpdatedAt, sessionModePendingSync, availableSessionModes) =
            ExtractSessionModesState(metaObj);
        var vendorResumeId = ExtractVendorResumeId(metaObj, backend);
        var runtimeDescriptor = metaObj?["agentRuntimeDescriptorV1"] is JObject descObj
            ? (JObject)descObj.DeepClone()
            : null;
        var permissionModeUpdatedAt = HappierValueParsing.ConvertToLong(
            metaObj?["permissionModeUpdatedAt"] is JValue pmJv ? pmJv.Value : null);
        var rawTranscriptStorage = metaObj?["transcriptStorage"]?.Value<string>()?.Trim();
        var transcriptStorage = rawTranscriptStorage is "direct" or "persisted" ? rawTranscriptStorage : null;

        if (!isSystemSession && !string.IsNullOrWhiteSpace(backend))
        {
            var backendKey = backend.ToLowerInvariant();
            if (availableModels.Count > 0)
            {
                memoryCache.Set($"{BackendModelsCachePrefix}{backendKey}", availableModels, TimeSpan.FromHours(12));
            }

            if (configOptions.Count > 0)
            {
                memoryCache.Set($"{BackendConfigOptionsCachePrefix}{backendKey}", configOptions, TimeSpan.FromHours(12));
            }

            if (availableSessionModes.Count > 0)
            {
                memoryCache.Set($"{BackendModesCachePrefix}{backendKey}", availableSessionModes, TimeSpan.FromHours(12));
            }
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
            AvailableModels: availableModels,
            VendorResumeId: vendorResumeId,
            AgentRuntimeDescriptorV1: runtimeDescriptor,
            PermissionModeUpdatedAt: permissionModeUpdatedAt,
            AgentModeId: agentModeId,
            AgentModeUpdatedAt: agentModeUpdatedAt,
            TranscriptStorage: transcriptStorage,
            ConfigOptions: configOptions,
            AvailableSessionModes: availableSessionModes,
            SessionModePendingSync: sessionModePendingSync);

        memoryCache.Set(cacheKey, parsed, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromHours(6)
        });

        return parsed;
    }

    internal void InvalidateSessionMetadataVersions(string cleanSessionId, params int[] versions)
    {
        foreach (var v in versions)
        {
            memoryCache.Remove($"happier-session-meta:{cleanSessionId}:v{v}");
        }
    }

    internal async Task<(bool Succeeded, int NewVersion, string NewWireMetadata)> TryUpdateSessionMetadataViaSocketAsync(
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
                    var refreshed = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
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

    internal async Task<(int NewVersion, string NewWireMetadata)> PatchSessionMetadataViaHttpAsync(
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

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var metaObj = DecryptOrCloneMetadataForMutation(encCtx, currentMetadataRaw, decryptFailureMessage);
            mutateMetadata(metaObj);

            var wirePayload = SerializeMetadataForWire(encCtx, metaObj);
            var respObj = await relayHttp.PatchSessionMetadataOnceAsync(cfg, cleanSessionId, wirePayload, currentVersion, ct);
            if (respObj?["success"]?.Value<bool>() == true)
            {
                var newVersion = respObj["metadata"]?["version"]?.Value<int>() ?? (currentVersion + 1);
                InvalidateSessionMetadataVersions(cleanSessionId, currentVersion, newVersion);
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
                    var refreshed = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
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

    internal List<HappierModelOptionDto> ResolveAvailableModels(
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

    internal Dictionary<string, List<HappierModelOptionDto>> BuildModelsByBackendCatalog()
    {
        var dict = new Dictionary<string, List<HappierModelOptionDto>>(StringComparer.Ordinal);
        foreach (var b in BuiltInBackends)
        {
            dict[b.Id] = ResolveAvailableModels(b.Id, []);
        }

        return dict;
    }

    internal Dictionary<string, List<HappierConfigOptionDto>> BuildConfigOptionsByBackendCatalog()
    {
        var dict = new Dictionary<string, List<HappierConfigOptionDto>>(StringComparer.Ordinal);
        foreach (var b in BuiltInBackends)
        {
            if (memoryCache.TryGetValue($"{BackendConfigOptionsCachePrefix}{b.Id.ToLowerInvariant()}", out List<HappierConfigOptionDto>? cached) &&
                cached is { Count: > 0 })
            {
                dict[b.Id] = cached.ToList();
            }
        }

        return dict;
    }

    internal Dictionary<string, List<HappierSessionModeOptionDto>> BuildModesByBackendCatalog()
    {
        var dict = new Dictionary<string, List<HappierSessionModeOptionDto>>(StringComparer.Ordinal);
        foreach (var b in BuiltInBackends)
        {
            if (memoryCache.TryGetValue($"{BackendModesCachePrefix}{b.Id.ToLowerInvariant()}", out List<HappierSessionModeOptionDto>? cached) &&
                cached is { Count: > 0 })
            {
                dict[b.Id] = cached.ToList();
            }
        }

        return dict;
    }

    internal void CacheRecentDirectories(IEnumerable<HappierSessionSummaryDto> sessions)
    {
        var dirs = sessions
            .Select(s => s.Path.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal)
            .Take(12)
            .ToList();
        if (dirs.Count > 0)
        {
            memoryCache.Set(RecentDirsCacheKey, dirs, TimeSpan.FromHours(12));
        }
    }

    internal List<string> GetCachedRecentDirectories(string defaultDirectory, IReadOnlyList<HappierMachineDto> machines)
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
        if (memoryCache.TryGetValue(RecentDirsCacheKey, out List<string>? cached) && cached is not null)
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

    internal static HappierMachineDto DecryptMachineDto(HappierCredentials credentials, RawMachineRow row)
    {
        var encCtx = HappierCrypto.ResolveMachineEncryptionContext(credentials, row.DataEncryptionKey);
        var meta = HappierCrypto.DecryptFromBase64(encCtx, row.Metadata) as JObject
                   ?? HappierValueParsing.ParseLooseJson(row.Metadata) as JObject;

        var host = meta?["host"]?.Value<string>()?.Trim();
        var platform = meta?["platform"]?.Value<string>()?.Trim() ?? string.Empty;
        var homeDir = meta?["homeDir"]?.Value<string>()?.Trim() ?? string.Empty;

        return new HappierMachineDto
        {
            Id = row.Id,
            Host = !string.IsNullOrWhiteSpace(host) ? host : HappierValueParsing.ShortId(row.Id),
            Platform = platform,
            HomeDir = homeDir,
            Active = row.Active,
            ActiveAt = row.ActiveAt
        };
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
                        ?? HappierValueParsing.ParseLooseJson(currentMetadataRaw) as JObject;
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
            var appliedTs = HappierValueParsing.ConvertToLong(appliedObj["updatedAt"] is JValue aJv ? aJv.Value : null);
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
            overrideUpdatedAt = HappierValueParsing.ConvertToLong(ovObj["updatedAt"] is JValue oJv ? oJv.Value : null);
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

        var normalizedProviderFamily = !string.IsNullOrWhiteSpace(providerModelId)
            ? SplitLegacyFamilyEffortModelId(providerModelId, availableModels).ModelId
            : null;
        var normalizedOverrideFamily = !string.IsNullOrWhiteSpace(overrideModelId)
            ? SplitLegacyFamilyEffortModelId(overrideModelId, availableModels).ModelId
            : null;

        if (string.Equals(overrideState, "set", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(normalizedOverrideFamily) &&
            (overrideUpdatedAt >= providerUpdatedAt || string.IsNullOrWhiteSpace(normalizedProviderFamily)))
        {
            currentModelId = normalizedOverrideFamily;
            modelPendingSync = !string.IsNullOrWhiteSpace(normalizedProviderFamily) &&
                               !string.Equals(normalizedOverrideFamily, normalizedProviderFamily, StringComparison.Ordinal);
        }
        else if (string.Equals(overrideState, "cleared", StringComparison.Ordinal) &&
                 overrideUpdatedAt > providerUpdatedAt)
        {
            currentModelId = null;
        }
        else
        {
            currentModelId = normalizedProviderFamily;
        }

        return (currentModelId, modelPendingSync, overrideState, normalizedOverrideFamily ?? overrideModelId, overrideUpdatedAt, availableModels);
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

            var updatedAt = HappierValueParsing.ConvertToLong(candidateObj["updatedAt"] is JValue jv ? jv.Value : null);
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

                List<HappierConfigOptionDto>? parsedModelOptions = null;
                if (item["modelOptions"] is JArray modelOptsRaw && modelOptsRaw.Count > 0)
                {
                    var parsedOpts = ParseConfigOptionsArray(modelOptsRaw, overridesObj: null, stateUpdatedAt: updatedAt);
                    if (parsedOpts.Count > 0)
                    {
                        parsedModelOptions = parsedOpts;
                    }
                }

                parsedModels.Add(new HappierModelOptionDto
                {
                    Id = id,
                    Name = !string.IsNullOrWhiteSpace(name) ? name : id,
                    Description = string.IsNullOrWhiteSpace(desc) ? null : desc,
                    ModelOptions = parsedModelOptions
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

            var ts = HappierValueParsing.ConvertToLong(candidate["updatedAt"] is JValue jv ? jv.Value : null);
            if (best is null || ts > bestTs)
            {
                best = candidate;
                bestTs = ts;
            }
        }

        return best;
    }

    private static readonly IReadOnlyDictionary<string, string> BackendResumeIdFieldMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["agy"] = "agySessionId",
            ["claude"] = "claudeSessionId",
            ["codex"] = "codexSessionId",
            ["gemini"] = "geminiSessionId",
            ["opencode"] = "opencodeSessionId",
            ["copilot"] = "copilotSessionId",
            ["cursor"] = "cursorSessionId",
            ["pi"] = "piSessionId",
            ["kimi"] = "kimiSessionId",
            ["qwen"] = "qwenSessionId",
            ["auggie"] = "auggieSessionId",
            ["kilo"] = "kiloSessionId",
            ["kiro"] = "kiroSessionId",
            ["devin"] = "devinSessionId",
            ["fx"] = "fxSessionId",
            ["droid"] = "droidSessionId",
            ["codebuddy"] = "codebuddySessionId",
            ["grok"] = "grokSessionId"
        };

    internal static string? ExtractVendorResumeId(JObject? metaObj, string backend)
    {
        if (metaObj is null)
        {
            return null;
        }

        var cleanBackend = backend.Trim();
        if (!string.IsNullOrEmpty(cleanBackend))
        {
            if (BackendResumeIdFieldMap.TryGetValue(cleanBackend, out var mappedField))
            {
                var mapped = metaObj[mappedField]?.Value<string>()?.Trim();
                if (!string.IsNullOrWhiteSpace(mapped))
                {
                    return mapped;
                }
            }

            var dynamicField = metaObj[$"{cleanBackend}SessionId"]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(dynamicField))
            {
                return dynamicField;
            }
        }

        var fromRuntimeDescriptor = HappierValueParsing.FirstNonBlank(
            metaObj["agentRuntimeDescriptorV1"]?["vendorSessionId"]?.Value<string>(),
            metaObj["agentRuntimeDescriptorV1"]?["sessionId"]?.Value<string>(),
            metaObj["acpSessionId"]?.Value<string>());
        if (!string.IsNullOrWhiteSpace(fromRuntimeDescriptor))
        {
            return fromRuntimeDescriptor;
        }

        foreach (var field in BackendResumeIdFieldMap.Values)
        {
            var candidate = metaObj[field]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static (
        string? CurrentModeId,
        long ModeUpdatedAt,
        bool ModePendingSync,
        List<HappierSessionModeOptionDto> AvailableModes)
        ExtractSessionModesState(JObject? metaObj)
    {
        if (metaObj is null)
        {
            return (null, 0, false, []);
        }

        string? providerModeId = null;
        long providerUpdatedAt = 0;
        var availableModes = new List<HappierSessionModeOptionDto>();

        foreach (var key in new[] { "sessionModesV1", "acpSessionModesV1" })
        {
            if (metaObj[key] is not JObject modesObj || modesObj["v"]?.Value<int>() != 1)
            {
                continue;
            }

            var ts = HappierValueParsing.ConvertToLong(modesObj["updatedAt"] is JValue jv ? jv.Value : null);
            if (availableModes.Count > 0 && ts <= providerUpdatedAt)
            {
                continue;
            }

            var parsedModes = new List<HappierSessionModeOptionDto>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (modesObj["availableModes"] is JArray rawModes)
            {
                foreach (var item in rawModes.OfType<JObject>())
                {
                    var id = item["id"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    {
                        continue;
                    }

                    var name = item["name"]?.Value<string>()?.Trim();
                    var desc = item["description"]?.Value<string>()?.Trim();
                    parsedModes.Add(new HappierSessionModeOptionDto
                    {
                        Id = id,
                        Name = !string.IsNullOrWhiteSpace(name) ? name : id,
                        Description = string.IsNullOrWhiteSpace(desc) ? null : desc
                    });
                }
            }

            var currentMode = modesObj["currentModeId"]?.Value<string>()?.Trim();
            if (string.Equals(currentMode, "default", StringComparison.OrdinalIgnoreCase))
            {
                currentMode = null;
            }

            providerModeId = string.IsNullOrWhiteSpace(currentMode) ? null : currentMode;
            providerUpdatedAt = Math.Max(0, ts);
            availableModes = parsedModes;
        }

        string? overrideState = null;
        string? overrideModeId = null;
        long overrideUpdatedAt = 0;

        foreach (var key in new[] { "sessionModeOverrideV1", "acpSessionModeOverrideV1" })
        {
            if (metaObj[key] is not JObject ovObj ||
                ovObj["v"]?.Value<int>() != 1 ||
                !ovObj.ContainsKey("modeId"))
            {
                continue;
            }

            var ts = HappierValueParsing.ConvertToLong(ovObj["updatedAt"] is JValue jv ? jv.Value : null);
            if (overrideState is not null && ts <= overrideUpdatedAt)
            {
                continue;
            }

            overrideUpdatedAt = Math.Max(0, ts);
            var rawMode = ovObj["modeId"]?.Type == JTokenType.Null
                ? null
                : ovObj["modeId"]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawMode) &&
                !string.Equals(rawMode, "default", StringComparison.OrdinalIgnoreCase))
            {
                overrideState = "set";
                overrideModeId = rawMode;
            }
            else
            {
                overrideState = "cleared";
                overrideModeId = null;
            }
        }

        if (string.Equals(overrideState, "set", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(overrideModeId) &&
            (overrideUpdatedAt >= providerUpdatedAt || string.IsNullOrWhiteSpace(providerModeId)))
        {
            var pending = !string.IsNullOrWhiteSpace(providerModeId) &&
                          !string.Equals(overrideModeId, providerModeId, StringComparison.Ordinal);
            return (overrideModeId, overrideUpdatedAt, pending, availableModes);
        }

        if (string.Equals(overrideState, "cleared", StringComparison.Ordinal) &&
            overrideUpdatedAt > providerUpdatedAt)
        {
            return (null, overrideUpdatedAt, false, availableModes);
        }

        return (providerModeId, providerUpdatedAt, false, availableModes);
    }

    private static List<HappierConfigOptionDto> ExtractSessionConfigOptions(
        JObject? metaObj,
        string? currentModelId)
    {
        if (metaObj is null)
        {
            return [];
        }

        var overridesRoot = ReadNewestConfigOptionOverridesRoot(metaObj);
        var overridesObj = overridesRoot?["overrides"] as JObject;

        JArray? bestConfigArray = null;
        long bestUpdatedAt = -1;
        foreach (var key in new[] { "sessionConfigOptionsV1", "acpConfigOptionsV1" })
        {
            if (metaObj[key] is not JObject candidate ||
                candidate["v"]?.Value<int>() != 1 ||
                candidate["configOptions"] is not JArray arr)
            {
                continue;
            }

            var ts = HappierValueParsing.ConvertToLong(candidate["updatedAt"] is JValue jv ? jv.Value : null);
            if (bestConfigArray is null || ts > bestUpdatedAt)
            {
                bestConfigArray = arr;
                bestUpdatedAt = ts;
            }
        }

        var result = bestConfigArray is not null
            ? ParseConfigOptionsArray(bestConfigArray, overridesObj, Math.Max(0, bestUpdatedAt))
            : [];

        // Also surface model-scoped options from sessionModelsV1[currentModel].modelOptions if not already advertised top-level.
        var modelsState = ReadNewestModelsState(metaObj);
        if (modelsState is not null)
        {
            var targetModelId = !string.IsNullOrWhiteSpace(currentModelId)
                ? currentModelId
                : modelsState.CurrentModelId;
            var currentModelObj = modelsState.RawAvailableModels
                .OfType<JObject>()
                .FirstOrDefault(m => string.Equals(m["id"]?.Value<string>()?.Trim(), targetModelId, StringComparison.Ordinal));
            if (currentModelObj?["modelOptions"] is JArray modelOptsArr && modelOptsArr.Count > 0)
            {
                var seenIds = new HashSet<string>(result.Select(o => o.Id), StringComparer.Ordinal);
                foreach (var opt in ParseConfigOptionsArray(modelOptsArr, overridesObj, modelsState.UpdatedAt))
                {
                    if (seenIds.Add(opt.Id))
                    {
                        result.Add(opt);
                    }
                }
            }
        }

        return result;
    }

    private static List<HappierConfigOptionDto> ParseConfigOptionsArray(
        JArray rawOptions,
        JObject? overridesObj,
        long stateUpdatedAt)
    {
        var list = new List<HappierConfigOptionDto>(rawOptions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in rawOptions.OfType<JObject>())
        {
            var id = item["id"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(id) ||
                string.Equals(id, "model", StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(id))
            {
                continue;
            }

            var name = item["name"]?.Value<string>()?.Trim();
            var desc = item["description"]?.Value<string>()?.Trim();
            var category = item["category"]?.Value<string>()?.Trim();
            var type = item["type"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(type))
            {
                type = "select";
            }

            var appliedValue = TokenToOptionString(item["currentValue"]);
            var currentValue = appliedValue;
            var pendingSync = false;

            if (overridesObj?[id] is JObject ovEntry)
            {
                var ovTs = HappierValueParsing.ConvertToLong(ovEntry["updatedAt"] is JValue jv ? jv.Value : null);
                var ovValue = TokenToOptionString(ovEntry["value"]);
                if (ovValue is not null && (ovTs >= stateUpdatedAt || appliedValue is null))
                {
                    currentValue = ovValue;
                    pendingSync = appliedValue is not null &&
                                  !string.Equals(ovValue, appliedValue, StringComparison.Ordinal);
                }
            }

            List<HappierConfigOptionChoiceDto>? choices = null;
            if (item["options"] is JArray choicesRaw && choicesRaw.Count > 0)
            {
                choices = [];
                var seenChoices = new HashSet<string>(StringComparer.Ordinal);
                foreach (var choiceObj in choicesRaw.OfType<JObject>())
                {
                    var valStr = TokenToOptionString(choiceObj["value"]);
                    if (valStr is null || !seenChoices.Add(valStr))
                    {
                        continue;
                    }

                    var choiceName = choiceObj["name"]?.Value<string>()?.Trim();
                    var choiceDesc = choiceObj["description"]?.Value<string>()?.Trim();
                    choices.Add(new HappierConfigOptionChoiceDto
                    {
                        Value = valStr,
                        Name = !string.IsNullOrWhiteSpace(choiceName) ? choiceName : valStr,
                        Description = string.IsNullOrWhiteSpace(choiceDesc) ? null : choiceDesc
                    });
                }

                if (choices.Count == 0)
                {
                    choices = null;
                }
            }

            list.Add(new HappierConfigOptionDto
            {
                Id = id,
                Name = !string.IsNullOrWhiteSpace(name) ? name : id,
                Description = string.IsNullOrWhiteSpace(desc) ? null : desc,
                Category = string.IsNullOrWhiteSpace(category) ? null : category,
                Type = type,
                CurrentValue = currentValue,
                AppliedValue = appliedValue,
                PendingSync = pendingSync,
                Options = choices
            });
        }

        return list;
    }

    private static string? TokenToOptionString(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            return null;
        }

        if (token.Type == JTokenType.Boolean)
        {
            return token.Value<bool>() ? "true" : "false";
        }

        var str = token.ToString().Trim();
        return string.IsNullOrWhiteSpace(str) ? null : str;
    }

    private static bool SessionAdvertisesConfigOptionId(JObject metaObj, string targetId)
    {
        foreach (var key in new[] { "sessionConfigOptionsV1", "acpConfigOptionsV1" })
        {
            if (metaObj[key]?["configOptions"] is JArray arr &&
                arr.OfType<JObject>().Any(o => string.Equals(o["id"]?.Value<string>()?.Trim(), targetId, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        var modelsState = ReadNewestModelsState(metaObj);
        if (modelsState is not null)
        {
            foreach (var modelObj in modelsState.RawAvailableModels.OfType<JObject>())
            {
                if (modelObj["modelOptions"] is JArray mOpts &&
                    mOpts.OfType<JObject>().Any(o => string.Equals(o["id"]?.Value<string>()?.Trim(), targetId, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? ResolveEffortConfigOptionId(
        JObject metaObj,
        ParsedModelsState modelsState,
        string familyId)
    {
        var familyObj = modelsState.RawAvailableModels
            .OfType<JObject>()
            .FirstOrDefault(m => string.Equals(m["id"]?.Value<string>()?.Trim(), familyId, StringComparison.Ordinal));
        if (familyObj?["modelOptions"] is JArray familyOpts)
        {
            foreach (var opt in familyOpts.OfType<JObject>())
            {
                var optId = opt["id"]?.Value<string>()?.Trim();
                var optCat = opt["category"]?.Value<string>()?.Trim();
                if (optId is "thought_level" or "reasoning_effort" or "effort" ||
                    string.Equals(optCat, "thought_level", StringComparison.OrdinalIgnoreCase))
                {
                    return optId;
                }
            }
        }

        foreach (var candidate in new[] { "thought_level", "reasoning_effort", "effort" })
        {
            if (SessionAdvertisesConfigOptionId(metaObj, candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static JToken ConvertConfigOverrideValueToken(JObject metaObj, string configId, string rawVal)
    {
        foreach (var key in new[] { "sessionConfigOptionsV1", "acpConfigOptionsV1" })
        {
            if (metaObj[key]?["configOptions"] is not JArray arr)
            {
                continue;
            }

            var matched = arr.OfType<JObject>()
                .FirstOrDefault(o => string.Equals(o["id"]?.Value<string>()?.Trim(), configId, StringComparison.Ordinal));
            var optType = matched?["type"]?.Value<string>()?.Trim();
            if (string.Equals(optType, "boolean", StringComparison.OrdinalIgnoreCase) &&
                bool.TryParse(rawVal, out var boolVal))
            {
                return new JValue(boolVal);
            }
        }

        return new JValue(rawVal);
    }
}
