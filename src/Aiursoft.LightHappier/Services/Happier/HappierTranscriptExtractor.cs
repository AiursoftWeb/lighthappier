using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public static partial class HappierTranscriptExtractor
{
    [GeneratedRegex(@"(?is)<options>\s*(.*?)\s*</options>\s*$")]
    private static partial Regex TrailingOptionsBlockRegex();

    [GeneratedRegex(@"(?is)<option>(.*?)</option>")]
    private static partial Regex SingleOptionItemRegex();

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

    internal static List<HappierMessageDto> ExtractAndCollapseMessages(
        IReadOnlyList<RawTranscriptRow> orderedRows,
        HappierEncryptionContext encCtx,
        string? customWorkspaceRelativeDir = null)
    {
        var result = new List<HappierMessageDto>();
        var pendingToolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var pendingToolOrder = new List<string>();
        var streamSegmentIndexByLocalId = new Dictionary<string, int>(StringComparer.Ordinal);
        var streamSegmentUpdatedAtByLocalId = new Dictionary<string, long>(StringComparer.Ordinal);
        RawTranscriptRow? lastToolRow = null;

        void UpsertAgentMessage(HappierMessageDto message, long? streamUpdatedAtMs)
        {
            if (!string.IsNullOrWhiteSpace(message.StreamSegmentLocalId) &&
                streamSegmentIndexByLocalId.TryGetValue(message.StreamSegmentLocalId, out var existingIdx))
            {
                if (streamUpdatedAtMs.HasValue &&
                    streamSegmentUpdatedAtByLocalId.TryGetValue(message.StreamSegmentLocalId, out var prevUpdatedAt) &&
                    streamUpdatedAtMs.Value < prevUpdatedAt)
                {
                    return;
                }

                result[existingIdx] = message;
                if (streamUpdatedAtMs.HasValue)
                {
                    streamSegmentUpdatedAtByLocalId[message.StreamSegmentLocalId] = streamUpdatedAtMs.Value;
                }

                return;
            }

            if (!string.IsNullOrWhiteSpace(message.StreamSegmentLocalId))
            {
                streamSegmentIndexByLocalId[message.StreamSegmentLocalId] = result.Count;
                if (streamUpdatedAtMs.HasValue)
                {
                    streamSegmentUpdatedAtByLocalId[message.StreamSegmentLocalId] = streamUpdatedAtMs.Value;
                }
            }

            result.Add(message);
        }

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
                var rawUserText = ExtractUserMessageText(body);
                if (!IsCliCaveatNoise(rawUserText))
                {
                    var (cleanUserText, userAttachments) = HappierAttachmentService.ExtractUserMessageAndAttachments(
                        msgObj,
                        customWorkspaceRelativeDir);
                    if (!string.IsNullOrWhiteSpace(cleanUserText) || userAttachments.Count > 0)
                    {
                        FlushPendingTools();
                        result.Add(new HappierMessageDto
                        {
                            Id = row.Id,
                            Seq = row.Seq,
                            LocalId = row.LocalId,
                            Role = "user",
                            Kind = "message",
                            Text = cleanUserText,
                            Tools = [],
                            Options = [],
                            Attachments = userAttachments.Count > 0 ? userAttachments : null,
                            CreatedAt = row.CreatedAt
                        });
                    }
                }

                continue;
            }

            ExtractAgentItems(body, role, out var agentText, out var toolNames, out var eventText);
            var (agentMedia, unavailableMedia) = HappierAttachmentService.ExtractSessionMediaAttachments(
                msgObj,
                customWorkspaceRelativeDir);
            var hasAgentMedia = agentMedia.Count > 0 || unavailableMedia.Count > 0;
            var (streamState, streamSegmentLocalId, streamUpdatedAtMs) = ExtractAssistantStreamSegmentMeta(msgObj);

            foreach (var tool in toolNames)
            {
                AddToolCall(row, tool);
            }

            if (!string.IsNullOrWhiteSpace(agentText) && !IsCliCaveatNoise(agentText))
            {
                FlushPendingTools();
                var (cleanText, options) = ExtractTrailingOptions(agentText);
                if (!string.IsNullOrWhiteSpace(cleanText) || options.Count > 0 || hasAgentMedia)
                {
                    UpsertAgentMessage(
                        new HappierMessageDto
                        {
                            Id = row.Id,
                            Seq = row.Seq,
                            LocalId = row.LocalId,
                            Role = "agent",
                            Kind = "message",
                            Text = cleanText,
                            Tools = [],
                            Options = options,
                            Attachments = agentMedia.Count > 0 ? agentMedia : null,
                            UnavailableMedia = unavailableMedia.Count > 0 ? unavailableMedia : null,
                            StreamState = streamState,
                            StreamSegmentLocalId = streamSegmentLocalId,
                            CreatedAt = row.CreatedAt
                        },
                        streamUpdatedAtMs);
                }
            }
            else if (hasAgentMedia)
            {
                FlushPendingTools();
                UpsertAgentMessage(
                    new HappierMessageDto
                    {
                        Id = row.Id,
                        Seq = row.Seq,
                        LocalId = row.LocalId,
                        Role = "agent",
                        Kind = "message",
                        Text = string.Empty,
                        Tools = [],
                        Options = [],
                        Attachments = agentMedia.Count > 0 ? agentMedia : null,
                        UnavailableMedia = unavailableMedia.Count > 0 ? unavailableMedia : null,
                        StreamState = streamState,
                        StreamSegmentLocalId = streamSegmentLocalId,
                        CreatedAt = row.CreatedAt
                    },
                    streamUpdatedAtMs);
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

    internal static (string? StreamState, string? SegmentLocalId, long? UpdatedAtMs) ExtractAssistantStreamSegmentMeta(JObject msgObj)
    {
        if (msgObj["meta"]?["happierStreamSegmentV1"] is not JObject segment)
        {
            return (null, null, null);
        }

        if (segment["v"]?.Value<int?>() != 1)
        {
            return (null, null, null);
        }

        var kind = segment["segmentKind"]?.Value<string>()?.Trim();
        if (!string.Equals(kind, "assistant", StringComparison.Ordinal))
        {
            return (null, null, null);
        }

        var rawState = segment["segmentState"]?.Value<string>()?.Trim();
        var streamState = string.Equals(rawState, "streaming", StringComparison.Ordinal)
            ? "streaming"
            : null;
        var segmentLocalId = segment["segmentLocalId"]?.Value<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(segmentLocalId))
        {
            segmentLocalId = null;
        }

        var updatedAtMs = segment["updatedAtMs"]?.Value<long?>();
        return (streamState, segmentLocalId, updatedAtMs);
    }

    internal static JToken? DecryptTranscriptContent(JObject? contentWrapper, HappierEncryptionContext encCtx)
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

    internal static string ExtractUserMessageText(JToken? body)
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
}
