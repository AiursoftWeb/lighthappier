using System.Security.Cryptography;
using System.Text;
using Aiursoft.LightHappier.Configuration;
using Aiursoft.Scanner.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierOpenAiService(
    IOptions<HappierSettings> happierOptions,
    GlobalSettingsService globalSettingsService,
    HappierService happierService) : IScopedDependency
{
    private static readonly string[] GenericModelPrefixes =
    [
        "gpt-",
        "chatgpt-",
        "o1",
        "o3",
        "o4",
        "claude-",
        "gemini-",
        "deepseek-",
        "qwen",
        "llama"
    ];

    public async Task<ResolvedOpenAiConfig> ResolveConfigAsync()
    {
        var opt = happierOptions.Value;

        var apiKey = HappierValueParsing.FirstNonBlank(
            opt.OpenAiApiKey,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierOpenAiApiKey),
            string.Empty).Trim();

        var defaultSessionId = HappierValueParsing.FirstNonBlank(
            opt.OpenAiDefaultSessionId,
            await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierOpenAiDefaultSessionId),
            string.Empty).Trim();

        var timeoutRaw = await globalSettingsService.GetSettingValueAsync(SettingsMap.HappierOpenAiResponseTimeoutSeconds);
        var timeoutSeconds = opt.OpenAiResponseTimeoutSeconds;
        if (timeoutSeconds <= 0 && int.TryParse(timeoutRaw, out var parsedGlobal) && parsedGlobal > 0)
        {
            timeoutSeconds = parsedGlobal;
        }
        else if (int.TryParse(timeoutRaw, out var globalOverride) &&
                 globalOverride > 0 &&
                 opt.OpenAiResponseTimeoutSeconds == 120)
        {
            timeoutSeconds = globalOverride;
        }

        timeoutSeconds = Math.Clamp(timeoutSeconds <= 0 ? 120 : timeoutSeconds, 5, 600);

        return new ResolvedOpenAiConfig
        {
            ApiKey = apiKey,
            DefaultSessionId = defaultSessionId,
            ResponseTimeoutSeconds = timeoutSeconds
        };
    }

    public static bool IsAuthorized(string? providedKey, string configuredKey)
    {
        if (string.IsNullOrWhiteSpace(configuredKey) || string.IsNullOrWhiteSpace(providedKey))
        {
            return false;
        }

        var left = Encoding.UTF8.GetBytes(providedKey.Trim());
        var right = Encoding.UTF8.GetBytes(configuredKey.Trim());
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    public static string? ExtractApiKey(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Authorization", out var authValues))
        {
            foreach (var raw in authValues)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var trimmed = raw.Trim();
                if (trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var token = trimmed["Bearer ".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        return token;
                    }
                }
            }
        }

        if (request.Headers.TryGetValue("x-api-key", out var xApiKeyValues))
        {
            var token = xApiKeyValues.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
            if (!string.IsNullOrWhiteSpace(token))
            {
                return token;
            }
        }

        return null;
    }

    public static string ResolveTargetSessionId(string? requestedModel, string defaultSessionId)
    {
        var model = requestedModel?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(model) ||
            string.Equals(model, "default", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(defaultSessionId))
            {
                throw new HappierApiException(
                    "No target Happier session was specified. Pass a Happier session ID in 'model' or configure Happier:OpenAiDefaultSessionId.",
                    "missing_session_id",
                    400);
            }

            return HappierValueParsing.RequireSessionId(defaultSessionId);
        }

        if (!string.IsNullOrWhiteSpace(defaultSessionId) && LooksLikeGenericModelName(model))
        {
            return HappierValueParsing.RequireSessionId(defaultSessionId);
        }

        return HappierValueParsing.RequireSessionId(model);
    }

    public static string ExtractLatestUserPrompt(IReadOnlyList<OpenAiChatMessageInput>? messages)
    {
        if (messages is null || messages.Count == 0)
        {
            throw new HappierApiException("The 'messages' array must contain at least one user message.", "empty_messages", 400);
        }

        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var msg = messages[i];
            if (!string.Equals(msg.Role.Trim(), "user", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = ExtractMessageContentText(msg.Content);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text;
            }
        }

        throw new HappierApiException("No non-empty user message was found in 'messages'.", "missing_user_message", 400);
    }

    public static string ExtractMessageContentText(JToken? content)
    {
        if (content is null || content.Type == JTokenType.Null)
        {
            return string.Empty;
        }

        if (content.Type == JTokenType.String)
        {
            return content.Value<string>()?.Trim() ?? string.Empty;
        }

        if (content is JArray parts)
        {
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                if (part.Type == JTokenType.String)
                {
                    var piece = part.Value<string>();
                    if (!string.IsNullOrWhiteSpace(piece))
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(piece.Trim());
                    }
                }
                else if (part is JObject obj)
                {
                    var type = obj["type"]?.Value<string>();
                    if (string.IsNullOrWhiteSpace(type) ||
                        string.Equals(type, "text", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(type, "input_text", StringComparison.OrdinalIgnoreCase))
                    {
                        var piece = obj["text"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(piece))
                        {
                            if (sb.Length > 0) sb.Append('\n');
                            sb.Append(piece.Trim());
                        }
                    }
                }
            }

            return sb.ToString().Trim();
        }

        return content.ToString().Trim();
    }

    public async Task<OpenAiModelListResponse> ListModelsAsync(
        ResolvedOpenAiConfig openAiConfig,
        CancellationToken ct = default)
    {
        var list = await happierService.ListSessionsAsync(limit: 60, includeArchived: false, ct: ct);
        var items = new List<OpenAiModelItem>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (!string.IsNullOrWhiteSpace(openAiConfig.DefaultSessionId))
        {
            items.Add(new OpenAiModelItem
            {
                Id = "default",
                Created = now,
                OwnedBy = "lighthappier",
                Title = $"Default session ({openAiConfig.DefaultSessionId})"
            });
        }

        foreach (var s in list.Sessions)
        {
            items.Add(new OpenAiModelItem
            {
                Id = s.Id,
                Created = s.CreatedAt > 0 ? s.CreatedAt / 1000 : now,
                OwnedBy = string.IsNullOrWhiteSpace(s.Backend) ? "lighthappier" : s.Backend,
                Title = s.Title
            });
        }

        return new OpenAiModelListResponse
        {
            Object = "list",
            Data = items
        };
    }

    public async Task<OpenAiTurnResult> SendAndAwaitReplyAsync(
        string sessionId,
        string promptText,
        TimeSpan timeout,
        Func<string, Task>? onTextDelta = null,
        CancellationToken ct = default)
    {
        var completionId = $"chatcmpl-{Guid.NewGuid():N}";
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Capture current session cursor before sending so we only read messages produced by this turn.
        var baseline = await happierService.GetRecentMessagesAsync(sessionId, limit: 1, ct: ct);
        var turnStartCursor = baseline.LatestSeq;
        var cursor = turnStartCursor;

        var sendResult = await happierService.SendMessageAsync(
            sessionId,
            new HappierSendMessageRequest
            {
                Text = promptText,
                LocalId = $"openai-{Guid.NewGuid():N}"
            },
            ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        var waitToken = timeoutCts.Token;

        var agentTextsBySeq = new SortedDictionary<int, string>();
        var streamStatesBySeq = new Dictionary<int, string?>();
        var emittedLength = 0;
        var sawThinking = false;
        DateTimeOffset? lastTextUpdatedAt = null;
        var finishReason = "stop";

        try
        {
            while (!waitToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400), waitToken);

                // Re-fetch from the first agent message seq of this turn so upstream in-place
                // streaming updates (didUpdate=true without advancing session seq) are never missed.
                int? refreshFromSeq = agentTextsBySeq.Count > 0 ? agentTextsBySeq.Keys.Min() : null;

                var poll = await happierService.GetRecentMessagesAsync(
                    sessionId,
                    limit: 20,
                    afterSeq: cursor,
                    refreshFromSeq: refreshFromSeq,
                    ct: waitToken);

                if (poll.LatestSeq > cursor)
                {
                    cursor = poll.LatestSeq;
                }

                if (poll.Session.Thinking || poll.Session.PendingCount > 0)
                {
                    sawThinking = true;
                }

                var updatedText = false;
                foreach (var msg in poll.Messages)
                {
                    if (msg.Seq <= turnStartCursor)
                    {
                        continue;
                    }

                    if (string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(sendResult.LocalId) &&
                        string.Equals(msg.LocalId, sendResult.LocalId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    streamStatesBySeq[msg.Seq] = msg.StreamState;

                    var clean = msg.Text.Trim();
                    if (string.IsNullOrWhiteSpace(clean))
                    {
                        continue;
                    }

                    if (!agentTextsBySeq.TryGetValue(msg.Seq, out var existingText) ||
                        !string.Equals(existingText, clean, StringComparison.Ordinal))
                    {
                        agentTextsBySeq[msg.Seq] = clean;
                        updatedText = true;
                    }
                }

                var combined = string.Join("\n\n", agentTextsBySeq.Values);
                if (updatedText)
                {
                    lastTextUpdatedAt = DateTimeOffset.UtcNow;
                }

                if (updatedText && combined.Length > emittedLength)
                {
                    if (onTextDelta is not null)
                    {
                        var delta = combined[emittedLength..];
                        await onTextDelta(delta);
                    }

                    emittedLength = combined.Length;
                }

                var hasReply = agentTextsBySeq.Count > 0;
                var hasActiveStream = streamStatesBySeq.Values.Any(s =>
                    string.Equals(s, "streaming", StringComparison.OrdinalIgnoreCase));
                var sessionSettled = !poll.Session.Thinking && poll.Session.PendingCount == 0 && !hasActiveStream;
                var turnExplicitlyEnded = string.Equals(poll.Session.LatestTurnStatus, "completed", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(poll.Session.LatestTurnStatus, "idle", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(poll.Session.LatestTurnStatus, "failed", StringComparison.OrdinalIgnoreCase);

                // Never break on the same poll where text just grew; wait for at least one quiet refresh poll.
                if (hasReply && sessionSettled && !updatedText)
                {
                    if (sawThinking || turnExplicitlyEnded)
                    {
                        break;
                    }

                    // If the turn completed faster than our first poll saw Thinking=true, wait briefly for trailing chunks.
                    if (lastTextUpdatedAt.HasValue && DateTimeOffset.UtcNow - lastTextUpdatedAt.Value >= TimeSpan.FromMilliseconds(800))
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            finishReason = "length";
        }

        var finalReply = string.Join("\n\n", agentTextsBySeq.Values).Trim();
        if (string.IsNullOrWhiteSpace(finalReply))
        {
            throw new HappierApiException(
                $"Timed out waiting for Happier session '{sessionId}' to reply after {(int)timeout.TotalSeconds}s.",
                "upstream_timeout",
                504);
        }

        return new OpenAiTurnResult
        {
            CompletionId = completionId,
            CreatedUnixSeconds = created,
            ReplyText = finalReply,
            FinishReason = finishReason
        };
    }

    private static bool LooksLikeGenericModelName(string model)
    {
        foreach (var prefix in GenericModelPrefixes)
        {
            if (model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
