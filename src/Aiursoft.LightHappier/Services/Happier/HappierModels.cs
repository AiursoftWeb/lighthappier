using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Newtonsoft.Json;

namespace Aiursoft.LightHappier.Services.Happier;

public sealed class HappierStatusResponse
{
    [JsonProperty("configured")]
    public bool Configured { get; init; }

    [JsonProperty("serverUrl")]
    public string ServerUrl { get; init; } = string.Empty;

    [JsonProperty("encryptionVariant")]
    public string EncryptionVariant { get; init; } = "unconfigured";

    [JsonProperty("defaultDirectory")]
    public string DefaultDirectory { get; init; } = "/home/anduin";

    [JsonProperty("defaultBackend")]
    public string DefaultBackend { get; init; } = "agy";

    [JsonProperty("defaultPermissionMode")]
    public string DefaultPermissionMode { get; init; } = "yolo";
}

public sealed class HappierSessionListResponse
{
    [JsonProperty("configured")]
    public bool Configured { get; init; }

    [JsonProperty("serverTimeMs")]
    public long ServerTimeMs { get; init; }

    [JsonProperty("orderingMode")]
    public string OrderingMode { get; init; } = "custom";

    [JsonProperty("workingIndicatorStyle")]
    public string WorkingIndicatorStyle { get; init; } = "spinner";

    [DefaultValue("agent_queue")]
    [JsonProperty("messageSendMode", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string MessageSendMode { get; init; } = "agent_queue";

    [DefaultValue("steer_immediately")]
    [JsonProperty("busySteerSendPolicy", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public string BusySteerSendPolicy { get; init; } = "steer_immediately";

    [JsonProperty("defaultBusySendBehavior")]
    public string DefaultBusySendBehavior { get; init; } = "add_to_turn";

    [DefaultValue(HappierAttachmentService.DefaultMaxAttachmentSizeBytes)]
    [JsonProperty("attachmentMaxFileBytes", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long AttachmentMaxFileBytes { get; init; } = HappierAttachmentService.DefaultMaxAttachmentSizeBytes;

    [JsonProperty("sessions")]
    public List<HappierSessionSummaryDto> Sessions { get; init; } = [];
}

public sealed class HappierSessionSummaryDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("title")]
    public string Title { get; init; } = string.Empty;

    [JsonProperty("path")]
    public string Path { get; init; } = string.Empty;

    [JsonProperty("host")]
    public string Host { get; init; } = string.Empty;

    [JsonProperty("machineId")]
    public string MachineId { get; init; } = string.Empty;

    [JsonProperty("backend")]
    public string Backend { get; init; } = string.Empty;

    [JsonProperty("permissionMode")]
    public string PermissionMode { get; init; } = string.Empty;

    [JsonProperty("currentModelId", NullValueHandling = NullValueHandling.Ignore)]
    public string? CurrentModelId { get; init; }

    [JsonProperty("modelPendingSync", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool ModelPendingSync { get; init; }

    [JsonProperty("availableModels", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierModelOptionDto>? AvailableModels { get; init; }

    [JsonProperty("configOptions", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierConfigOptionDto>? ConfigOptions { get; init; }

    [JsonProperty("currentSessionModeId", NullValueHandling = NullValueHandling.Ignore)]
    public string? CurrentSessionModeId { get; init; }

    [JsonProperty("sessionModePendingSync", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool SessionModePendingSync { get; init; }

    [JsonProperty("availableSessionModes", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierSessionModeOptionDto>? AvailableSessionModes { get; init; }

    [JsonProperty("section")]
    public string Section { get; init; } = "inactive";

    [JsonProperty("pinned")]
    public bool Pinned { get; init; }

    [JsonProperty("pinnedOrder")]
    public int? PinnedOrder { get; init; }

    [JsonProperty("attentionState")]
    public string AttentionState { get; init; } = "quiet";

    [JsonProperty("hasUnread")]
    public bool HasUnread { get; init; }

    [JsonProperty("lastViewedSessionSeq")]
    public int? LastViewedSessionSeq { get; init; }

    [JsonProperty("active")]
    public bool Active { get; init; }

    [JsonProperty("thinking")]
    public bool Thinking { get; init; }

    [JsonProperty("latestTurnStatus")]
    public string? LatestTurnStatus { get; init; }

    [JsonProperty("pendingCount")]
    public int PendingCount { get; init; }

    [JsonProperty("pendingBlockedCount", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public int PendingBlockedCount { get; init; }

    [JsonProperty("pendingAttentionCount")]
    public int PendingAttentionCount { get; init; }

    [JsonProperty("steerCapabilities", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSteerCapabilitiesDto? SteerCapabilities { get; init; }

    [JsonProperty("seq")]
    public int Seq { get; init; }

    [JsonProperty("createdAt")]
    public long CreatedAt { get; init; }

    [JsonProperty("updatedAt")]
    public long UpdatedAt { get; init; }

    [JsonProperty("activeAt")]
    public long ActiveAt { get; init; }

    [JsonProperty("meaningfulActivityAt")]
    public long MeaningfulActivityAt { get; init; }

    [JsonProperty("archived")]
    public bool Archived { get; init; }

    [JsonProperty("archivedAt", NullValueHandling = NullValueHandling.Ignore)]
    public long? ArchivedAt { get; init; }
}

public sealed class HappierModelOptionDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; init; } = string.Empty;

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }

    [JsonProperty("modelOptions", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierConfigOptionDto>? ModelOptions { get; init; }
}

public sealed class HappierConfigOptionChoiceDto
{
    [JsonProperty("value")]
    public string Value { get; init; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; init; } = string.Empty;

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }
}

public sealed class HappierConfigOptionDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; init; } = string.Empty;

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string? Category { get; init; }

    [JsonProperty("type")]
    public string Type { get; init; } = "select";

    [JsonProperty("currentValue", NullValueHandling = NullValueHandling.Ignore)]
    public string? CurrentValue { get; init; }

    [JsonProperty("appliedValue", NullValueHandling = NullValueHandling.Ignore)]
    public string? AppliedValue { get; init; }

    [JsonProperty("pendingSync", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool PendingSync { get; init; }

    [JsonProperty("options", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierConfigOptionChoiceDto>? Options { get; init; }
}

public sealed class HappierSessionModeOptionDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("name")]
    public string Name { get; init; } = string.Empty;

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }
}

public sealed class HappierSteerCapabilitiesDto
{
    [JsonProperty("inFlightSteerSupported")]
    public bool InFlightSteerSupported { get; init; }

    [JsonProperty("inFlightSteerAvailable")]
    public bool InFlightSteerAvailable { get; init; }

    [JsonProperty("inFlightSteerUnavailableReason", NullValueHandling = NullValueHandling.Ignore)]
    public string? InFlightSteerUnavailableReason { get; init; }

    [JsonProperty("inFlightConfigApplySupported")]
    public bool InFlightConfigApplySupported { get; init; }

    [JsonProperty("controlledByUser")]
    public bool ControlledByUser { get; init; }
}

public sealed class HappierPendingMessageDto
{
    [JsonProperty("localId")]
    public string LocalId { get; init; } = string.Empty;

    [JsonProperty("text")]
    public string Text { get; init; } = string.Empty;

    [JsonProperty("attachments", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierAttachmentDto>? Attachments { get; init; }

    [JsonProperty("status")]
    public string Status { get; init; } = "queued";

    [JsonProperty("deliveryState", NullValueHandling = NullValueHandling.Ignore)]
    public string? DeliveryState { get; init; }

    [JsonProperty("deliveryBlockedReason", NullValueHandling = NullValueHandling.Ignore)]
    public string? DeliveryBlockedReason { get; init; }

    [JsonProperty("deliveryStatus", NullValueHandling = NullValueHandling.Ignore)]
    public string? DeliveryStatus { get; init; }

    [JsonProperty("requestedAction")]
    public string RequestedAction { get; init; } = "enqueue";

    [JsonProperty("position")]
    public int Position { get; init; }

    [JsonProperty("createdAt")]
    public long CreatedAt { get; init; }

    [JsonProperty("updatedAt")]
    public long UpdatedAt { get; init; }

    [JsonProperty("decryptFailed", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool DecryptFailed { get; init; }
}

public sealed class HappierPendingMessagesResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; } = true;

    [JsonProperty("pendingMessages")]
    public List<HappierPendingMessageDto> PendingMessages { get; init; } = [];

    [JsonProperty("pendingCount")]
    public int PendingCount { get; init; }

    [JsonProperty("pendingBlockedCount")]
    public int PendingBlockedCount { get; init; }
}

public sealed class HappierUpdatePendingMessageRequest
{
    [Required]
    [MaxLength(65536)]
    [JsonProperty("text")]
    public string Text { get; set; } = string.Empty;
}

public sealed class HappierUpdatePendingActionRequest
{
    [Required]
    [MaxLength(32)]
    [JsonProperty("action")]
    public string Action { get; set; } = string.Empty;
}

public sealed class HappierRecoverPendingRequest
{
    [Required]
    [MaxLength(32)]
    [JsonProperty("action")]
    public string Action { get; set; } = string.Empty;
}

public sealed class HappierInterruptAndRunResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("status")]
    public string Status { get; init; } = "interrupted";

    [JsonProperty("fallbackUsed", DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool FallbackUsed { get; init; }

    [JsonProperty("pendingMessages")]
    public List<HappierPendingMessageDto> PendingMessages { get; init; } = [];
}

public sealed class HappierMessagesResponse
{
    [JsonProperty("session")]
    public required HappierSessionSummaryDto Session { get; init; }

    [JsonProperty("messages")]
    public List<HappierMessageDto> Messages { get; init; } = [];

    [JsonProperty("pendingRequests")]
    public List<HappierPendingRequestDto> PendingRequests { get; init; } = [];

    [JsonProperty("pendingMessages", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierPendingMessageDto>? PendingMessages { get; init; }

    [JsonProperty("latestSeq")]
    public int LatestSeq { get; init; }

    [JsonProperty("oldestSeq")]
    public int? OldestSeq { get; init; }

    [JsonProperty("hasOlder")]
    public bool HasOlder { get; init; }
}

public sealed class HappierPendingRequestDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("occurrenceId", NullValueHandling = NullValueHandling.Ignore)]
    public string? OccurrenceId { get; init; }

    [JsonProperty("kind")]
    public string Kind { get; init; } = "permission";

    [JsonProperty("cardType")]
    public string CardType { get; init; } = "permission";

    [JsonProperty("tool")]
    public string Tool { get; init; } = string.Empty;

    [JsonProperty("summary")]
    public string Summary { get; init; } = string.Empty;

    [JsonProperty("detail", NullValueHandling = NullValueHandling.Ignore)]
    public string? Detail { get; init; }

    [JsonProperty("allowSessionApproval")]
    public bool AllowSessionApproval { get; init; }

    [JsonProperty("questions", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierQuestionPromptDto>? Questions { get; init; }

    [JsonProperty("createdAt")]
    public long CreatedAt { get; init; }
}

public sealed class HappierQuestionPromptDto
{
    [JsonProperty("key")]
    public string Key { get; init; } = string.Empty;

    [JsonProperty("header", NullValueHandling = NullValueHandling.Ignore)]
    public string? Header { get; init; }

    [JsonProperty("question")]
    public string Question { get; init; } = string.Empty;

    [JsonProperty("multiSelect")]
    public bool MultiSelect { get; init; }

    [JsonProperty("allowsFreeform")]
    public bool AllowsFreeform { get; init; }

    [JsonProperty("freeformPlaceholder", NullValueHandling = NullValueHandling.Ignore)]
    public string? FreeformPlaceholder { get; init; }

    [JsonProperty("options")]
    public List<HappierQuestionOptionDto> Options { get; init; } = [];
}

public sealed class HappierQuestionOptionDto
{
    [JsonProperty("label")]
    public string Label { get; init; } = string.Empty;

    [JsonProperty("value")]
    public string Value { get; init; } = string.Empty;

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }
}

public sealed class HappierRespondRequestInput
{
    [Required]
    [MaxLength(32)]
    [JsonProperty("decision")]
    public string Decision { get; set; } = string.Empty;

    [MaxLength(256)]
    [JsonProperty("occurrenceId")]
    public string? OccurrenceId { get; set; }

    [MaxLength(2048)]
    [JsonProperty("reason")]
    public string? Reason { get; set; }

    [JsonProperty("answers")]
    public Dictionary<string, List<string>>? Answers { get; set; }
}

public sealed class HappierRespondRequestResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("requestId")]
    public string RequestId { get; init; } = string.Empty;

    [JsonProperty("pendingRequests")]
    public List<HappierPendingRequestDto> PendingRequests { get; init; } = [];

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierMessageDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("seq")]
    public int Seq { get; init; }

    [JsonProperty("localId")]
    public string? LocalId { get; init; }

    [JsonProperty("role")]
    public string Role { get; init; } = "agent";

    [JsonProperty("kind")]
    public string Kind { get; init; } = "message";

    [JsonProperty("text")]
    public string Text { get; init; } = string.Empty;

    [JsonProperty("tools")]
    public List<string> Tools { get; init; } = [];

    [JsonProperty("options")]
    public List<string> Options { get; init; } = [];

    [JsonProperty("attachments", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierAttachmentDto>? Attachments { get; init; }

    [JsonProperty("unavailableMedia", NullValueHandling = NullValueHandling.Ignore)]
    public List<HappierUnavailableMediaDto>? UnavailableMedia { get; init; }

    [JsonProperty("streamState", NullValueHandling = NullValueHandling.Ignore)]
    public string? StreamState { get; init; }

    [JsonProperty("streamSegmentLocalId", NullValueHandling = NullValueHandling.Ignore)]
    public string? StreamSegmentLocalId { get; init; }

    [JsonProperty("createdAt")]
    public long CreatedAt { get; init; }
}

public sealed class HappierUnavailableMediaDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("category")]
    public string Category { get; init; } = "generated";

    [JsonProperty("code")]
    public string Code { get; init; } = string.Empty;
}

public sealed class HappierAttachmentDto
{
    [JsonProperty("name")]
    public string Name { get; init; } = string.Empty;

    [JsonProperty("path")]
    public string Path { get; init; } = string.Empty;

    [JsonProperty("mimeType")]
    public string MimeType { get; init; } = "application/octet-stream";

    [JsonProperty("sizeBytes")]
    public long SizeBytes { get; init; }

    [JsonProperty("sha256", NullValueHandling = NullValueHandling.Ignore)]
    public string? Sha256 { get; init; }

    [JsonProperty("isImage")]
    public bool IsImage { get; init; }

    [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
    public string? Category { get; init; }

    [JsonProperty("role", NullValueHandling = NullValueHandling.Ignore)]
    public string? Role { get; init; }

    [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
    public string? Description { get; init; }

    [JsonProperty("width", NullValueHandling = NullValueHandling.Ignore)]
    public int? Width { get; init; }

    [JsonProperty("height", NullValueHandling = NullValueHandling.Ignore)]
    public int? Height { get; init; }
}

public sealed class HappierUploadedAttachmentInput
{
    [Required]
    [MaxLength(256)]
    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [Required]
    [MaxLength(1024)]
    [JsonProperty("path")]
    public string Path { get; set; } = string.Empty;

    [Required]
    [MaxLength(128)]
    [JsonProperty("mimeType")]
    public string MimeType { get; set; } = "image/png";

    [Range(1, 50 * 1024 * 1024)]
    [JsonProperty("sizeBytes")]
    public long SizeBytes { get; set; }

    [Required]
    [MaxLength(64)]
    [JsonProperty("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class HappierUploadAttachmentResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("messageLocalId")]
    public string MessageLocalId { get; init; } = string.Empty;

    [JsonProperty("transport")]
    public string Transport { get; init; } = "session";

    [JsonProperty("attachment")]
    public required HappierAttachmentDto Attachment { get; init; }
}

public sealed class HappierSendMessageRequest
{
    [MaxLength(65536)]
    [JsonProperty("text")]
    public string? Text { get; set; } = string.Empty;

    [MaxLength(128)]
    [JsonProperty("localId")]
    public string? LocalId { get; set; }

    [MaxLength(32)]
    [JsonProperty("sendMode")]
    public string? SendMode { get; set; }

    [MaxLength(6)]
    [JsonProperty("attachments")]
    public List<HappierUploadedAttachmentInput>? Attachments { get; set; }
}

public sealed class HappierSendMessageResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("localId")]
    public string LocalId { get; init; } = string.Empty;

    [JsonProperty("deliveryStatus")]
    public string DeliveryStatus { get; init; } = "queued";

    [JsonProperty("requestedAction")]
    public string RequestedAction { get; init; } = "enqueue";

    [JsonProperty("pendingCount")]
    public int? PendingCount { get; init; }
}

public sealed class HappierSetReadStateRequest
{
    [Required]
    [MaxLength(16)]
    [JsonProperty("state")]
    public string State { get; set; } = "read";
}

public sealed class HappierSetReadStateResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("state")]
    public string State { get; init; } = "read";

    [JsonProperty("lastViewedSessionSeq")]
    public int? LastViewedSessionSeq { get; init; }
}

public sealed class HappierSetPinRequest
{
    [JsonProperty("pinned")]
    public bool Pinned { get; set; }
}

public sealed class HappierSetPinResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("pinned")]
    public bool Pinned { get; init; }
}

public sealed class HappierRenameSessionRequest
{
    [Required]
    [MaxLength(512)]
    [JsonProperty("title")]
    public string Title { get; set; } = string.Empty;
}

public sealed class HappierRenameSessionResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("title")]
    public string Title { get; init; } = string.Empty;

    [JsonProperty("metadataVersion")]
    public int MetadataVersion { get; init; }
}

public sealed class HappierSetModelRequest
{
    [MaxLength(128)]
    [JsonProperty("modelId")]
    public string? ModelId { get; set; }
}

public sealed class HappierSetModelResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("currentModelId")]
    public string? CurrentModelId { get; init; }

    [JsonProperty("modelPendingSync")]
    public bool ModelPendingSync { get; init; }

    [JsonProperty("transport")]
    public string Transport { get; init; } = "socket";

    [JsonProperty("metadataVersion")]
    public int MetadataVersion { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierSetConfigOptionRequest
{
    [Required]
    [MaxLength(128)]
    [JsonProperty("configId")]
    public string ConfigId { get; set; } = string.Empty;

    [MaxLength(256)]
    [JsonProperty("value")]
    public string? Value { get; set; }
}

public sealed class HappierSetConfigOptionResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("configId")]
    public string ConfigId { get; init; } = string.Empty;

    [JsonProperty("value")]
    public string? Value { get; init; }

    [JsonProperty("pendingSync")]
    public bool PendingSync { get; init; }

    [JsonProperty("transport")]
    public string Transport { get; init; } = "socket";

    [JsonProperty("metadataVersion")]
    public int MetadataVersion { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierSetSessionModeRequest
{
    [MaxLength(128)]
    [JsonProperty("modeId")]
    public string? ModeId { get; set; }
}

public sealed class HappierSetSessionModeResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("currentSessionModeId")]
    public string? CurrentSessionModeId { get; init; }

    [JsonProperty("sessionModePendingSync")]
    public bool SessionModePendingSync { get; init; }

    [JsonProperty("transport")]
    public string Transport { get; init; } = "socket";

    [JsonProperty("metadataVersion")]
    public int MetadataVersion { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierSetPermissionModeRequest
{
    [Required]
    [MaxLength(64)]
    [JsonProperty("permissionMode")]
    public string PermissionMode { get; set; } = string.Empty;
}

public sealed class HappierSetPermissionModeResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("permissionMode")]
    public string PermissionMode { get; init; } = "default";

    [JsonProperty("permissionModeUpdatedAt")]
    public long PermissionModeUpdatedAt { get; init; }

    [JsonProperty("transport")]
    public string Transport { get; init; } = "socket";

    [JsonProperty("metadataVersion")]
    public int MetadataVersion { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierAbortSessionResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierSetArchiveRequest
{
    [Required]
    [JsonProperty("archived")]
    public bool? Archived { get; set; }
}

public sealed class HappierSetArchiveResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("archived")]
    public bool Archived { get; init; }

    [JsonProperty("archivedAt")]
    public long? ArchivedAt { get; init; }

    [JsonProperty("stoppedActiveRunner")]
    public bool StoppedActiveRunner { get; init; }

    [JsonProperty("session", NullValueHandling = NullValueHandling.Ignore)]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierSpawnTargetsResponse
{
    [JsonProperty("configured")]
    public bool Configured { get; init; }

    [JsonProperty("machines")]
    public List<HappierMachineDto> Machines { get; init; } = [];

    [JsonProperty("recentDirectories")]
    public List<string> RecentDirectories { get; init; } = [];

    [JsonProperty("backends")]
    public List<HappierBackendOptionDto> Backends { get; init; } = [];

    [JsonProperty("modelsByBackend")]
    public Dictionary<string, List<HappierModelOptionDto>> ModelsByBackend { get; init; } = new(StringComparer.Ordinal);

    [JsonProperty("configOptionsByBackend", NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, List<HappierConfigOptionDto>>? ConfigOptionsByBackend { get; init; }

    [JsonProperty("modesByBackend", NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, List<HappierSessionModeOptionDto>>? ModesByBackend { get; init; }

    [JsonProperty("defaultMachineId")]
    public string DefaultMachineId { get; init; } = string.Empty;

    [JsonProperty("defaultDirectory")]
    public string DefaultDirectory { get; init; } = "/home/anduin";

    [JsonProperty("defaultBackend")]
    public string DefaultBackend { get; init; } = "agy";

    [JsonProperty("defaultPermissionMode")]
    public string DefaultPermissionMode { get; init; } = "yolo";
}

public sealed class HappierMachineDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("host")]
    public string Host { get; init; } = string.Empty;

    [JsonProperty("platform")]
    public string Platform { get; init; } = string.Empty;

    [JsonProperty("homeDir")]
    public string HomeDir { get; init; } = string.Empty;

    [JsonProperty("active")]
    public bool Active { get; init; }

    [JsonProperty("activeAt")]
    public long ActiveAt { get; init; }
}

public sealed class HappierBackendOptionDto
{
    [JsonProperty("id")]
    public string Id { get; init; } = string.Empty;

    [JsonProperty("label")]
    public string Label { get; init; } = string.Empty;
}

public sealed class HappierSpawnSessionRequest
{
    [MaxLength(128)]
    [JsonProperty("machineId")]
    public string? MachineId { get; set; }

    [Required]
    [MaxLength(1024)]
    [JsonProperty("directory")]
    public string Directory { get; set; } = string.Empty;

    [MaxLength(64)]
    [JsonProperty("backend")]
    public string? Backend { get; set; }

    [MaxLength(64)]
    [JsonProperty("permissionMode")]
    public string? PermissionMode { get; set; }

    [MaxLength(128)]
    [JsonProperty("modelId")]
    public string? ModelId { get; set; }

    [MaxLength(128)]
    [JsonProperty("agentModeId")]
    public string? AgentModeId { get; set; }

    [JsonProperty("configOptions")]
    public Dictionary<string, string>? ConfigOptions { get; set; }

    [MaxLength(65536)]
    [JsonProperty("initialMessage")]
    public string? InitialMessage { get; set; }
}

public sealed class HappierSpawnSessionResponse
{
    [JsonProperty("ok")]
    public bool Ok { get; init; }

    [JsonProperty("sessionId")]
    public string SessionId { get; init; } = string.Empty;

    [JsonProperty("session")]
    public HappierSessionSummaryDto? Session { get; init; }
}

public sealed class HappierErrorResponse
{
    [JsonProperty("error")]
    public string Error { get; init; } = string.Empty;

    [JsonProperty("code")]
    public string Code { get; init; } = "error";
}

public sealed class HappierRpcEnvelope
{
    public bool Ok { get; init; }

    public string? Result { get; init; }

    public string? Error { get; init; }

    public string? ErrorCode { get; init; }
}

public sealed class HappierMetadataUpdateAck
{
    public string Result { get; init; } = string.Empty;

    public int? Version { get; init; }

    public string? Metadata { get; init; }
}

public sealed class HappierApiException(string message, string code, int statusCode)
    : Exception(message)
{
    public string Code { get; } = code;

    public int StatusCode { get; } = statusCode;
}
