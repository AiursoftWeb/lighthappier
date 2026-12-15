using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public sealed record HappierSessionListPreferences(
    string OrderingMode,
    string WorkingIndicatorStyle,
    string MessageSendMode = "agent_queue",
    string BusySteerSendPolicy = "steer_immediately",
    string DefaultBusySendBehavior = "add_to_turn",
    string AttachmentUploadLocation = "workspace",
    string AttachmentWorkspaceRelativeDir = ".happier/uploads",
    string AttachmentVcsIgnoreStrategy = "git_info_exclude",
    bool AttachmentVcsIgnoreWritesEnabled = true,
    long AttachmentMaxFileBytes = HappierAttachmentService.DefaultMaxAttachmentSizeBytes)
{
    public static readonly HappierSessionListPreferences Default = new("custom", "spinner");
}

public class HappierPinSettingsService(
    HappierRelayHttpClient relayHttp,
    IMemoryCache memoryCache,
    ILogger<HappierPinSettingsService> logger) : IScopedDependency
{
    private const string PinnedOrderCacheKey = "happier-pinned-order-map";
    private const string LastSessionListPrefsCacheKey = "happier-last-session-list-prefs";

    public static string NormalizeOrderingMode(string? raw) =>
        raw?.Trim() switch
        {
            "updated" => "updated",
            "created" => "created",
            _ => "custom"
        };

    public static string NormalizeWorkingIndicatorStyle(string? raw) =>
        string.Equals(raw?.Trim(), "pulse", StringComparison.Ordinal)
            ? "pulse"
            : "spinner";

    public static string NormalizeMessageSendMode(string? raw) =>
        raw?.Trim() switch
        {
            "interrupt" => "interrupt",
            "server_pending" => "server_pending",
            _ => "agent_queue"
        };

    public static string NormalizeBusySteerSendPolicy(string? raw) =>
        raw?.Trim() switch
        {
            "server_pending" => "server_pending",
            "queue_for_review" => "server_pending",
            _ => "steer_immediately"
        };

    public static string ResolveDefaultBusySendBehavior(string messageSendMode, string busySteerSendPolicy)
    {
        if (string.Equals(messageSendMode, "interrupt", StringComparison.Ordinal))
        {
            return "interrupt";
        }

        if (string.Equals(busySteerSendPolicy, "server_pending", StringComparison.Ordinal))
        {
            return "wait_for_turn";
        }

        return "add_to_turn";
    }

    public static string NormalizeAttachmentUploadLocation(string? raw) =>
        string.Equals(raw?.Trim(), "os_temp", StringComparison.Ordinal)
            ? "os_temp"
            : "workspace";

    public static string NormalizeAttachmentWorkspaceRelativeDir(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ".happier/uploads";
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > 128 || trimmed.Contains('\0') || trimmed.Contains(':'))
        {
            return ".happier/uploads";
        }

        var normalized = trimmed.Replace('\\', '/').TrimEnd('/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith('/'))
        {
            return ".happier/uploads";
        }

        var segments = normalized.Split('/');
        if (segments.Length == 0 || segments.Any(s => string.IsNullOrWhiteSpace(s) || s is "." or ".."))
        {
            return ".happier/uploads";
        }

        return string.Join('/', segments);
    }

    public static string NormalizeAttachmentVcsIgnoreStrategy(string? raw) =>
        raw?.Trim() switch
        {
            "gitignore" => "gitignore",
            "none" => "none",
            _ => "git_info_exclude"
        };

    public static long NormalizeAttachmentMaxFileBytes(long? raw)
    {
        if (raw is null or <= 0)
        {
            return HappierAttachmentService.DefaultMaxAttachmentSizeBytes;
        }

        return Math.Clamp(raw.Value, 1024L, HappierAttachmentService.MaxAllowedAttachmentSizeBytes);
    }

    internal async Task<HappierSetPinResponse> SetSessionPinAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        bool pinned,
        CancellationToken ct)
    {
        await relayHttp.PutSessionPinAsync(cfg, cleanSessionId, pinned, ct);
        UpdateCachedPinnedOrderMap(cleanSessionId, pinned);

        return new HappierSetPinResponse
        {
            Ok = true,
            Pinned = pinned
        };
    }

    internal async Task<HappierSessionListPreferences> FetchSessionListPreferencesAsync(
        ResolvedHappierConfig cfg,
        CancellationToken ct)
    {
        try
        {
            var (statusCode, content, version) = await relayHttp.FetchAccountSettingsEnvelopeAsync(cfg, ct);
            if (statusCode == HttpStatusCode.NotFound)
            {
                memoryCache.Set(LastSessionListPrefsCacheKey, HappierSessionListPreferences.Default, TimeSpan.FromMinutes(15));
                return HappierSessionListPreferences.Default;
            }

            if ((int)statusCode < 200 || (int)statusCode >= 300)
            {
                return GetCachedSessionListPreferences();
            }

            if (content is null)
            {
                memoryCache.Set(LastSessionListPrefsCacheKey, HappierSessionListPreferences.Default, TimeSpan.FromMinutes(15));
                return HappierSessionListPreferences.Default;
            }

            var contentType = content["t"]?.Value<string>()?.Trim() ?? string.Empty;
            var rawCipher = content["c"]?.Value<string>() ?? string.Empty;
            var cipherFingerprint = !string.IsNullOrEmpty(rawCipher)
                ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawCipher)))[..16]
                : "plain";
            var versionCacheKey = $"happier-account-list-prefs:{cfg.ServerUrl}:{version}:{contentType}:{cipherFingerprint}";

            if (contentType != "plain" &&
                memoryCache.TryGetValue(versionCacheKey, out HappierSessionListPreferences? versionCached) &&
                versionCached is not null)
            {
                return versionCached;
            }

            JObject? settingsObj = null;
            if (string.Equals(contentType, "plain", StringComparison.OrdinalIgnoreCase))
            {
                settingsObj = content["v"] as JObject;
            }
            else if (cfg.Credentials is not null && !string.IsNullOrWhiteSpace(rawCipher))
            {
                settingsObj = HappierCrypto.OpenAccountScopedBlob(
                    cfg.Credentials,
                    HappierCrypto.AccountScopedKindAccountSettingsName,
                    HappierCrypto.AccountScopedKindAccountSettings,
                    rawCipher) as JObject;
            }

            HappierSessionListPreferences prefs;
            if (settingsObj is null)
            {
                prefs = HappierSessionListPreferences.Default;
            }
            else
            {
                var sendMode = NormalizeMessageSendMode(
                    settingsObj["sessionMessageSendMode"]?.Value<string>()
                    ?? settingsObj["messageSendMode"]?.Value<string>());
                var steerPolicy = NormalizeBusySteerSendPolicy(
                    settingsObj["sessionBusySteerSendPolicy"]?.Value<string>());
                var uploadLocation = NormalizeAttachmentUploadLocation(
                    settingsObj["attachmentsUploadsUploadLocation"]?.Value<string>());
                var workspaceRelativeDir = NormalizeAttachmentWorkspaceRelativeDir(
                    settingsObj["attachmentsUploadsWorkspaceRelativeDir"]?.Value<string>());
                var vcsIgnoreStrategy = NormalizeAttachmentVcsIgnoreStrategy(
                    settingsObj["attachmentsUploadsVcsIgnoreStrategy"]?.Value<string>());
                var vcsIgnoreWritesEnabled = settingsObj["attachmentsUploadsVcsIgnoreWritesEnabled"]?.Value<bool?>() ?? true;
                var maxFileBytes = NormalizeAttachmentMaxFileBytes(
                    settingsObj["attachmentsUploadsMaxFileBytes"]?.Value<long?>());
                prefs = new HappierSessionListPreferences(
                    OrderingMode: NormalizeOrderingMode(settingsObj["sessionListOrderingModeV1"]?.Value<string>()),
                    WorkingIndicatorStyle: NormalizeWorkingIndicatorStyle(settingsObj["sessionListNarrowWorkingIndicatorStyle"]?.Value<string>()),
                    MessageSendMode: sendMode,
                    BusySteerSendPolicy: steerPolicy,
                    DefaultBusySendBehavior: ResolveDefaultBusySendBehavior(sendMode, steerPolicy),
                    AttachmentUploadLocation: uploadLocation,
                    AttachmentWorkspaceRelativeDir: workspaceRelativeDir,
                    AttachmentVcsIgnoreStrategy: vcsIgnoreStrategy,
                    AttachmentVcsIgnoreWritesEnabled: vcsIgnoreWritesEnabled,
                    AttachmentMaxFileBytes: maxFileBytes);
            }

            if (contentType != "plain")
            {
                memoryCache.Set(versionCacheKey, prefs, TimeSpan.FromMinutes(15));
            }

            memoryCache.Set(LastSessionListPrefsCacheKey, prefs, TimeSpan.FromMinutes(15));
            return prefs;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Skipping optional account settings preferences due to upstream error.");
            return GetCachedSessionListPreferences();
        }
    }

    internal HappierSessionListPreferences GetCachedSessionListPreferences()
    {
        if (memoryCache.TryGetValue(LastSessionListPrefsCacheKey, out HappierSessionListPreferences? cached) && cached is not null)
        {
            return cached;
        }

        return HappierSessionListPreferences.Default;
    }

    internal async Task<IReadOnlyDictionary<string, int>> FetchPinnedSessionOrderAsync(
        ResolvedHappierConfig cfg,
        CancellationToken ct)
    {
        try
        {
            var (statusCode, snapshot) = await relayHttp.FetchSessionOrganizationSnapshotAsync(cfg, ct);
            if (statusCode == HttpStatusCode.NotFound)
            {
                var empty = new Dictionary<string, int>(StringComparer.Ordinal);
                memoryCache.Set(PinnedOrderCacheKey, empty, TimeSpan.FromMinutes(15));
                return empty;
            }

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
                .Select(e => new
                {
                    ItemKey = NormalizePinnedSessionItemKey(e["itemKey"]?.Value<string>()),
                    SortKey = e["sortKey"]?.Type == JTokenType.String ? e["sortKey"]!.Value<string>() : null,
                    Position = e["position"]?.Type == JTokenType.Integer ? e["position"]!.Value<int>() : int.MaxValue
                })
                .Where(x => !string.IsNullOrWhiteSpace(x.ItemKey))
                .OrderBy(x => string.IsNullOrEmpty(x.SortKey) ? 1 : 0)
                .ThenBy(x => x.SortKey, StringComparer.Ordinal)
                .ThenBy(x => x.Position)
                .ThenBy(x => x.ItemKey, StringComparer.Ordinal)
                .Select(x => x.ItemKey!)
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

    internal IReadOnlyDictionary<string, int> GetCachedPinnedOrderMap()
    {
        if (memoryCache.TryGetValue(PinnedOrderCacheKey, out Dictionary<string, int>? cached) && cached is not null)
        {
            return cached;
        }

        return new Dictionary<string, int>(StringComparer.Ordinal);
    }

    private static string? NormalizePinnedSessionItemKey(string? rawItemKey)
    {
        var trimmed = rawItemKey?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        return trimmed.StartsWith("session:", StringComparison.Ordinal)
            ? trimmed["session:".Length..].Trim()
            : trimmed;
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
}
