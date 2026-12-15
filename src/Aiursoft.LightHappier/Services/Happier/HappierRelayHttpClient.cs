using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierRelayHttpClient(IHttpClientFactory httpClientFactory) : IScopedDependency
{
    internal async Task<List<RawSessionRow>> FetchRawSessionsListAsync(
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

    internal async Task<List<RawSessionRow>> FetchRawArchivedSessionsListAsync(
        ResolvedHappierConfig cfg,
        int upstreamLimit,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/archived?limit={upstreamLimit}";
        using var request = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        await EnsureSuccessAsync(response, "/v2/sessions/archived", ct);

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await ReadSessionRowsStreamingAsync(stream, ct);
    }

    internal async Task<RawSessionRow> FetchSingleSessionAsync(
        ResolvedHappierConfig cfg,
        string sessionId,
        CancellationToken ct,
        bool includeAgentState = false)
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
                    found = await ReadSingleSessionObjectStreamingAsync(reader, ct, includeAgentState);
                }

                break;
            }
        }

        return found ?? throw new HappierApiException(
            "Session payload missing from upstream response.",
            "invalid_upstream_response",
            502);
    }

    internal async Task<(List<RawTranscriptRow> Rows, bool HasMore, int? NextAfterSeq)> FetchMessagesPageAsync(
        string url,
        string token,
        CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("Happier");
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, token);
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v1/sessions/:id/messages", ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        var page = HappierValueParsing.ParseLooseJson(body) as JObject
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

    internal async Task<List<RawMachineRow>> FetchRawMachinesAsync(ResolvedHappierConfig cfg, CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v1/machines";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v1/machines", ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        var token = HappierValueParsing.ParseLooseJson(body);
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

    internal async Task<(string AppliedState, int? LastViewedSessionSeq)> PostReadStateAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string rawState,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/read-state";
        var body = new JObject { ["state"] = rawState };

        using var req = CreateAuthorizedRequest(HttpMethod.Post, url, cfg.Credentials!.Token, body);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v2/sessions/:id/read-state", ct);

        var respBody = await resp.Content.ReadAsStringAsync(ct);
        var parsed = HappierValueParsing.ParseLooseJson(respBody) as JObject;
        var appliedState = parsed?["state"]?.Value<string>() ?? rawState;
        var lastViewedSeq = parsed?["lastViewedSessionSeq"]?.Type is JTokenType.Integer
            ? parsed["lastViewedSessionSeq"]!.Value<int>()
            : (int?)null;

        return (appliedState, lastViewedSeq);
    }

    internal async Task PutSessionPinAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        bool pinned,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/session-organization/pins/{Uri.EscapeDataString(cleanSessionId)}";
        var body = new JObject { ["pinned"] = pinned };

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
    }

    internal async Task<(HttpStatusCode StatusCode, JObject? Snapshot)> FetchSessionOrganizationSnapshotAsync(
        ResolvedHappierConfig cfg,
        CancellationToken ct)
    {
        const string orgQuery =
            "includeFolders=false&includeTags=false&includeLabels=false&includeAllFolderAssignments=false&includeAllTagAssignments=false&includeAttentionStandings=false&includeSessionAppearances=false";
        var url = $"{cfg.ServerUrl}/v2/session-organization?{orgQuery}";

        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (resp.StatusCode, null);
        }

        var rawBody = await resp.Content.ReadAsStringAsync(ct);
        var root = HappierValueParsing.ParseLooseJson(rawBody) as JObject;
        return (resp.StatusCode, root?["snapshot"] as JObject);
    }

    internal async Task<(HttpStatusCode StatusCode, JObject? Content, int Version)> FetchAccountSettingsEnvelopeAsync(
        ResolvedHappierConfig cfg,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/account/settings";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            return (resp.StatusCode, null, 0);
        }

        var rawBody = await resp.Content.ReadAsStringAsync(ct);
        var root = HappierValueParsing.ParseLooseJson(rawBody) as JObject;
        var content = root?["content"] as JObject;
        var version = root?["version"]?.Type == JTokenType.Integer ? root["version"]!.Value<int>() : 0;
        return (resp.StatusCode, content, version);
    }

    internal async Task<JObject?> PatchSessionMetadataOnceAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string wirePayload,
        int expectedVersion,
        CancellationToken ct)
    {
        var patchUrl = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}";
        var patchBody = new JObject
        {
            ["metadata"] = new JObject
            {
                ["ciphertext"] = wirePayload,
                ["expectedVersion"] = expectedVersion
            }
        };

        using var patchReq = CreateAuthorizedRequest(HttpMethod.Patch, patchUrl, cfg.Credentials!.Token, patchBody);
        var client = httpClientFactory.CreateClient("Happier");
        using var patchResp = await client.SendAsync(patchReq, ct);
        await EnsureSuccessAsync(patchResp, "/v2/sessions/:id", ct);

        var respRaw = await patchResp.Content.ReadAsStringAsync(ct);
        return HappierValueParsing.ParseLooseJson(respRaw) as JObject;
    }

    internal async Task<List<RawPendingMessageRow>> FetchPendingMessagesAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        await EnsureSuccessAsync(resp, "/v2/sessions/:id/pending", ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        var root = HappierValueParsing.ParseLooseJson(body) as JObject;
        var arr = root?["pending"] as JArray ?? [];
        var rows = new List<RawPendingMessageRow>(arr.Count);
        foreach (var item in arr.OfType<JObject>())
        {
            var localId = item["localId"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(localId))
            {
                continue;
            }

            rows.Add(new RawPendingMessageRow(
                LocalId: localId,
                MessageRole: item["messageRole"]?.Value<string>()?.Trim(),
                Content: item["content"] as JObject,
                RequestedActionKind: item["requestedAction"]?["kind"]?.Value<string>()?.Trim(),
                Status: item["status"]?.Value<string>()?.Trim() ?? "queued",
                DeliveryState: item["deliveryState"]?.Value<string>()?.Trim(),
                DeliveryBlockedReason: item["deliveryBlockedReason"]?.Value<string>()?.Trim(),
                DeliveryStatus: item["deliveryStatus"]?.Value<string>()?.Trim(),
                Position: item["position"]?.Value<int>() ?? 0,
                CreatedAt: item["createdAt"]?.Value<long>() ?? 0,
                UpdatedAt: item["updatedAt"]?.Value<long>() ?? 0));
        }

        return rows;
    }

    internal async Task<int?> PostPendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        JObject pendingBody,
        CancellationToken ct)
    {
        var pendingUrl = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending";
        using var httpReq = CreateAuthorizedRequest(HttpMethod.Post, pendingUrl, cfg.Credentials!.Token, pendingBody);
        var client = httpClientFactory.CreateClient("Happier");
        using var httpResp = await client.SendAsync(httpReq, ct);
        if (httpResp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "Pending message action conflicted with existing queue state.",
                "requested_action_conflict",
                409);
        }

        await EnsureSuccessAsync(httpResp, "/v2/sessions/:id/pending", ct);

        var respBody = await httpResp.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(respBody))
        {
            return null;
        }

        var parsed = HappierValueParsing.ParseLooseJson(respBody) as JObject;
        return parsed?["pendingCount"]?.Value<int?>();
    }

    internal async Task<(int? PendingCount, int? PendingBlockedCount)> PatchPendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string localId,
        JObject body,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending/{Uri.EscapeDataString(localId)}";
        using var req = CreateAuthorizedRequest(HttpMethod.Patch, url, cfg.Credentials!.Token, body);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "This queued message is already being delivered and cannot be edited.",
                "delivery_conflict",
                409);
        }

        await EnsureSuccessAsync(resp, "/v2/sessions/:id/pending/:localId", ct);

        var parsed = HappierValueParsing.ParseLooseJson(await resp.Content.ReadAsStringAsync(ct)) as JObject;
        return (parsed?["pendingCount"]?.Value<int?>(), parsed?["pendingBlockedCount"]?.Value<int?>());
    }

    internal async Task<(int? PendingCount, int? PendingBlockedCount)> PatchPendingRequestedActionAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string localId,
        string requestedActionKind,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending/{Uri.EscapeDataString(localId)}/action";
        var body = new JObject
        {
            ["requestedAction"] = new JObject
            {
                ["v"] = 1,
                ["kind"] = requestedActionKind
            }
        };
        using var req = CreateAuthorizedRequest(HttpMethod.Patch, url, cfg.Credentials!.Token, body);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "Pending message action cannot be updated right now.",
                "action_conflict",
                409);
        }

        await EnsureSuccessAsync(resp, "/v2/sessions/:id/pending/:localId/action", ct);

        var parsed = HappierValueParsing.ParseLooseJson(await resp.Content.ReadAsStringAsync(ct)) as JObject;
        return (parsed?["pendingCount"]?.Value<int?>(), parsed?["pendingBlockedCount"]?.Value<int?>());
    }

    internal async Task<(int? PendingCount, int? PendingBlockedCount)> DeletePendingMessageAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string localId,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending/{Uri.EscapeDataString(localId)}";
        using var req = CreateAuthorizedRequest(HttpMethod.Delete, url, cfg.Credentials!.Token);
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "This queued message is already being delivered and cannot be cancelled.",
                "delivery_conflict",
                409);
        }

        await EnsureSuccessAsync(resp, "/v2/sessions/:id/pending/:localId", ct);

        var parsed = HappierValueParsing.ParseLooseJson(await resp.Content.ReadAsStringAsync(ct)) as JObject;
        return (parsed?["pendingCount"]?.Value<int?>(), parsed?["pendingBlockedCount"]?.Value<int?>());
    }

    internal async Task<(int? PendingCount, int? PendingBlockedCount)> PostPendingDeliveryRecoveryAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string localId,
        string recoverySegment,
        CancellationToken ct)
    {
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/pending/{Uri.EscapeDataString(localId)}/delivery/{recoverySegment}";
        using var req = CreateAuthorizedRequest(HttpMethod.Post, url, cfg.Credentials!.Token, new JObject());
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.Conflict)
        {
            throw new HappierApiException(
                "Blocked pending message delivery state has already changed.",
                "delivery_conflict",
                409);
        }

        await EnsureSuccessAsync(resp, $"/v2/sessions/:id/pending/:localId/delivery/{recoverySegment}", ct);

        var parsed = HappierValueParsing.ParseLooseJson(await resp.Content.ReadAsStringAsync(ct)) as JObject;
        return (parsed?["pendingCount"]?.Value<int?>(), parsed?["pendingBlockedCount"]?.Value<int?>());
    }

    internal async Task<(bool Conflict, long? ArchivedAt)> TryPostArchiveMutationAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        bool targetArchived,
        CancellationToken ct)
    {
        var actionSegment = targetArchived ? "archive" : "unarchive";
        var endpointLabel = targetArchived ? "/v2/sessions/:id/archive" : "/v2/sessions/:id/unarchive";
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/{actionSegment}";

        using var req = CreateAuthorizedRequest(HttpMethod.Post, url, cfg.Credentials!.Token, new JObject());
        var client = httpClientFactory.CreateClient("Happier");
        using var resp = await client.SendAsync(req, ct);
        if (targetArchived && resp.StatusCode == HttpStatusCode.Conflict)
        {
            return (true, null);
        }

        await EnsureSuccessAsync(resp, endpointLabel, ct);

        var rawBody = await resp.Content.ReadAsStringAsync(ct);
        var parsed = HappierValueParsing.ParseLooseJson(rawBody) as JObject;
        var archivedAtToken = parsed?["archivedAt"];
        long? archivedAt = archivedAtToken?.Type is JTokenType.Integer
            ? archivedAtToken.Value<long>()
            : null;
        return (false, archivedAt);
    }

    internal static HttpRequestMessage CreateAuthorizedRequest(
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

    internal static async Task EnsureSuccessAsync(HttpResponseMessage response, string endpointName, CancellationToken ct)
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
                        var row = await ReadSingleSessionObjectStreamingAsync(reader, ct, includeAgentState: false);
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

    private static async Task<RawSessionRow> ReadSingleSessionObjectStreamingAsync(
        JsonTextReader reader,
        CancellationToken ct,
        bool includeAgentState = false)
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
        var hasProjectedPendingCounts = false;
        string? encryptionMode = null;
        string? dataEncryptionKey = null;
        var metadataVersion = 0;
        string? metadata = null;
        var agentStateVersion = 0;
        string? agentState = null;

        while (await reader.ReadAsync(ct) && reader.TokenType != JsonToken.EndObject)
        {
            if (reader.TokenType != JsonToken.PropertyName)
            {
                continue;
            }

            var prop = (string?)reader.Value;
            // CRITICAL: Skip multi-megabyte agentState blobs directly in the stream on list scans without allocating strings!
            if (string.Equals(prop, "agentState", StringComparison.Ordinal))
            {
                await reader.ReadAsync(ct);
                if (!includeAgentState)
                {
                    if (reader.TokenType is JsonToken.StartObject or JsonToken.StartArray)
                    {
                        await reader.SkipAsync(ct);
                    }

                    continue;
                }

                if (reader.TokenType == JsonToken.String)
                {
                    agentState = reader.Value?.ToString();
                }
                else if (reader.TokenType == JsonToken.StartObject)
                {
                    var stateObj = await JObject.LoadAsync(reader, ct);
                    agentState = stateObj.ToString(Formatting.None);
                }
                else if (reader.TokenType == JsonToken.StartArray)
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
                    seq = HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "createdAt":
                    createdAt = HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "updatedAt":
                    updatedAt = HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "meaningfulActivityAt":
                    meaningfulActivityAt = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "active":
                    active = reader.Value is true || string.Equals(reader.Value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "activeAt":
                    activeAt = HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "archivedAt":
                    archivedAt = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "thinking":
                    thinking = reader.Value is true || string.Equals(reader.Value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "lastViewedSessionSeq":
                    lastViewedSessionSeq = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "unreadSince":
                    unreadSince = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "latestTurnStatus":
                    latestTurnStatus = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "latestTurnStatusObservedAt":
                    latestTurnStatusObservedAt = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToLong(reader.Value);
                    break;
                case "latestReadyEventSeq":
                    latestReadyEventSeq = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToInt(reader.Value);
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
                    runtimeActivityActiveCount = reader.TokenType == JsonToken.Null ? null : HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "pendingCount":
                    pendingCount = HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "pendingBlockedCount":
                    pendingBlockedCount = HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "pendingPermissionRequestCount":
                    hasProjectedPendingCounts = reader.TokenType != JsonToken.Null;
                    pendingPermCount = HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "pendingUserActionRequestCount":
                    hasProjectedPendingCounts = reader.TokenType != JsonToken.Null;
                    pendingActionCount = HappierValueParsing.ConvertToInt(reader.Value);
                    break;
                case "encryptionMode":
                    encryptionMode = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "dataEncryptionKey":
                    dataEncryptionKey = reader.TokenType == JsonToken.Null ? null : reader.Value?.ToString();
                    break;
                case "metadataVersion":
                    metadataVersion = HappierValueParsing.ConvertToInt(reader.Value);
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
                case "agentStateVersion":
                    agentStateVersion = HappierValueParsing.ConvertToInt(reader.Value);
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
            Metadata: metadata,
            HasProjectedPendingCounts: hasProjectedPendingCounts,
            AgentStateVersion: agentStateVersion,
            AgentState: agentState);
    }
}
