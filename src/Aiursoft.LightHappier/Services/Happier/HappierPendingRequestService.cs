using System.Net.WebSockets;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierPendingRequestService(
    HappierRelayHttpClient relayHttp,
    HappierSocketRpcClient socketRpcClient,
    HappierMetadataService metadataService,
    HappierPinSettingsService pinSettingsService,
    HappierSessionProjector sessionProjector,
    IMemoryCache memoryCache,
    ILogger<HappierPendingRequestService> logger) : IScopedDependency
{
    private const string LegacyPermissionRpcMethod = "permission";
    private const string OccurrencePermissionRpcMethod = "session.permission.respondToOccurrence.v1";
    private const string StructuredQuestionRpcMethod = "session.structuredQuestion.respond.v1";

    private static readonly CachedPendingRequestsSnapshot EmptySnapshot = new([], false);

    internal CachedPendingRequestsSnapshot GetPendingRequestsSnapshot(
        RawSessionRow rawSession,
        HappierEncryptionContext encCtx,
        bool forceDecrypt = false)
    {
        if (!rawSession.Active ||
            rawSession.ArchivedAt is > 0 ||
            string.IsNullOrWhiteSpace(rawSession.AgentState))
        {
            return EmptySnapshot;
        }

        var generation = memoryCache.Get<int>(BuildGenerationKey(rawSession.Id));
        var cacheKey = $"lh:pending-reqs:{rawSession.Id}:g{generation}:v{rawSession.AgentStateVersion}";
        if (!forceDecrypt && memoryCache.TryGetValue<CachedPendingRequestsSnapshot>(cacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var parsed = ParseAgentStateSnapshot(rawSession.AgentState, encCtx);
        memoryCache.Set(cacheKey, parsed, TimeSpan.FromMinutes(15));
        return parsed;
    }

    internal static RawSessionRow ReconcileRowWithPendingRequests(
        RawSessionRow rawSession,
        IReadOnlyList<HappierPendingRequestDto> requests,
        bool inspectedAgentState)
    {
        if (!inspectedAgentState)
        {
            return rawSession;
        }

        var permCount = 0;
        var actionCount = 0;
        foreach (var req in requests)
        {
            if (string.Equals(req.Kind, "user_action", StringComparison.Ordinal))
            {
                actionCount++;
            }
            else
            {
                permCount++;
            }
        }

        return rawSession with
        {
            PendingPermissionRequestCount = permCount,
            PendingUserActionRequestCount = actionCount
        };
    }

    internal void InvalidateSessionPendingRequests(string sessionId)
    {
        var genKey = BuildGenerationKey(sessionId);
        var nextGen = memoryCache.Get<int>(genKey) + 1;
        memoryCache.Set(genKey, nextGen, TimeSpan.FromHours(1));
    }

    internal async Task<HappierRespondRequestResponse> RespondToRequestAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string cleanRequestId,
        HappierRespondRequestInput input,
        CancellationToken ct)
    {
        var normalizedDecision = input.Decision.Trim().ToLowerInvariant();
        if (normalizedDecision is not ("allow" or "allow_session" or "deny" or "answer"))
        {
            throw new HappierApiException(
                "Decision must be 'allow', 'allow_session', 'deny', or 'answer'.",
                "invalid_decision",
                400);
        }

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct, includeAgentState: true);
        if (rawSession.ArchivedAt is > 0)
        {
            throw new HappierApiException("Cannot respond to a request on an archived session.", "session_archived", 409);
        }

        if (!rawSession.Active)
        {
            throw new HappierApiException("Session runner is offline; pending request is no longer live.", "session_inactive", 409);
        }

        var encCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);
        var snapshot = GetPendingRequestsSnapshot(rawSession, encCtx, forceDecrypt: true);
        var matchedRequest = snapshot.Requests.FirstOrDefault(r => string.Equals(r.Id, cleanRequestId, StringComparison.Ordinal));
        var occurrenceId = HappierValueParsing.FirstNonBlank(input.OccurrenceId, matchedRequest?.OccurrenceId);
        var cleanReason = string.IsNullOrWhiteSpace(input.Reason) ? null : input.Reason.Trim();

        if (string.Equals(normalizedDecision, "answer", StringComparison.Ordinal))
        {
            var normalizedAnswers = NormalizeStructuredAnswers(input.Answers);
            await DispatchStructuredQuestionAnswerAsync(
                cfg,
                cleanSessionId,
                cleanRequestId,
                occurrenceId,
                normalizedAnswers,
                snapshot.SupportsStructuredAnswersV1,
                encCtx,
                ct);
        }
        else
        {
            var approved = !string.Equals(normalizedDecision, "deny", StringComparison.Ordinal);
            var wireDecision = normalizedDecision switch
            {
                "allow_session" => "approved_for_session",
                "allow" => "approved",
                _ => "denied"
            };

            await DispatchPermissionDecisionAsync(
                cfg,
                cleanSessionId,
                cleanRequestId,
                occurrenceId,
                approved,
                wireDecision,
                cleanReason,
                encCtx,
                ct);
        }

        InvalidateSessionPendingRequests(cleanSessionId);

        var latestRow = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct, includeAgentState: true);
        var latestEncCtx = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, latestRow);
        var latestSnapshot = GetPendingRequestsSnapshot(latestRow, latestEncCtx, forceDecrypt: true);
        var remaining = latestSnapshot.Requests
            .Where(r => !string.Equals(r.Id, cleanRequestId, StringComparison.Ordinal))
            .ToList();
        var reconciledRow = ReconcileRowWithPendingRequests(latestRow, remaining, inspectedAgentState: true);
        var (updatedSummary, _) = sessionProjector.BuildSessionSummary(
            cfg,
            reconciledRow,
            pinSettingsService.GetCachedPinnedOrderMap(),
            includeAvailableModels: true);

        return new HappierRespondRequestResponse
        {
            Ok = true,
            RequestId = cleanRequestId,
            PendingRequests = remaining,
            Session = updatedSummary
        };
    }

    private async Task DispatchStructuredQuestionAnswerAsync(
        ResolvedHappierConfig cfg,
        string sessionId,
        string requestId,
        string occurrenceId,
        Dictionary<string, List<string>> normalizedAnswers,
        bool supportsStructuredAnswersV1,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        var hasCommaInAnswer = normalizedAnswers.Values.Any(vals => vals.Any(v => v.Contains(',')));
        var preferModernV1 = supportsStructuredAnswersV1 || hasCommaInAnswer;

        if (preferModernV1)
        {
            var v1Payload = new JObject
            {
                ["id"] = requestId,
                ["structuredAnswersV1"] = JObject.FromObject(normalizedAnswers)
            };
            if (!string.IsNullOrWhiteSpace(occurrenceId))
            {
                v1Payload["occurrenceId"] = occurrenceId;
            }

            var v1Ack = await CallEncryptedSessionRpcAsync(
                cfg,
                sessionId,
                StructuredQuestionRpcMethod,
                v1Payload,
                encCtx,
                ct);

            if (v1Ack.Ok)
            {
                EnsureDispatchResultSucceeded(v1Ack, encCtx);
                return;
            }

            if (!HappierValueParsing.IsMethodUnavailable(v1Ack))
            {
                ThrowFromFailedRpcAck(v1Ack);
            }
        }

        var legacyAnswers = new JObject();
        foreach (var (questionKey, values) in normalizedAnswers)
        {
            legacyAnswers[questionKey] = string.Join(", ", values);
        }

        var legacyPayload = new JObject
        {
            ["id"] = requestId,
            ["approved"] = true,
            ["answers"] = legacyAnswers
        };
        if (!string.IsNullOrWhiteSpace(occurrenceId))
        {
            legacyPayload["occurrenceId"] = occurrenceId;
        }

        var legacyAck = await CallEncryptedSessionRpcAsync(
            cfg,
            sessionId,
            LegacyPermissionRpcMethod,
            legacyPayload,
            encCtx,
            ct);

        if (!legacyAck.Ok)
        {
            ThrowFromFailedRpcAck(legacyAck);
        }

        EnsureDispatchResultSucceeded(legacyAck, encCtx);
    }

    private async Task DispatchPermissionDecisionAsync(
        ResolvedHappierConfig cfg,
        string sessionId,
        string requestId,
        string occurrenceId,
        bool approved,
        string wireDecision,
        string? reason,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        var payload = new JObject
        {
            ["id"] = requestId,
            ["approved"] = approved,
            ["decision"] = wireDecision
        };
        if (!string.IsNullOrWhiteSpace(occurrenceId))
        {
            payload["occurrenceId"] = occurrenceId;
        }

        if (!string.IsNullOrWhiteSpace(reason))
        {
            payload["reason"] = reason;
        }

        if (!string.IsNullOrWhiteSpace(occurrenceId))
        {
            var occAck = await CallEncryptedSessionRpcAsync(
                cfg,
                sessionId,
                OccurrencePermissionRpcMethod,
                payload,
                encCtx,
                ct);

            if (occAck.Ok)
            {
                EnsureDispatchResultSucceeded(occAck, encCtx);
                return;
            }

            if (!HappierValueParsing.IsMethodUnavailable(occAck))
            {
                ThrowFromFailedRpcAck(occAck);
            }
        }

        var legacyAck = await CallEncryptedSessionRpcAsync(
            cfg,
            sessionId,
            LegacyPermissionRpcMethod,
            payload,
            encCtx,
            ct);

        if (!legacyAck.Ok)
        {
            ThrowFromFailedRpcAck(legacyAck);
        }

        EnsureDispatchResultSucceeded(legacyAck, encCtx);
    }

    private async Task<HappierRpcEnvelope> CallEncryptedSessionRpcAsync(
        ResolvedHappierConfig cfg,
        string sessionId,
        string methodSuffix,
        JObject payload,
        HappierEncryptionContext encCtx,
        CancellationToken ct)
    {
        var encodedParams = encCtx.Variant == HappierEncryptionVariant.Plain
            ? (JToken)payload
            : new JValue(HappierCrypto.EncryptToBase64(encCtx, payload));

        try
        {
            return await socketRpcClient.CallRpcAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                method: $"{sessionId}:{methodSuffix}",
                encodedParams: encodedParams,
                sessionId: sessionId,
                timeoutMs: 12000,
                cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or TimeoutException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Socket.IO RPC {Method} failed for session {SessionId}.", methodSuffix, sessionId);
            throw new HappierApiException(
                "Failed to reach live session runner over Happier relay.",
                "runner_unreachable",
                502);
        }
    }

    private static void EnsureDispatchResultSucceeded(HappierRpcEnvelope ack, HappierEncryptionContext encCtx)
    {
        if (string.IsNullOrWhiteSpace(ack.Result))
        {
            return;
        }

        var decoded = encCtx.Variant == HappierEncryptionVariant.Plain
            ? HappierValueParsing.ParseLooseJson(ack.Result)
            : HappierCrypto.DecryptFromBase64(encCtx, ack.Result) ?? HappierValueParsing.ParseLooseJson(ack.Result);

        if (decoded is not JObject resObj || resObj["ok"]?.Value<bool>() != false)
        {
            return;
        }

        var errorCode = resObj["errorCode"]?.Value<string>()?.Trim() ?? "permission_response_failed";
        var errorMsg = resObj["errorMessage"]?.Value<string>()?.Trim()
                       ?? resObj["error"]?.Value<string>()?.Trim()
                       ?? errorCode;

        if (errorCode is "permission_request_not_found" or "permission_request_expired")
        {
            throw new HappierApiException("This request has already been handled or expired.", errorCode, 409);
        }

        throw new HappierApiException($"Runner rejected response: {errorMsg}", errorCode, 502);
    }

    private static void ThrowFromFailedRpcAck(HappierRpcEnvelope ack)
    {
        var code = ack.ErrorCode?.Trim() ?? "rpc_failed";
        var msg = ack.Error?.Trim() ?? code;

        if (code.Contains("not_owner", StringComparison.OrdinalIgnoreCase) ||
            code.Contains("not_found", StringComparison.OrdinalIgnoreCase) ||
            code.Contains("expired", StringComparison.OrdinalIgnoreCase) ||
            HappierValueParsing.IsMethodUnavailable(ack))
        {
            throw new HappierApiException("This request is no longer active on the session runner.", code, 409);
        }

        if (code.Contains("invalid", StringComparison.OrdinalIgnoreCase))
        {
            throw new HappierApiException($"Invalid request answer payload: {msg}", code, 400);
        }

        throw new HappierApiException($"Session runner RPC failed: {msg}", code, 502);
    }

    private static Dictionary<string, List<string>> NormalizeStructuredAnswers(Dictionary<string, List<string>>? rawAnswers)
    {
        if (rawAnswers is null || rawAnswers.Count == 0)
        {
            throw new HappierApiException("At least one question answer is required.", "empty_answers", 400);
        }

        if (rawAnswers.Count > 32)
        {
            throw new HappierApiException("Too many structured question answers.", "too_many_answers", 400);
        }

        var normalized = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (rawKey, rawValues) in rawAnswers)
        {
            if (string.IsNullOrWhiteSpace(rawKey) || rawKey.Length > 4096 || rawValues is null)
            {
                continue;
            }

            var cleanValues = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawVal in rawValues)
            {
                if (string.IsNullOrWhiteSpace(rawVal))
                {
                    continue;
                }

                var cleanVal = rawVal.Trim();
                if (cleanVal.Length > 8192)
                {
                    cleanVal = cleanVal[..8192];
                }

                if (seen.Add(cleanVal))
                {
                    cleanValues.Add(cleanVal);
                }
            }

            if (cleanValues.Count > 0)
            {
                normalized[rawKey] = cleanValues;
            }
        }

        if (normalized.Count == 0)
        {
            throw new HappierApiException("At least one non-empty answer is required.", "empty_answers", 400);
        }

        return normalized;
    }

    internal static CachedPendingRequestsSnapshot ParseAgentStateSnapshot(
        string? rawAgentState,
        HappierEncryptionContext encCtx)
    {
        if (string.IsNullOrWhiteSpace(rawAgentState))
        {
            return EmptySnapshot;
        }

        var trimmed = rawAgentState.Trim();
        var stateToken = encCtx.Variant == HappierEncryptionVariant.Plain || trimmed.StartsWith('{')
            ? HappierValueParsing.ParseLooseJson(trimmed)
            : HappierCrypto.DecryptFromBase64(encCtx, trimmed) ?? HappierValueParsing.ParseLooseJson(trimmed);

        if (stateToken is not JObject stateObj)
        {
            return EmptySnapshot;
        }

        var capsObj = stateObj["capabilities"] as JObject;
        var supportsV1 = capsObj?["structuredQuestionAnswersV1Supported"]?.Value<bool>() == true;
        var steerCapabilities = ParseSteerCapabilities(stateObj, capsObj);

        if (stateObj["requests"] is not JObject requestsObj || !requestsObj.HasValues)
        {
            return new CachedPendingRequestsSnapshot([], supportsV1, steerCapabilities, ParsedAgentState: true);
        }

        var completedObj = stateObj["completedRequests"] as JObject;
        var list = new List<HappierPendingRequestDto>();

        foreach (var prop in requestsObj.Properties())
        {
            var requestId = prop.Name.Trim();
            if (string.IsNullOrWhiteSpace(requestId) || prop.Value is not JObject entry)
            {
                continue;
            }

            var toolName = entry["tool"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(toolName))
            {
                continue;
            }

            var occurrenceId = entry["occurrenceId"]?.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(occurrenceId))
            {
                occurrenceId = null;
            }

            if (IsCoveredByCompletedRequests(requestId, occurrenceId, completedObj))
            {
                continue;
            }

            var rawKind = entry["kind"]?.Value<string>()?.Trim();
            var kind = rawKind is "user_action" or "permission"
                ? rawKind
                : ResolveAgentRequestKind(toolName);

            var createdAt = entry["createdAt"]?.Value<long>() ?? 0;
            var arguments = entry["arguments"];

            if (IsAskUserQuestionToolName(toolName) &&
                arguments is JObject argObj &&
                argObj["questions"] is JArray questionsArr &&
                questionsArr.Count > 0)
            {
                var parsedQuestions = ParseStructuredQuestions(questionsArr);
                if (parsedQuestions.Count > 0)
                {
                    list.Add(new HappierPendingRequestDto
                    {
                        Id = requestId,
                        OccurrenceId = occurrenceId,
                        Kind = "user_action",
                        CardType = "question",
                        Tool = toolName,
                        Summary = parsedQuestions[0].Question,
                        AllowSessionApproval = false,
                        Questions = parsedQuestions,
                        CreatedAt = createdAt
                    });
                    continue;
                }
            }

            var (summary, detail) = FormatPermissionPreview(toolName, arguments);
            list.Add(new HappierPendingRequestDto
            {
                Id = requestId,
                OccurrenceId = occurrenceId,
                Kind = kind,
                CardType = "permission",
                Tool = toolName,
                Summary = summary,
                Detail = detail,
                AllowSessionApproval = string.Equals(kind, "permission", StringComparison.Ordinal),
                CreatedAt = createdAt
            });
        }

        var ordered = list
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        return new CachedPendingRequestsSnapshot(ordered, supportsV1, steerCapabilities, ParsedAgentState: true);
    }

    private static HappierSteerCapabilitiesDto? ParseSteerCapabilities(JObject stateObj, JObject? capsObj)
    {
        var controlledByUser = stateObj["controlledByUser"]?.Value<bool>() == true;
        var hasSteerKeys = capsObj is not null &&
                           (capsObj["inFlightSteerSupported"] is not null ||
                            capsObj["inFlightSteerAvailable"] is not null ||
                            capsObj["inFlightSteer"] is not null ||
                            capsObj["inFlightSteerUnavailableReason"] is not null ||
                            capsObj["inFlightConfigApplySupported"] is not null);

        if (!hasSteerKeys && !controlledByUser)
        {
            return null;
        }

        var legacySteer = capsObj?["inFlightSteer"]?.Value<bool>();
        var supported = capsObj?["inFlightSteerSupported"]?.Value<bool>() ?? legacySteer ?? false;
        var available = capsObj?["inFlightSteerAvailable"]?.Value<bool>() ?? legacySteer ?? supported;
        var unavailableReason = capsObj?["inFlightSteerUnavailableReason"]?.Value<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(unavailableReason))
        {
            unavailableReason = null;
        }

        if (controlledByUser)
        {
            available = false;
            unavailableReason ??= "controlled_by_user";
        }
        else if (!supported)
        {
            available = false;
        }

        var inFlightConfigApply = capsObj?["inFlightConfigApplySupported"]?.Value<bool>() == true;
        return new HappierSteerCapabilitiesDto
        {
            InFlightSteerSupported = supported,
            InFlightSteerAvailable = available,
            InFlightSteerUnavailableReason = unavailableReason,
            InFlightConfigApplySupported = inFlightConfigApply,
            ControlledByUser = controlledByUser
        };
    }

    private static bool IsCoveredByCompletedRequests(
        string requestId,
        string? occurrenceId,
        JObject? completedObj)
    {
        if (completedObj?[requestId] is not JObject completedEntry)
        {
            return false;
        }

        var completedOccurrenceId = completedEntry["occurrenceId"]?.Value<string>()?.Trim();
        if (!string.IsNullOrWhiteSpace(occurrenceId) && !string.IsNullOrWhiteSpace(completedOccurrenceId))
        {
            return string.Equals(occurrenceId, completedOccurrenceId, StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(occurrenceId);
    }

    private static string ResolveAgentRequestKind(string toolName)
    {
        if (IsAskUserQuestionToolName(toolName) ||
            string.Equals(toolName, "ExitPlanMode", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(toolName, "exit_plan_mode", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(toolName, "AcpHistoryImport", StringComparison.OrdinalIgnoreCase))
        {
            return "user_action";
        }

        return "permission";
    }

    private static bool IsAskUserQuestionToolName(string toolName)
    {
        return string.Equals(toolName, "AskUserQuestion", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(toolName, "ask_user_question", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(toolName, "ask_question", StringComparison.OrdinalIgnoreCase);
    }

    private static List<HappierQuestionPromptDto> ParseStructuredQuestions(JArray questionsArr)
    {
        var result = new List<HappierQuestionPromptDto>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in questionsArr.OfType<JObject>())
        {
            var rawId = ReadExactNonBlank(item["id"]);
            var rawQuestion = ReadExactNonBlank(item["question"]);
            var rawHeader = ReadExactNonBlank(item["header"]);

            var responseKey = rawId ?? rawQuestion ?? rawHeader;
            if (string.IsNullOrWhiteSpace(responseKey) || !seenKeys.Add(responseKey))
            {
                continue;
            }

            var displayQuestion = (rawQuestion ?? rawHeader ?? rawId)!.Trim();
            var cleanHeader = rawHeader?.Trim();
            if (string.Equals(cleanHeader, displayQuestion, StringComparison.Ordinal))
            {
                cleanHeader = null;
            }

            var multiSelect = item["multiSelect"]?.Value<bool>() == true ||
                              item["multiple"]?.Value<bool>() == true ||
                              item["is_multi_select"]?.Value<bool>() == true;

            var options = new List<HappierQuestionOptionDto>();
            var seenOptionValues = new HashSet<string>(StringComparer.Ordinal);
            string? otherPlaceholder = null;
            var sawOtherOption = false;

            if (item["options"] is JArray rawOptions)
            {
                foreach (var optToken in rawOptions)
                {
                    if (optToken.Type == JTokenType.String)
                    {
                        var strVal = ReadExactNonBlank(optToken);
                        if (strVal is not null && seenOptionValues.Add(strVal))
                        {
                            options.Add(new HappierQuestionOptionDto
                            {
                                Label = strVal.Trim(),
                                Value = strVal
                            });
                        }

                        continue;
                    }

                    if (optToken is not JObject optObj)
                    {
                        continue;
                    }

                    if (optObj["isOther"]?.Value<bool>() == true)
                    {
                        sawOtherOption = true;
                        otherPlaceholder ??= optObj["label"]?.Value<string>()?.Trim();
                        continue;
                    }

                    var answerValue = ReadExactNonBlank(optObj["value"])
                                      ?? ReadExactNonBlank(optObj["choice"])
                                      ?? ReadExactNonBlank(optObj["label"]);
                    if (answerValue is null || !seenOptionValues.Add(answerValue))
                    {
                        continue;
                    }

                    var displayLabel = (ReadExactNonBlank(optObj["label"]) ?? answerValue).Trim();
                    var desc = optObj["description"]?.Value<string>()?.Trim();
                    options.Add(new HappierQuestionOptionDto
                    {
                        Label = displayLabel,
                        Value = answerValue,
                        Description = string.IsNullOrWhiteSpace(desc) ? null : desc
                    });
                }
            }

            var freeformToken = item["freeform"];
            var hasExplicitFreeform = sawOtherOption ||
                                      (freeformToken?.Type == JTokenType.Boolean && freeformToken.Value<bool>()) ||
                                      freeformToken is JObject;
            var freeformPlaceholder = (freeformToken as JObject)?["placeholder"]?.Value<string>()?.Trim()
                                      ?? otherPlaceholder;

            result.Add(new HappierQuestionPromptDto
            {
                Key = responseKey,
                Header = string.IsNullOrWhiteSpace(cleanHeader) ? null : cleanHeader,
                Question = displayQuestion,
                MultiSelect = multiSelect,
                AllowsFreeform = hasExplicitFreeform || options.Count == 0,
                FreeformPlaceholder = string.IsNullOrWhiteSpace(freeformPlaceholder) ? null : freeformPlaceholder,
                Options = options
            });
        }

        return result;
    }

    private static (string Summary, string? Detail) FormatPermissionPreview(string toolName, JToken? arguments)
    {
        if (arguments is null || arguments.Type == JTokenType.Null)
        {
            return (toolName, null);
        }

        if (arguments.Type == JTokenType.String)
        {
            var str = arguments.Value<string>()?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(str)
                ? (toolName, null)
                : (TruncateSingleLine(str, 220), str.Length > 220 ? TruncateMultiLine(str, 640) : null);
        }

        if (arguments is not JObject obj || !obj.HasValues)
        {
            return (TruncateSingleLine(arguments.ToString(Formatting.None), 220), null);
        }

        var command = HappierValueParsing.FirstNonBlank(
            obj["command"]?.Type == JTokenType.String ? obj["command"]!.Value<string>() : null,
            obj["cmd"]?.Type == JTokenType.String ? obj["cmd"]!.Value<string>() : null,
            obj["CommandLine"]?.Type == JTokenType.String ? obj["CommandLine"]!.Value<string>() : null);
        if (string.IsNullOrWhiteSpace(command) && obj["command"] is JArray cmdArr)
        {
            command = string.Join(' ', cmdArr.Select(t => t.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(command))
        {
            var desc = HappierValueParsing.FirstNonBlank(
                obj["description"]?.Value<string>(),
                obj["cwd"]?.Value<string>(),
                obj["Cwd"]?.Value<string>());
            var summary = TruncateSingleLine(command, 220);
            var detail = command.Contains('\n') || command.Length > 220
                ? TruncateMultiLine(command, 640)
                : string.IsNullOrWhiteSpace(desc) ? null : TruncateSingleLine(desc, 240);
            return (summary, detail);
        }

        var filePath = HappierValueParsing.FirstNonBlank(
            obj["file_path"]?.Value<string>(),
            obj["path"]?.Value<string>(),
            obj["target_file"]?.Value<string>(),
            obj["absolute_path"]?.Value<string>(),
            obj["notebook_path"]?.Value<string>());
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var snippet = HappierValueParsing.FirstNonBlank(
                obj["new_string"]?.Value<string>(),
                obj["content"]?.Value<string>(),
                obj["code_content"]?.Value<string>(),
                obj["pattern"]?.Value<string>());
            return (
                TruncateSingleLine(filePath, 220),
                string.IsNullOrWhiteSpace(snippet) ? null : TruncateMultiLine(snippet, 480));
        }

        var plan = obj["plan"]?.Value<string>()?.Trim();
        if (!string.IsNullOrWhiteSpace(plan))
        {
            var firstLine = plan.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? toolName;
            return (TruncateSingleLine(firstLine, 180), TruncateMultiLine(plan, 720));
        }

        var urlOrQuery = HappierValueParsing.FirstNonBlank(
            obj["url"]?.Value<string>(),
            obj["Url"]?.Value<string>(),
            obj["query"]?.Value<string>(),
            obj["prompt"]?.Value<string>());
        if (!string.IsNullOrWhiteSpace(urlOrQuery))
        {
            return (TruncateSingleLine(urlOrQuery, 220), null);
        }

        var compactJson = obj.ToString(Formatting.None);
        if (compactJson.Length <= 200)
        {
            return (compactJson, null);
        }

        return (TruncateSingleLine(compactJson, 180), TruncateMultiLine(obj.ToString(Formatting.Indented), 600));
    }

    private static string? ReadExactNonBlank(JToken? token)
    {
        if (token?.Type != JTokenType.String)
        {
            return null;
        }

        var value = token.Value<string>();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string TruncateSingleLine(string input, int maxChars)
    {
        var collapsed = string.Join(' ', input.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return collapsed.Length <= maxChars ? collapsed : $"{collapsed[..maxChars]}…";
    }

    private static string TruncateMultiLine(string input, int maxChars)
    {
        var normalized = input.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return normalized.Length <= maxChars ? normalized : $"{normalized[..maxChars]}…";
    }

    private static string BuildGenerationKey(string sessionId) => $"lh:pending-reqs-gen:{sessionId}";
}
