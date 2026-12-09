using System.Net;
using System.Net.WebSockets;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public partial class HappierService
{
    public async Task<HappierAbortSessionResponse> AbortSessionAsync(
        string sessionId,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);

        var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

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
            var statusCode = IsMethodUnavailable(ack) ? 409 : 502;
            throw new HappierApiException(
                ack.Error ?? "Session runner could not abort the active turn (runner may already be idle or offline).",
                ack.ErrorCode ?? "abort_rpc_failed",
                statusCode);
        }

        RawSessionRow latestRow;
        try
        {
            latestRow = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Refreshing session {SessionId} after abort failed; returning optimistic idle summary.", cleanSessionId);
            latestRow = rawSession with
            {
                Thinking = false
            };
        }

        var (updatedSummary, _) = BuildSessionSummary(
            cfg,
            latestRow,
            GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return new HappierAbortSessionResponse
        {
            Ok = true,
            Session = updatedSummary
        };
    }

    public async Task<HappierSetArchiveResponse> SetSessionArchiveAsync(
        string sessionId,
        HappierSetArchiveRequest input,
        CancellationToken ct = default)
    {
        var cfg = await RequireConfiguredAsync();
        var cleanSessionId = RequireSessionId(sessionId);
        var targetArchived = input.Archived
                             ?? throw new HappierApiException("Archived flag is required.", "invalid_request", 400);

        var actionSegment = targetArchived ? "archive" : "unarchive";
        var endpointLabel = targetArchived ? "/v2/sessions/:id/archive" : "/v2/sessions/:id/unarchive";
        var url = $"{cfg.ServerUrl}/v2/sessions/{Uri.EscapeDataString(cleanSessionId)}/{actionSegment}";
        var client = httpClientFactory.CreateClient("Happier");

        var attemptResult = await TryPostArchiveMutationAsync(
            client,
            url,
            cfg.Credentials!.Token,
            expectConflictOnActive: targetArchived,
            endpointLabel,
            ct);

        var stoppedActiveRunner = false;
        if (targetArchived && attemptResult.Conflict)
        {
            var rawSession = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
            var meta = GetOrDecryptSessionMetadata(cfg, rawSession);
            var encCtx = GetOrResolveSessionEncryptionContext(cfg.Credentials, rawSession);

            await RequestActiveSessionStopAsync(cfg, cleanSessionId, meta, encCtx, ct);
            stoppedActiveRunner = true;

            var archivedAfterStop = false;
            for (var retry = 0; retry < 16; retry++)
            {
                if (retry > 0)
                {
                    await Task.Delay(250, ct);
                }

                attemptResult = await TryPostArchiveMutationAsync(
                    client,
                    url,
                    cfg.Credentials.Token,
                    expectConflictOnActive: true,
                    endpointLabel,
                    ct);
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

        var latestRow = await FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        if (targetArchived && latestRow.ArchivedAt is null or <= 0)
        {
            latestRow = latestRow with { ArchivedAt = fallbackArchivedAt };
        }
        else if (!targetArchived && latestRow.ArchivedAt is > 0)
        {
            latestRow = latestRow with { ArchivedAt = null };
        }

        var (updatedSummary, _) = BuildSessionSummary(
            cfg,
            latestRow,
            GetCachedPinnedOrderMap(),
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

    private async Task<List<RawSessionRow>> FetchRawArchivedSessionsListAsync(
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

    private static async Task<(bool Conflict, long? ArchivedAt)> TryPostArchiveMutationAsync(
        HttpClient client,
        string url,
        string token,
        bool expectConflictOnActive,
        string endpointLabel,
        CancellationToken ct)
    {
        using var req = CreateAuthorizedRequest(HttpMethod.Post, url, token, new JObject());
        using var resp = await client.SendAsync(req, ct);
        if (expectConflictOnActive && resp.StatusCode == HttpStatusCode.Conflict)
        {
            return (true, null);
        }

        await EnsureSuccessAsync(resp, endpointLabel, ct);

        var rawBody = await resp.Content.ReadAsStringAsync(ct);
        var parsed = ParseLooseJson(rawBody) as JObject;
        var archivedAtToken = parsed?["archivedAt"];
        long? archivedAt = archivedAtToken?.Type is JTokenType.Integer
            ? archivedAtToken.Value<long>()
            : null;
        return (false, archivedAt);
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
                var machines = await FetchRawMachinesAsync(cfg, ct);
                var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, meta.MachineId, StringComparison.Ordinal));
                var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, targetMachine?.DataEncryptionKey);

                var stopPayload = new JObject
                {
                    ["sessionId"] = cleanSessionId
                };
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
                        ? ParseLooseJson(stopAck.Result)
                        : HappierCrypto.DecryptFromBase64(machineEnc, stopAck.Result) ?? ParseLooseJson(stopAck.Result);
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
