using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Aiursoft.LightHappier.Services.Happier;

internal sealed record ResolvedHappierConfig(
    string ServerUrl,
    HappierCredentials? Credentials,
    string DefaultMachineId,
    string DefaultDirectory,
    string DefaultBackend,
    string DefaultPermissionMode);

internal sealed record CachedSessionMetadata(
    string Title,
    string Path,
    string Host,
    string MachineId,
    string Backend,
    string PermissionMode,
    JObject? BackendTarget,
    bool IsSystemSession,
    string? CurrentModelId,
    bool ModelPendingSync,
    string? OverrideState,
    string? OverrideModelId,
    long OverrideUpdatedAt,
    IReadOnlyList<HappierModelOptionDto> AvailableModels,
    string? VendorResumeId = null,
    JObject? AgentRuntimeDescriptorV1 = null,
    long PermissionModeUpdatedAt = 0,
    string? AgentModeId = null,
    long AgentModeUpdatedAt = 0,
    string? TranscriptStorage = null,
    IReadOnlyList<HappierConfigOptionDto>? ConfigOptions = null,
    IReadOnlyList<HappierSessionModeOptionDto>? AvailableSessionModes = null,
    bool SessionModePendingSync = false);

internal sealed record ParsedModelsState(
    string CurrentModelId,
    long UpdatedAt,
    List<HappierModelOptionDto> AvailableModels,
    JArray RawAvailableModels);

internal sealed record CachedPendingRequestsSnapshot(
    IReadOnlyList<HappierPendingRequestDto> Requests,
    bool SupportsStructuredAnswersV1,
    HappierSteerCapabilitiesDto? SteerCapabilities = null,
    bool ParsedAgentState = false);

internal sealed record RawPendingMessageRow(
    string LocalId,
    string? MessageRole,
    JObject? Content,
    string? RequestedActionKind,
    string Status,
    string? DeliveryState,
    string? DeliveryBlockedReason,
    string? DeliveryStatus,
    int Position,
    long CreatedAt,
    long UpdatedAt);

internal sealed record RawSessionRow(
    string Id,
    int Seq,
    long CreatedAt,
    long UpdatedAt,
    long? MeaningfulActivityAt,
    bool Active,
    long ActiveAt,
    long? ArchivedAt,
    bool Thinking,
    int? LastViewedSessionSeq,
    long? UnreadSince,
    string? LatestTurnStatus,
    long? LatestTurnStatusObservedAt,
    int? LatestReadyEventSeq,
    bool HasRuntimeIssue,
    string? RuntimeActivityState,
    int? RuntimeActivityActiveCount,
    int PendingCount,
    int PendingBlockedCount,
    int PendingPermissionRequestCount,
    int PendingUserActionRequestCount,
    string? EncryptionMode,
    string? DataEncryptionKey,
    int MetadataVersion,
    string? Metadata,
    bool HasProjectedPendingCounts = false,
    int AgentStateVersion = 0,
    string? AgentState = null);

internal sealed record RawTranscriptRow(
    string Id,
    int Seq,
    string? LocalId,
    long CreatedAt,
    JObject? Content);

internal sealed record RawMachineRow(
    string Id,
    bool Active,
    long ActiveAt,
    long? RevokedAt,
    string? ReplacedByMachineId,
    string? DataEncryptionKey,
    string? Metadata);

internal sealed record RawPinEntry(
    string SessionId,
    string? SortKey,
    long PinnedAt);

internal static class HappierValueParsing
{
    public static JToken? ParseLooseJson(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            using var stringReader = new StringReader(raw);
            using var reader = new JsonTextReader(stringReader);
            reader.DateParseHandling = DateParseHandling.None;
            return JToken.Load(reader);
        }
        catch
        {
            return null;
        }
    }

    public static string RequireSessionId(string? sessionId)
    {
        var clean = sessionId?.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 128)
        {
            throw new HappierApiException("Invalid session ID.", "invalid_session_id", 400);
        }

        return clean;
    }

    public static string RequireRequestId(string? requestId)
    {
        var clean = requestId?.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 512)
        {
            throw new HappierApiException("Invalid request ID.", "invalid_request_id", 400);
        }

        return clean;
    }

    public static string RequireLocalId(string? localId)
    {
        var clean = localId?.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 256)
        {
            throw new HappierApiException("Invalid pending message localId.", "invalid_local_id", 400);
        }

        return clean;
    }

    public static bool IsNonSteerablePromptPayload(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        if (string.Equals(trimmed, "/clear", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(trimmed, "/compact", StringComparison.Ordinal))
        {
            return true;
        }

        return trimmed.StartsWith("/compact", StringComparison.Ordinal) &&
               trimmed.Length > "/compact".Length &&
               char.IsWhiteSpace(trimmed["/compact".Length]);
    }

    public static bool IsMethodUnavailable(HappierRpcEnvelope ack)
    {
        if (string.Equals(ack.ErrorCode, "RPC_METHOD_NOT_FOUND", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ack.ErrorCode, "RPC_METHOD_NOT_AVAILABLE", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ack.Error is not null &&
               (ack.Error.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("not available", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsTargetUnavailableForFallback(HappierRpcEnvelope ack)
    {
        if (IsMethodUnavailable(ack))
        {
            return true;
        }

        if (string.Equals(ack.ErrorCode, "RPC_TIMEOUT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ack.ErrorCode, "TARGET_OFFLINE", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ack.ErrorCode, "TARGET_NOT_CONNECTED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ack.ErrorCode, "SESSION_OFFLINE", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ack.Error is not null &&
               (ack.Error.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("not connected", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("offline", StringComparison.OrdinalIgnoreCase) ||
                ack.Error.Contains("disconnected", StringComparison.OrdinalIgnoreCase));
    }

    public static string FirstNonBlank(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return string.Empty;
    }

    public static string GetPathTail(string path)
    {
        var trimmed = path.Trim().TrimEnd('/', '\\');
        if (string.IsNullOrEmpty(trimmed))
        {
            return "/";
        }

        var idx = trimmed.LastIndexOfAny(['/', '\\']);
        return idx >= 0 && idx < trimmed.Length - 1 ? trimmed[(idx + 1)..] : trimmed;
    }

    public static string ShortId(string id)
    {
        return id.Length <= 8 ? id : id[..8];
    }

    public static int ConvertToInt(object? value)
    {
        return value switch
        {
            int i => i,
            long l => (int)l,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }

    public static long ConvertToLong(object? value)
    {
        return value switch
        {
            long l => l,
            int i => i,
            string s when long.TryParse(s, out var parsed) => parsed,
            _ => 0
        };
    }
}
