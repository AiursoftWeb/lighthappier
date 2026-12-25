using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.Scanner.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

public sealed record DownloadedSessionAttachment(
    byte[] Content,
    string MimeType,
    string FileName,
    string? Sha256);

public partial class HappierAttachmentService(
    HappierRelayHttpClient relayHttp,
    HappierMetadataService metadataService,
    HappierPinSettingsService pinSettingsService,
    HappierSocketRpcClient socketRpcClient,
    ILogger<HappierAttachmentService> logger) : IScopedDependency
{
    public const int DefaultMaxAttachmentSizeBytes = 25 * 1024 * 1024;
    public const int MaxAllowedAttachmentSizeBytes = 50 * 1024 * 1024;
    public const int MaxAttachmentSizeBytes = DefaultMaxAttachmentSizeBytes;
    public const int MaxAttachmentsPerMessage = 6;
    private const int DefaultTransferChunkSizeBytes = 262_144;

    private const string AttachmentsInstructionHeader =
        "Attachments: open and analyze these files before answering. Relative paths are relative to the session working directory, not your home directory.";

    [GeneratedRegex(@"(?is)(?:^|\r?\n+)(?:Attachments:\s*open and analyze these files before answering\.[^\r\n]*\r?\n+)?\[attachments\]\s*(?<body>.*?)\s*\[/attachments\]\s*$")]
    private static partial Regex TrailingAttachmentsBlockRegex();

    [GeneratedRegex(@"^\s*-\s+(?<path>\S+)(?:\s+\((?<name>[^,()]+),\s*(?<mime>[^,()]+),\s*(?<size>\d+)\s+bytes\))?\s*$")]
    private static partial Regex AttachmentBulletLineRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]{1,96}$")]
    private static partial Regex SafeLocalIdRegex();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256HexRegex();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.-]*://")]
    private static partial Regex UrlSchemePrefixRegex();

    private sealed record BulkUploadExecutionResult(
        bool TargetAvailable,
        HappierRpcEnvelope? ErrorEnvelope,
        string? Path,
        long SizeBytes,
        string? Sha256);

    private sealed record BulkDownloadExecutionResult(
        bool TargetAvailable,
        HappierRpcEnvelope? ErrorEnvelope,
        byte[]? Content,
        string? FileName);

    public static bool IsTargetUnavailableForFallback(HappierRpcEnvelope ack) =>
        HappierValueParsing.IsTargetUnavailableForFallback(ack);

    public static bool TryDetectSupportedImageMimeType(
        ReadOnlySpan<byte> bytes,
        out string mimeType,
        out string defaultExtension)
    {
        if (bytes.Length >= 8 &&
            bytes[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            mimeType = "image/png";
            defaultExtension = ".png";
            return true;
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            mimeType = "image/jpeg";
            defaultExtension = ".jpg";
            return true;
        }

        if (bytes.Length >= 6 &&
            (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)))
        {
            mimeType = "image/gif";
            defaultExtension = ".gif";
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[..4].SequenceEqual("RIFF"u8) &&
            bytes[8..12].SequenceEqual("WEBP"u8))
        {
            mimeType = "image/webp";
            defaultExtension = ".webp";
            return true;
        }

        mimeType = string.Empty;
        defaultExtension = string.Empty;
        return false;
    }

    public static string SanitizeAttachmentFileName(string? rawFileName, string defaultExtension)
    {
        var ext = string.IsNullOrWhiteSpace(defaultExtension) ? ".png" : defaultExtension.ToLowerInvariant();
        var normalizedRaw = (rawFileName ?? string.Empty).Replace('\\', '/').Trim();
        var leaf = Path.GetFileName(normalizedRaw);

        var rawStem = Path.GetFileNameWithoutExtension(leaf);
        var sb = new StringBuilder(rawStem.Length);
        var lastWasSeparator = false;
        foreach (var ch in rawStem)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                sb.Append(ch);
                lastWasSeparator = false;
            }
            else if (!lastWasSeparator && sb.Length > 0)
            {
                sb.Append('_');
                lastWasSeparator = true;
            }
        }

        var stem = sb.ToString().Trim('.', '_', '-');
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "image";
        }

        if (stem.Length > 64)
        {
            stem = stem[..64].TrimEnd('.', '_', '-');
        }

        var candidateExt = Path.GetExtension(leaf).ToLowerInvariant();
        var finalExt = candidateExt switch
        {
            ".png" when ext == ".png" => ".png",
            ".jpg" or ".jpeg" when ext == ".jpg" => candidateExt,
            ".gif" when ext == ".gif" => ".gif",
            ".webp" when ext == ".webp" => ".webp",
            _ => ext
        };

        return $"{stem}{finalExt}";
    }

    public static bool IsPreviewableImageMimeType(string? mimeType)
    {
        var clean = mimeType?.Trim().ToLowerInvariant();
        return clean is "image/png" or "image/jpeg" or "image/webp" or "image/gif";
    }

    public static string SanitizeDownloadFileName(string? rawFileName, string fallbackExtension = ".bin")
    {
        var normalizedRaw = (rawFileName ?? string.Empty).Replace('\\', '/').Trim();
        var leaf = Path.GetFileName(normalizedRaw);
        var rawStem = Path.GetFileNameWithoutExtension(leaf);
        var sb = new StringBuilder(rawStem.Length);
        var lastWasSeparator = false;
        foreach (var ch in rawStem)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
            {
                sb.Append(ch);
                lastWasSeparator = false;
            }
            else if (!lastWasSeparator && sb.Length > 0)
            {
                sb.Append('_');
                lastWasSeparator = true;
            }
        }

        var stem = sb.ToString().Trim('.', '_', '-');
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "attachment";
        }

        if (stem.Length > 64)
        {
            stem = stem[..64].TrimEnd('.', '_', '-');
        }

        var rawExt = Path.GetExtension(leaf).ToLowerInvariant();
        if (rawExt.Length is >= 2 and <= 11 &&
            rawExt[0] == '.' &&
            rawExt[1..].All(char.IsLetterOrDigit))
        {
            return $"{stem}{rawExt}";
        }

        var cleanFallback = string.IsNullOrWhiteSpace(fallbackExtension) ? ".bin" : fallbackExtension.ToLowerInvariant();
        return $"{stem}{cleanFallback}";
    }

    public static string ResolveSafeDownloadMimeType(string? fileName)
    {
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "application/pdf",
            ".txt" or ".log" => "text/plain",
            ".json" => "application/json",
            ".csv" => "text/csv",
            ".md" => "text/markdown",
            ".zip" => "application/zip",
            ".tar" => "application/x-tar",
            ".gz" => "application/gzip",
            _ => "application/octet-stream"
        };
    }

    private static bool IsAllowedMediaCategoryAndDepth(string[] segments, int categoryIndex)
    {
        if (categoryIndex < 0 || categoryIndex >= segments.Length)
        {
            return false;
        }

        var category = segments[categoryIndex];
        if (string.Equals(category, "messages", StringComparison.Ordinal))
        {
            return segments.Length >= categoryIndex + 3 &&
                   !string.IsNullOrWhiteSpace(segments[categoryIndex + 1]) &&
                   !string.IsNullOrWhiteSpace(segments[categoryIndex + 2]);
        }

        if (string.Equals(category, "generated", StringComparison.Ordinal) ||
            string.Equals(category, "artifacts", StringComparison.Ordinal))
        {
            return segments.Length >= categoryIndex + 2 &&
                   !string.IsNullOrWhiteSpace(segments[categoryIndex + 1]);
        }

        return false;
    }

    public static string? NormalizeSessionAttachmentUploadPath(
        string? rawPath,
        string? customWorkspaceRelativeDir = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Contains('\0') || UrlSchemePrefixRegex().IsMatch(trimmed))
        {
            return null;
        }

        var normalized = trimmed.Replace('\\', '/');
        var isRooted = normalized.StartsWith('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4)
        {
            return null;
        }

        foreach (var segment in segments)
        {
            if (segment is "." or ".." || segment.Contains(':'))
            {
                return null;
            }
        }

        if (!isRooted)
        {
            if (string.Equals(segments[0], ".happier", StringComparison.Ordinal) &&
                string.Equals(segments[1], "uploads", StringComparison.Ordinal) &&
                IsAllowedMediaCategoryAndDepth(segments, 2))
            {
                return string.Join('/', segments);
            }

            if (!string.IsNullOrWhiteSpace(customWorkspaceRelativeDir))
            {
                var normalizedCustomDir = HappierPinSettingsService.NormalizeAttachmentWorkspaceRelativeDir(customWorkspaceRelativeDir);
                var customSegments = normalizedCustomDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (customSegments.Length > 0 &&
                    segments.Length >= customSegments.Length + 2)
                {
                    var prefixMatches = true;
                    for (var i = 0; i < customSegments.Length; i++)
                    {
                        if (!string.Equals(segments[i], customSegments[i], StringComparison.Ordinal))
                        {
                            prefixMatches = false;
                            break;
                        }
                    }

                    if (prefixMatches && IsAllowedMediaCategoryAndDepth(segments, customSegments.Length))
                    {
                        return string.Join('/', segments);
                    }
                }
            }
        }

        if (isRooted)
        {
            for (var i = 0; i <= segments.Length - 5; i++)
            {
                if (string.Equals(segments[i], "happier", StringComparison.Ordinal) &&
                    string.Equals(segments[i + 1], "uploads", StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(segments[i + 2]) &&
                    IsAllowedMediaCategoryAndDepth(segments, i + 3))
                {
                    return "/" + string.Join('/', segments);
                }
            }
        }

        return null;
    }

    public static string NormalizeOrCreateMessageLocalId(string? rawLocalId)
    {
        if (string.IsNullOrWhiteSpace(rawLocalId))
        {
            return Guid.NewGuid().ToString();
        }

        var trimmed = rawLocalId.Trim();
        if (!SafeLocalIdRegex().IsMatch(trimmed))
        {
            throw new HappierApiException(
                "Invalid message localId format.",
                "invalid_local_id",
                400);
        }

        return trimmed;
    }

    public static List<HappierUploadedAttachmentInput> ValidateUploadedAttachmentsForSend(
        IReadOnlyList<HappierUploadedAttachmentInput>? attachments,
        long? maxFileBytes = null,
        string? customWorkspaceRelativeDir = null)
    {
        if (attachments is null || attachments.Count == 0)
        {
            return [];
        }

        if (attachments.Count > MaxAttachmentsPerMessage)
        {
            throw new HappierApiException(
                $"A message can include at most {MaxAttachmentsPerMessage} image attachments.",
                "too_many_attachments",
                400);
        }

        var effectiveMaxBytes = Math.Clamp(
            maxFileBytes ?? DefaultMaxAttachmentSizeBytes,
            1024L,
            MaxAllowedAttachmentSizeBytes);

        var validated = new List<HappierUploadedAttachmentInput>(attachments.Count);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in attachments)
        {
            var normalizedPath = NormalizeSessionAttachmentUploadPath(item.Path, customWorkspaceRelativeDir)
                                 ?? throw new HappierApiException(
                                     "Invalid attachment upload path.",
                                     "invalid_attachment_path",
                                     400);

            if (!seenPaths.Add(normalizedPath))
            {
                continue;
            }

            var cleanMime = item.MimeType.Trim().ToLowerInvariant();
            var defaultExt = cleanMime switch
            {
                "image/png" => ".png",
                "image/jpeg" => ".jpg",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                _ => throw new HappierApiException(
                    "Unsupported attachment image MIME type.",
                    "unsupported_image_type",
                    400)
            };

            if (item.SizeBytes <= 0 || item.SizeBytes > effectiveMaxBytes)
            {
                throw new HappierApiException(
                    $"Attachment size is invalid or exceeds the {FormatByteLimit(effectiveMaxBytes)} limit.",
                    "attachment_too_large",
                    400);
            }

            var cleanSha = item.Sha256.Trim().ToLowerInvariant();
            if (!Sha256HexRegex().IsMatch(cleanSha))
            {
                throw new HappierApiException(
                    "Invalid attachment SHA-256 digest.",
                    "invalid_attachment_sha256",
                    400);
            }

            validated.Add(new HappierUploadedAttachmentInput
            {
                Name = SanitizeAttachmentFileName(item.Name, defaultExt),
                Path = normalizedPath,
                MimeType = cleanMime,
                SizeBytes = item.SizeBytes,
                Sha256 = cleanSha
            });
        }

        return validated;
    }

    public static string ComposeUserMessageWithAttachments(
        string? rawText,
        IReadOnlyList<HappierUploadedAttachmentInput> validatedAttachments)
    {
        var cleanText = (rawText ?? string.Empty).Trim();
        if (validatedAttachments.Count == 0)
        {
            return cleanText;
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(cleanText))
        {
            sb.Append(cleanText);
            sb.Append("\n\n");
        }

        sb.Append(AttachmentsInstructionHeader);
        sb.Append('\n');
        sb.Append("[attachments]\n");
        foreach (var att in validatedAttachments)
        {
            sb.Append("- ")
              .Append(att.Path)
              .Append(" (")
              .Append(att.Name)
              .Append(", ")
              .Append(att.MimeType)
              .Append(", ")
              .Append(att.SizeBytes)
              .Append(" bytes)\n");
        }

        sb.Append("[/attachments]");
        return sb.ToString();
    }

    public static void PopulateAttachmentMetadata(
        JObject msgMeta,
        IReadOnlyList<HappierUploadedAttachmentInput> validatedAttachments)
    {
        if (validatedAttachments.Count == 0)
        {
            return;
        }

        var envelopeArray = new JArray();
        var structuredAttachmentsArray = new JArray();
        foreach (var att in validatedAttachments)
        {
            envelopeArray.Add(new JObject
            {
                ["kind"] = "image",
                ["name"] = att.Name,
                ["path"] = att.Path,
                ["mimeType"] = att.MimeType,
                ["sizeBytes"] = att.SizeBytes,
                ["sha256"] = att.Sha256
            });

            structuredAttachmentsArray.Add(new JObject
            {
                ["type"] = "localImage",
                ["kind"] = "image",
                ["name"] = att.Name,
                ["path"] = att.Path,
                ["localPath"] = att.Path,
                ["mimeType"] = att.MimeType,
                ["sizeBytes"] = att.SizeBytes,
                ["sha256"] = att.Sha256,
                ["provenance"] = new JObject
                {
                    ["kind"] = "sessionAttachmentUpload"
                }
            });
        }

        msgMeta["happier"] = new JObject
        {
            ["kind"] = "attachments.v1",
            ["payload"] = new JObject
            {
                ["attachments"] = envelopeArray
            }
        };

        msgMeta["happierStructuredInputV1"] = new JObject
        {
            ["v"] = 1,
            ["attachments"] = structuredAttachmentsArray
        };
    }

    public static (List<HappierAttachmentDto> Media, List<HappierUnavailableMediaDto> Unavailable)
        ExtractSessionMediaAttachments(
            JObject msgObj,
            string? customWorkspaceRelativeDir = null)
    {
        var media = new List<HappierAttachmentDto>();
        var unavailable = new List<HappierUnavailableMediaDto>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenUnavailableIds = new HashSet<string>(StringComparer.Ordinal);

        if (msgObj["meta"] is not JObject metaObj)
        {
            return (media, unavailable);
        }

        foreach (var envelopeKey in new[] { "happier", "happierMedia" })
        {
            if (metaObj[envelopeKey] is not JObject envelope ||
                !string.Equals(envelope["kind"]?.Value<string>(), "session_media.v1", StringComparison.Ordinal) ||
                envelope["payload"] is not JObject payload)
            {
                continue;
            }

            if (payload["media"] is JArray mediaArr)
            {
                foreach (var item in mediaArr.OfType<JObject>())
                {
                    var normalizedPath = NormalizeSessionAttachmentUploadPath(
                        item["path"]?.Value<string>(),
                        customWorkspaceRelativeDir);
                    if (normalizedPath is null || !seenPaths.Add(normalizedPath))
                    {
                        continue;
                    }

                    var mimeType = item["mimeType"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(mimeType))
                    {
                        mimeType = GuessMimeTypeFromPath(normalizedPath);
                    }

                    var name = item["name"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        name = Path.GetFileName(normalizedPath);
                    }

                    var sizeBytes = item["sizeBytes"]?.Value<long?>() ?? 0;
                    var sha = item["sha256"]?.Value<string>()?.Trim();
                    var category = item["category"]?.Value<string>()?.Trim();
                    var role = item["role"]?.Value<string>()?.Trim();
                    var description = item["description"]?.Value<string>()?.Trim();
                    var width = item["width"]?.Value<int?>();
                    var height = item["height"]?.Value<int?>();

                    media.Add(new HappierAttachmentDto
                    {
                        Name = name,
                        Path = normalizedPath,
                        MimeType = mimeType,
                        SizeBytes = Math.Max(0, sizeBytes),
                        Sha256 = string.IsNullOrWhiteSpace(sha) ? null : sha,
                        IsImage = IsPreviewableImageMimeType(mimeType),
                        Category = string.IsNullOrWhiteSpace(category) ? null : category,
                        Role = string.IsNullOrWhiteSpace(role) ? null : role,
                        Description = string.IsNullOrWhiteSpace(description) ? null : description,
                        Width = width is > 0 ? width : null,
                        Height = height is > 0 ? height : null
                    });
                }
            }

            if (payload["unavailable"] is JArray unavailableArr)
            {
                foreach (var item in unavailableArr.OfType<JObject>())
                {
                    var id = item["id"]?.Value<string>()?.Trim();
                    var code = item["code"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(id) ||
                        string.IsNullOrWhiteSpace(code) ||
                        !seenUnavailableIds.Add(id))
                    {
                        continue;
                    }

                    var category = item["category"]?.Value<string>()?.Trim();
                    unavailable.Add(new HappierUnavailableMediaDto
                    {
                        Id = id,
                        Category = string.IsNullOrWhiteSpace(category) ? "generated" : category,
                        Code = code
                    });
                }
            }
        }

        return (media, unavailable);
    }

    public static (string CleanText, List<HappierAttachmentDto> Attachments) ExtractUserMessageAndAttachments(
        JObject msgObj,
        string? customWorkspaceRelativeDir = null)
    {
        var rawText = HappierTranscriptExtractor.ExtractUserMessageText(msgObj["content"]);
        var attachments = new List<HappierAttachmentDto>();
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);

        var (sessionMedia, _) = ExtractSessionMediaAttachments(msgObj, customWorkspaceRelativeDir);
        foreach (var mediaItem in sessionMedia)
        {
            if (seenPaths.Add(mediaItem.Path))
            {
                attachments.Add(mediaItem);
            }
        }

        JObject? attachmentsEnvelope = null;
        if (msgObj["meta"]?["happier"] is JObject primaryMeta &&
            string.Equals(primaryMeta["kind"]?.Value<string>(), "attachments.v1", StringComparison.Ordinal))
        {
            attachmentsEnvelope = primaryMeta;
        }
        else if (msgObj["meta"]?["happierAttachments"] is JObject secondaryMeta &&
                 string.Equals(secondaryMeta["kind"]?.Value<string>(), "attachments.v1", StringComparison.Ordinal))
        {
            attachmentsEnvelope = secondaryMeta;
        }

        if (attachmentsEnvelope?["payload"]?["attachments"] is JArray metaAttachments)
        {
            foreach (var entry in metaAttachments.OfType<JObject>())
            {
                var normalizedPath = NormalizeSessionAttachmentUploadPath(
                    entry["path"]?.Value<string>(),
                    customWorkspaceRelativeDir);
                if (normalizedPath is null || !seenPaths.Add(normalizedPath))
                {
                    continue;
                }

                var mimeType = entry["mimeType"]?.Value<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(mimeType))
                {
                    mimeType = GuessMimeTypeFromPath(normalizedPath);
                }

                var kind = entry["kind"]?.Value<string>()?.Trim();
                var isImage = IsPreviewableImageMimeType(mimeType) ||
                              (string.Equals(kind, "image", StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(mimeType, "image/svg+xml", StringComparison.OrdinalIgnoreCase));

                var name = entry["name"]?.Value<string>()?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = Path.GetFileName(normalizedPath);
                }

                var sizeBytes = entry["sizeBytes"]?.Value<long?>() ?? 0;
                var sha = entry["sha256"]?.Value<string>()?.Trim();

                attachments.Add(new HappierAttachmentDto
                {
                    Name = name,
                    Path = normalizedPath,
                    MimeType = mimeType,
                    SizeBytes = Math.Max(0, sizeBytes),
                    Sha256 = string.IsNullOrWhiteSpace(sha) ? null : sha,
                    IsImage = isImage
                });
            }
        }

        var cleanText = rawText;
        if (!string.IsNullOrWhiteSpace(rawText))
        {
            var match = TrailingAttachmentsBlockRegex().Match(rawText);
            if (match.Success)
            {
                var body = match.Groups["body"].Value;
                foreach (var rawLine in body.Split('\n'))
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line))
                    {
                        continue;
                    }

                    var lineMatch = AttachmentBulletLineRegex().Match(line);
                    if (!lineMatch.Success)
                    {
                        continue;
                    }

                    var normalizedPath = NormalizeSessionAttachmentUploadPath(
                        lineMatch.Groups["path"].Value,
                        customWorkspaceRelativeDir);
                    if (normalizedPath is null || !seenPaths.Add(normalizedPath))
                    {
                        continue;
                    }

                    var mimeType = lineMatch.Groups["mime"].Success
                        ? lineMatch.Groups["mime"].Value.Trim()
                        : GuessMimeTypeFromPath(normalizedPath);
                    var name = lineMatch.Groups["name"].Success
                        ? lineMatch.Groups["name"].Value.Trim()
                        : Path.GetFileName(normalizedPath);
                    var sizeBytes = lineMatch.Groups["size"].Success &&
                                    long.TryParse(lineMatch.Groups["size"].Value, out var parsedSize)
                        ? parsedSize
                        : 0;

                    attachments.Add(new HappierAttachmentDto
                    {
                        Name = name,
                        Path = normalizedPath,
                        MimeType = mimeType,
                        SizeBytes = Math.Max(0, sizeBytes),
                        IsImage = IsPreviewableImageMimeType(mimeType)
                    });
                }

                cleanText = rawText[..match.Index].Trim();
            }
        }

        return (cleanText, attachments);
    }

    internal async Task<HappierUploadAttachmentResponse> UploadSessionAttachmentAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string? rawFileName,
        byte[] fileBytes,
        string? messageLocalId,
        CancellationToken ct)
    {
        if (fileBytes.Length == 0)
        {
            throw new HappierApiException("Attachment file cannot be empty.", "empty_attachment", 400);
        }

        var accountPrefs = await pinSettingsService.FetchSessionListPreferencesAsync(cfg, ct);
        var effectiveMaxBytes = Math.Clamp(accountPrefs.AttachmentMaxFileBytes, 1024L, MaxAllowedAttachmentSizeBytes);
        if (fileBytes.Length > effectiveMaxBytes)
        {
            throw new HappierApiException(
                $"Image exceeds the {FormatByteLimit(effectiveMaxBytes)} upload limit.",
                "attachment_too_large",
                413);
        }

        if (!TryDetectSupportedImageMimeType(fileBytes, out var detectedMimeType, out var defaultExtension))
        {
            throw new HappierApiException(
                "Only PNG, JPEG, WebP, and GIF images are supported.",
                "unsupported_image_type",
                400);
        }

        var cleanFileName = SanitizeAttachmentFileName(rawFileName, defaultExtension);
        var cleanLocalId = NormalizeOrCreateMessageLocalId(messageLocalId);

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var sessionEnc = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        var effectiveUploadLocation = string.IsNullOrWhiteSpace(cachedMeta.Path)
            ? "os_temp"
            : accountPrefs.AttachmentUploadLocation;

        var initPayload = new JObject
        {
            ["t"] = "session_attachment_upload_v1",
            ["messageLocalId"] = cleanLocalId,
            ["fileName"] = cleanFileName,
            ["sizeBytes"] = fileBytes.Length,
            ["uploadLocation"] = effectiveUploadLocation,
            ["workspaceRelativeDir"] = accountPrefs.AttachmentWorkspaceRelativeDir,
            ["vcsIgnoreStrategy"] = accountPrefs.AttachmentVcsIgnoreStrategy,
            ["vcsIgnoreWritesEnabled"] = accountPrefs.AttachmentVcsIgnoreWritesEnabled
        };
        if (!string.IsNullOrWhiteSpace(cachedMeta.Path))
        {
            initPayload["workspaceRootPath"] = cachedMeta.Path;
        }

        var localSha256 = Convert.ToHexStringLower(SHA256.HashData(fileBytes));
        BulkUploadExecutionResult? uploadResult = null;
        var transport = "session";

        if (rawSession.Active)
        {
            uploadResult = await TryExecuteBulkUploadOnTargetAsync(
                cfg,
                scopePrefix: cleanSessionId,
                socketSessionId: cleanSessionId,
                encCtx: sessionEnc,
                initPayload: initPayload,
                fileBytes: fileBytes,
                ct: ct);
        }

        if ((uploadResult is null || !uploadResult.TargetAvailable) &&
            !string.IsNullOrWhiteSpace(cachedMeta.MachineId) &&
            (!string.IsNullOrWhiteSpace(cachedMeta.Path) ||
             string.Equals(effectiveUploadLocation, "os_temp", StringComparison.Ordinal)))
        {
            if (rawSession.Active && uploadResult is not null && !uploadResult.TargetAvailable)
            {
                logger.LogWarning(
                    "Session bulk upload target {SessionId} unavailable ({Reason}); falling back to machine daemon {MachineId}.",
                    cleanSessionId,
                    uploadResult.ErrorEnvelope?.ErrorCode ?? uploadResult.ErrorEnvelope?.Error ?? "unavailable",
                    cachedMeta.MachineId);
            }

            var machines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
            var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, cachedMeta.MachineId, StringComparison.Ordinal));
            var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, targetMachine?.DataEncryptionKey);

            transport = "machine";
            uploadResult = await TryExecuteBulkUploadOnTargetAsync(
                cfg,
                scopePrefix: cachedMeta.MachineId,
                socketSessionId: null,
                encCtx: machineEnc,
                initPayload: initPayload,
                fileBytes: fileBytes,
                ct: ct);
        }

        if (uploadResult is null || !uploadResult.TargetAvailable)
        {
            throw new HappierApiException(
                "Target session and machine daemon are currently offline; wake the machine first to upload images.",
                "attachment_target_offline",
                409);
        }

        if (string.IsNullOrWhiteSpace(uploadResult.Path))
        {
            var errMsg = uploadResult.ErrorEnvelope?.Error ?? "Failed to upload image attachment to Happier daemon.";
            throw new HappierApiException(errMsg, "attachment_upload_failed", 502);
        }

        var normalizedPath = NormalizeSessionAttachmentUploadPath(
                                 uploadResult.Path,
                                 accountPrefs.AttachmentWorkspaceRelativeDir)
                             ?? throw new HappierApiException(
                                 "Upstream daemon returned an invalid attachment upload path.",
                                 "invalid_uploaded_path",
                                 502);

        var reportedSha = uploadResult.Sha256?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(reportedSha) && !string.Equals(reportedSha, localSha256, StringComparison.Ordinal))
        {
            throw new HappierApiException(
                "Uploaded attachment SHA-256 checksum mismatch.",
                "attachment_checksum_mismatch",
                502);
        }

        return new HappierUploadAttachmentResponse
        {
            Ok = true,
            MessageLocalId = cleanLocalId,
            Transport = transport,
            Attachment = new HappierAttachmentDto
            {
                Name = cleanFileName,
                Path = normalizedPath,
                MimeType = detectedMimeType,
                SizeBytes = uploadResult.SizeBytes > 0 ? uploadResult.SizeBytes : fileBytes.Length,
                Sha256 = localSha256,
                IsImage = true
            }
        };
    }

    internal async Task<DownloadedSessionAttachment> DownloadSessionAttachmentAsync(
        ResolvedHappierConfig cfg,
        string cleanSessionId,
        string? rawPath,
        CancellationToken ct)
    {
        var accountPrefs = pinSettingsService.GetCachedSessionListPreferences();
        var normalizedPath = NormalizeSessionAttachmentUploadPath(rawPath, accountPrefs.AttachmentWorkspaceRelativeDir);
        if (normalizedPath is null &&
            !string.IsNullOrWhiteSpace(rawPath) &&
            !rawPath.Contains("..", StringComparison.Ordinal) &&
            !rawPath.Contains('\0') &&
            !UrlSchemePrefixRegex().IsMatch(rawPath.Trim()))
        {
            accountPrefs = await pinSettingsService.FetchSessionListPreferencesAsync(cfg, ct);
            normalizedPath = NormalizeSessionAttachmentUploadPath(rawPath, accountPrefs.AttachmentWorkspaceRelativeDir);
        }

        if (normalizedPath is null)
        {
            throw new HappierApiException(
                "Invalid or disallowed attachment path.",
                "invalid_attachment_path",
                400);
        }

        var effectiveDownloadMaxBytes = Math.Clamp(
            Math.Max(accountPrefs.AttachmentMaxFileBytes, DefaultMaxAttachmentSizeBytes),
            DefaultMaxAttachmentSizeBytes,
            MaxAllowedAttachmentSizeBytes);

        var rawSession = await relayHttp.FetchSingleSessionAsync(cfg, cleanSessionId, ct);
        var cachedMeta = metadataService.GetOrDecryptSessionMetadata(cfg, rawSession);
        var sessionEnc = metadataService.GetOrResolveSessionEncryptionContext(cfg.Credentials!, rawSession);

        BulkDownloadExecutionResult? downloadResult = null;
        if (rawSession.Active)
        {
            downloadResult = await TryExecuteBulkDownloadOnTargetAsync(
                cfg,
                scopePrefix: cleanSessionId,
                socketSessionId: cleanSessionId,
                encCtx: sessionEnc,
                targetPath: normalizedPath,
                maxDownloadBytes: effectiveDownloadMaxBytes,
                ct: ct);
        }

        if ((downloadResult is null || !downloadResult.TargetAvailable) &&
            !string.IsNullOrWhiteSpace(cachedMeta.MachineId))
        {
            var machineTargetPath = normalizedPath.StartsWith('/')
                ? normalizedPath
                : !string.IsNullOrWhiteSpace(cachedMeta.Path)
                    ? $"{cachedMeta.Path.TrimEnd('/')}/{normalizedPath}"
                    : null;

            if (!string.IsNullOrWhiteSpace(machineTargetPath))
            {
                var machines = await relayHttp.FetchRawMachinesAsync(cfg, ct);
                var targetMachine = machines.FirstOrDefault(m => string.Equals(m.Id, cachedMeta.MachineId, StringComparison.Ordinal));
                var machineEnc = HappierCrypto.ResolveMachineEncryptionContext(cfg.Credentials!, targetMachine?.DataEncryptionKey);

                downloadResult = await TryExecuteBulkDownloadOnTargetAsync(
                    cfg,
                    scopePrefix: cachedMeta.MachineId,
                    socketSessionId: null,
                    encCtx: machineEnc,
                    targetPath: machineTargetPath,
                    maxDownloadBytes: effectiveDownloadMaxBytes,
                    ct: ct);
            }
        }

        if (downloadResult is null || !downloadResult.TargetAvailable)
        {
            throw new HappierApiException(
                "Session and machine daemon are offline; attachment preview is temporarily unavailable.",
                "attachment_target_offline",
                409);
        }

        if (downloadResult.Content is null || downloadResult.Content.Length == 0)
        {
            var errMsg = downloadResult.ErrorEnvelope?.Error ?? "Attachment file could not be downloaded.";
            throw new HappierApiException(errMsg, "attachment_download_failed", 404);
        }

        var rawFileName = downloadResult.FileName ?? Path.GetFileName(normalizedPath);
        string mimeType;
        string fileName;
        if (TryDetectSupportedImageMimeType(downloadResult.Content, out var detectedImageMime, out var defaultImageExt))
        {
            mimeType = detectedImageMime;
            fileName = SanitizeAttachmentFileName(rawFileName, defaultImageExt);
        }
        else
        {
            fileName = SanitizeDownloadFileName(rawFileName);
            mimeType = ResolveSafeDownloadMimeType(fileName);
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(downloadResult.Content));

        return new DownloadedSessionAttachment(
            Content: downloadResult.Content,
            MimeType: mimeType,
            FileName: fileName,
            Sha256: sha256);
    }

    private async Task<BulkUploadExecutionResult> TryExecuteBulkUploadOnTargetAsync(
        ResolvedHappierConfig cfg,
        string scopePrefix,
        string? socketSessionId,
        HappierEncryptionContext encCtx,
        JObject initPayload,
        byte[] fileBytes,
        CancellationToken ct)
    {
        try
        {
            return await socketRpcClient.ExecuteRpcSessionAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                sessionId: socketSessionId,
                sessionWork: async callRpc =>
                {
                    var initAck = await callRpc(
                        $"{scopePrefix}:daemon.bulkTransfer.upload.init",
                        EncodeRpcObject(encCtx, initPayload),
                        timeoutMs: 12_000);

                    if (!initAck.Ok)
                    {
                        return new BulkUploadExecutionResult(
                            TargetAvailable: !HappierValueParsing.IsTargetUnavailableForFallback(initAck),
                            ErrorEnvelope: initAck,
                            Path: null,
                            SizeBytes: 0,
                            Sha256: null);
                    }

                    var initObj = DecodeRpcObject(encCtx, initAck.Result);
                    if (initObj?["success"]?.Value<bool>() != true)
                    {
                        var initErr = initObj?["error"]?.Value<string>() ?? "Daemon rejected attachment upload init.";
                        throw new HappierApiException(initErr, "attachment_upload_init_failed", 502);
                    }

                    var uploadId = initObj["uploadId"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(uploadId))
                    {
                        throw new HappierApiException("Daemon returned an empty uploadId.", "attachment_upload_init_failed", 502);
                    }

                    var chunkSize = Math.Clamp(
                        initObj["chunkSizeBytes"]?.Value<int?>() ?? DefaultTransferChunkSizeBytes,
                        512,
                        1024 * 1024);

                    var recipientPubB64 = initObj["recipientPublicKeyBase64"]?.Value<string>()?.Trim();
                    var useChunkEnvelopeEncryption = false;
                    if (!string.IsNullOrWhiteSpace(recipientPubB64))
                    {
                        var recipientPublicKey = Convert.FromBase64String(recipientPubB64);
                        if (recipientPublicKey.Length != 32)
                        {
                            throw new HappierApiException(
                                "Daemon returned an invalid transfer recipient public key.",
                                "invalid_transfer_public_key",
                                502);
                        }

                        useChunkEnvelopeEncryption = true;
                    }

                    try
                    {
                        var chunkIndex = 0;
                        for (var offset = 0; offset < fileBytes.Length; offset += chunkSize, chunkIndex++)
                        {
                            var count = Math.Min(chunkSize, fileBytes.Length - offset);
                            var chunkSpan = fileBytes.AsSpan(offset, count);

                            var chunkReq = new JObject
                            {
                                ["uploadId"] = uploadId,
                                ["index"] = chunkIndex
                            };

                            if (useChunkEnvelopeEncryption && !string.IsNullOrWhiteSpace(recipientPubB64))
                            {
                                var encryptedChunk = HappierCrypto.CreateEncryptedTransferChunkEnvelope(
                                    transferId: uploadId,
                                    sequence: chunkIndex,
                                    payload: chunkSpan,
                                    recipientPublicKeyBase64: recipientPubB64);
                                chunkReq["payloadBase64"] = encryptedChunk.PayloadBase64;
                                chunkReq["encryptedDataKeyEnvelopeBase64"] = encryptedChunk.EncryptedDataKeyEnvelopeBase64;
                            }
                            else
                            {
                                chunkReq["contentBase64"] = Convert.ToBase64String(chunkSpan);
                            }

                            var chunkAck = await callRpc(
                                $"{scopePrefix}:daemon.bulkTransfer.upload.chunk",
                                EncodeRpcObject(encCtx, chunkReq),
                                timeoutMs: 25_000);

                            if (!chunkAck.Ok)
                            {
                                throw new HappierApiException(
                                    chunkAck.Error ?? "Failed to upload attachment chunk.",
                                    "attachment_upload_chunk_failed",
                                    502);
                            }

                            var chunkObj = DecodeRpcObject(encCtx, chunkAck.Result);
                            if (chunkObj?["success"]?.Value<bool>() != true)
                            {
                                throw new HappierApiException(
                                    chunkObj?["error"]?.Value<string>() ?? "Daemon rejected attachment chunk.",
                                    "attachment_upload_chunk_failed",
                                    502);
                            }
                        }

                        var finalizeAck = await callRpc(
                            $"{scopePrefix}:daemon.bulkTransfer.upload.finalize",
                            EncodeRpcObject(encCtx, new JObject { ["uploadId"] = uploadId }),
                            timeoutMs: 20_000);

                        if (!finalizeAck.Ok)
                        {
                            throw new HappierApiException(
                                finalizeAck.Error ?? "Failed to finalize attachment upload.",
                                "attachment_upload_finalize_failed",
                                502);
                        }

                        var finalizeObj = DecodeRpcObject(encCtx, finalizeAck.Result);
                        if (finalizeObj?["success"]?.Value<bool>() != true)
                        {
                            throw new HappierApiException(
                                finalizeObj?["error"]?.Value<string>() ?? "Daemon failed to finalize attachment upload.",
                                "attachment_upload_finalize_failed",
                                502);
                        }

                        return new BulkUploadExecutionResult(
                            TargetAvailable: true,
                            ErrorEnvelope: null,
                            Path: finalizeObj["path"]?.Value<string>(),
                            SizeBytes: finalizeObj["sizeBytes"]?.Value<long?>() ?? fileBytes.Length,
                            Sha256: finalizeObj["sha256"]?.Value<string>());
                    }
                    catch
                    {
                        try
                        {
                            await callRpc(
                                $"{scopePrefix}:daemon.bulkTransfer.upload.abort",
                                EncodeRpcObject(encCtx, new JObject { ["uploadId"] = uploadId }),
                                timeoutMs: 4_000);
                        }
                        catch (Exception abortEx)
                        {
                            logger.LogDebug(abortEx, "Ignored bulk upload abort error for {UploadId}.", uploadId);
                        }

                        throw;
                    }
                },
                cancellationToken: ct);
        }
        catch (HappierApiException ex) when (ex.Code is "socket_closed" or "socket_disconnected")
        {
            logger.LogWarning(ex, "Bulk upload socket target {ScopePrefix} disconnected; allowing fallback.", scopePrefix);
            return new BulkUploadExecutionResult(
                TargetAvailable: false,
                ErrorEnvelope: new HappierRpcEnvelope { Ok = false, Error = ex.Message, ErrorCode = ex.Code },
                Path: null,
                SizeBytes: 0,
                Sha256: null);
        }
        catch (Exception ex) when ((ex is TaskCanceledException or TimeoutException or WebSocketException or HttpRequestException) &&
                                   !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Bulk upload socket target {ScopePrefix} timed out or failed transiently; allowing fallback.", scopePrefix);
            return new BulkUploadExecutionResult(
                TargetAvailable: false,
                ErrorEnvelope: new HappierRpcEnvelope { Ok = false, Error = ex.Message, ErrorCode = "RPC_TIMEOUT" },
                Path: null,
                SizeBytes: 0,
                Sha256: null);
        }
    }

    private async Task<BulkDownloadExecutionResult> TryExecuteBulkDownloadOnTargetAsync(
        ResolvedHappierConfig cfg,
        string scopePrefix,
        string? socketSessionId,
        HappierEncryptionContext encCtx,
        string targetPath,
        long maxDownloadBytes,
        CancellationToken ct)
    {
        var recipientSeed = RandomNumberGenerator.GetBytes(32);
        var recipientPublicKeyBase64 = Convert.ToBase64String(HappierCrypto.DeriveBoxPublicKeyFromSeed(recipientSeed));

        var initPayload = new JObject
        {
            ["t"] = "session_file_download_v1",
            ["path"] = targetPath,
            ["recipientPublicKeyBase64"] = recipientPublicKeyBase64
        };

        try
        {
            return await socketRpcClient.ExecuteRpcSessionAsync(
                serverUrl: cfg.ServerUrl,
                token: cfg.Credentials!.Token,
                sessionId: socketSessionId,
                sessionWork: async callRpc =>
                {
                    var initAck = await callRpc(
                        $"{scopePrefix}:daemon.bulkTransfer.download.init",
                        EncodeRpcObject(encCtx, initPayload),
                        timeoutMs: 12_000);

                    if (!initAck.Ok)
                    {
                        return new BulkDownloadExecutionResult(
                            TargetAvailable: !HappierValueParsing.IsTargetUnavailableForFallback(initAck),
                            ErrorEnvelope: initAck,
                            Content: null,
                            FileName: null);
                    }

                    var initObj = DecodeRpcObject(encCtx, initAck.Result);
                    if (initObj?["success"]?.Value<bool>() != true)
                    {
                        var initErr = initObj?["error"]?.Value<string>() ?? "Attachment file not found.";
                        return new BulkDownloadExecutionResult(
                            TargetAvailable: true,
                            ErrorEnvelope: new HappierRpcEnvelope { Ok = false, Error = initErr },
                            Content: null,
                            FileName: null);
                    }

                    var downloadId = initObj["downloadId"]?.Value<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(downloadId))
                    {
                        throw new HappierApiException("Daemon returned an empty downloadId.", "attachment_download_failed", 502);
                    }

                    var totalSize = initObj["sizeBytes"]?.Value<long?>() ?? 0;
                    if (totalSize > maxDownloadBytes)
                    {
                        throw new HappierApiException(
                            $"Attachment exceeds the {FormatByteLimit(maxDownloadBytes)} download limit.",
                            "attachment_too_large",
                            413);
                    }

                    var fileName = initObj["name"]?.Value<string>()?.Trim();
                    using var ms = new MemoryStream(totalSize > 0 ? (int)totalSize : 16_384);

                    try
                    {
                        for (var chunkIndex = 0; chunkIndex < 2048; chunkIndex++)
                        {
                            var chunkAck = await callRpc(
                                $"{scopePrefix}:daemon.bulkTransfer.download.chunk",
                                EncodeRpcObject(encCtx, new JObject
                                {
                                    ["downloadId"] = downloadId,
                                    ["index"] = chunkIndex
                                }),
                                timeoutMs: 20_000);

                            if (!chunkAck.Ok)
                            {
                                throw new HappierApiException(
                                    chunkAck.Error ?? "Failed to read attachment chunk.",
                                    "attachment_download_failed",
                                    502);
                            }

                            var chunkObj = DecodeRpcObject(encCtx, chunkAck.Result);
                            if (chunkObj?["success"]?.Value<bool>() != true)
                            {
                                throw new HappierApiException(
                                    chunkObj?["error"]?.Value<string>() ?? "Daemon failed to read attachment chunk.",
                                    "attachment_download_failed",
                                    502);
                            }

                            byte[] chunkBytes;
                            var payloadB64 = chunkObj["payloadBase64"]?.Value<string>();
                            var envelopeB64 = chunkObj["encryptedDataKeyEnvelopeBase64"]?.Value<string>();
                            if (!string.IsNullOrWhiteSpace(payloadB64) && !string.IsNullOrWhiteSpace(envelopeB64))
                            {
                                chunkBytes = HappierCrypto.DecryptEncryptedTransferChunkEnvelope(
                                    transferId: downloadId,
                                    sequence: chunkIndex,
                                    payloadBase64: payloadB64,
                                    encryptedDataKeyEnvelopeBase64: envelopeB64,
                                    recipientSecretKeyOrSeed: recipientSeed);
                            }
                            else if (chunkObj["contentBase64"]?.Value<string>() is { Length: > 0 } plainB64)
                            {
                                chunkBytes = Convert.FromBase64String(plainB64);
                            }
                            else
                            {
                                chunkBytes = [];
                            }

                            if (ms.Length + chunkBytes.Length > maxDownloadBytes)
                            {
                                throw new HappierApiException(
                                    $"Attachment exceeds the {FormatByteLimit(maxDownloadBytes)} download limit.",
                                    "attachment_too_large",
                                    413);
                            }

                            ms.Write(chunkBytes, 0, chunkBytes.Length);

                            var isLast = chunkObj["isLast"]?.Value<bool>() ?? (totalSize > 0 && ms.Length >= totalSize);
                            if (isLast)
                            {
                                break;
                            }
                        }

                        await callRpc(
                            $"{scopePrefix}:daemon.bulkTransfer.download.finalize",
                            EncodeRpcObject(encCtx, new JObject { ["downloadId"] = downloadId }),
                            timeoutMs: 8_000);

                        return new BulkDownloadExecutionResult(
                            TargetAvailable: true,
                            ErrorEnvelope: null,
                            Content: ms.ToArray(),
                            FileName: fileName);
                    }
                    catch
                    {
                        try
                        {
                            await callRpc(
                                $"{scopePrefix}:daemon.bulkTransfer.download.abort",
                                EncodeRpcObject(encCtx, new JObject { ["downloadId"] = downloadId }),
                                timeoutMs: 4_000);
                        }
                        catch (Exception abortEx)
                        {
                            logger.LogDebug(abortEx, "Ignored bulk download abort error for {DownloadId}.", downloadId);
                        }

                        throw;
                    }
                },
                cancellationToken: ct);
        }
        catch (HappierApiException ex) when (ex.Code is "socket_closed" or "socket_disconnected")
        {
            logger.LogWarning(ex, "Bulk download socket target {ScopePrefix} disconnected; allowing fallback.", scopePrefix);
            return new BulkDownloadExecutionResult(
                TargetAvailable: false,
                ErrorEnvelope: new HappierRpcEnvelope { Ok = false, Error = ex.Message, ErrorCode = ex.Code },
                Content: null,
                FileName: null);
        }
        catch (Exception ex) when ((ex is TaskCanceledException or TimeoutException or WebSocketException or HttpRequestException) &&
                                   !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Bulk download socket target {ScopePrefix} timed out or failed transiently; allowing fallback.", scopePrefix);
            return new BulkDownloadExecutionResult(
                TargetAvailable: false,
                ErrorEnvelope: new HappierRpcEnvelope { Ok = false, Error = ex.Message, ErrorCode = "RPC_TIMEOUT" },
                Content: null,
                FileName: null);
        }
    }

    private static JToken EncodeRpcObject(HappierEncryptionContext encCtx, JObject obj)
    {
        return encCtx.Variant == HappierEncryptionVariant.Plain
            ? obj
            : new JValue(HappierCrypto.EncryptToBase64(encCtx, obj));
    }

    private static JObject? DecodeRpcObject(HappierEncryptionContext encCtx, string? rawResult)
    {
        if (string.IsNullOrWhiteSpace(rawResult))
        {
            return null;
        }

        var token = encCtx.Variant == HappierEncryptionVariant.Plain
            ? HappierValueParsing.ParseLooseJson(rawResult)
            : HappierCrypto.DecryptFromBase64(encCtx, rawResult) ?? HappierValueParsing.ParseLooseJson(rawResult);
        return token as JObject;
    }

    private static string FormatByteLimit(long bytes)
    {
        if (bytes >= 1024L * 1024L)
        {
            var mb = bytes / (1024.0 * 1024.0);
            return mb % 1 == 0 ? $"{(long)mb} MB" : $"{mb:0.#} MB";
        }

        if (bytes >= 1024L)
        {
            return $"{bytes / 1024L} KB";
        }

        return $"{bytes} B";
    }

    private static string GuessMimeTypeFromPath(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => ResolveSafeDownloadMimeType(path)
        };
    }
}
