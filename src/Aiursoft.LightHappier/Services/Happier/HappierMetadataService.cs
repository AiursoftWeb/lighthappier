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

    public static void ApplyModelOverrideToMetadata(JObject metaObj, string? desiredModelId, long desiredUpdatedAt)
    {
        var cleanModel = desiredModelId?.Trim() ?? string.Empty;
        if (string.Equals(cleanModel, "default", StringComparison.OrdinalIgnoreCase))
        {
            cleanModel = string.Empty;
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
        var vendorResumeId = ExtractVendorResumeId(metaObj, backend);
        var runtimeDescriptor = metaObj?["agentRuntimeDescriptorV1"] is JObject descObj
            ? (JObject)descObj.DeepClone()
            : null;
        var permissionModeUpdatedAt = HappierValueParsing.ConvertToLong(
            metaObj?["permissionModeUpdatedAt"] is JValue pmJv ? pmJv.Value : null);
        var (agentModeId, agentModeUpdatedAt) = ExtractAgentModeState(metaObj);
        var rawTranscriptStorage = metaObj?["transcriptStorage"]?.Value<string>()?.Trim();
        var transcriptStorage = rawTranscriptStorage is "direct" or "persisted" ? rawTranscriptStorage : null;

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
            AvailableModels: availableModels,
            VendorResumeId: vendorResumeId,
            AgentRuntimeDescriptorV1: runtimeDescriptor,
            PermissionModeUpdatedAt: permissionModeUpdatedAt,
            AgentModeId: agentModeId,
            AgentModeUpdatedAt: agentModeUpdatedAt,
            TranscriptStorage: transcriptStorage);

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

    private static (string? AgentModeId, long AgentModeUpdatedAt) ExtractAgentModeState(JObject? metaObj)
    {
        if (metaObj is null)
        {
            return (null, 0);
        }

        string? bestModeId = null;
        long bestUpdatedAt = -1;

        foreach (var key in new[] { "sessionModeOverrideV1", "acpSessionModeOverrideV1" })
        {
            if (metaObj[key] is not JObject ovObj || ovObj["v"]?.Value<int>() != 1)
            {
                continue;
            }

            var ts = HappierValueParsing.ConvertToLong(ovObj["updatedAt"] is JValue jv ? jv.Value : null);
            var modeId = ovObj["modeId"]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(modeId) &&
                !string.Equals(modeId, "default", StringComparison.OrdinalIgnoreCase) &&
                ts > bestUpdatedAt)
            {
                bestModeId = modeId;
                bestUpdatedAt = ts;
            }
        }

        if (!string.IsNullOrWhiteSpace(bestModeId))
        {
            return (bestModeId, Math.Max(0, bestUpdatedAt));
        }

        foreach (var key in new[] { "sessionModesV1", "acpSessionModesV1" })
        {
            if (metaObj[key] is not JObject modesObj || modesObj["v"]?.Value<int>() != 1)
            {
                continue;
            }

            var ts = HappierValueParsing.ConvertToLong(modesObj["updatedAt"] is JValue jv ? jv.Value : null);
            var currentModeId = modesObj["currentModeId"]?.Value<string>()?.Trim();
            if (!string.IsNullOrWhiteSpace(currentModeId) &&
                !string.Equals(currentModeId, "default", StringComparison.OrdinalIgnoreCase) &&
                ts > bestUpdatedAt)
            {
                bestModeId = currentModeId;
                bestUpdatedAt = ts;
            }
        }

        return (bestModeId, Math.Max(0, bestUpdatedAt));
    }
}
