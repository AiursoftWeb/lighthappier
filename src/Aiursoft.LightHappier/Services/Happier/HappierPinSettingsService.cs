using System.Net;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierPinSettingsService(
    HappierRelayHttpClient relayHttp,
    IMemoryCache memoryCache,
    ILogger<HappierPinSettingsService> logger) : IScopedDependency
{
    private const string PinnedOrderCacheKey = "happier-pinned-order-map";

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

    internal IReadOnlyDictionary<string, int> GetCachedPinnedOrderMap()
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
}
