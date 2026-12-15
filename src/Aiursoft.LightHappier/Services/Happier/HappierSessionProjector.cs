using Aiursoft.Scanner.Abstractions;

namespace Aiursoft.LightHappier.Services.Happier;

public class HappierSessionProjector(HappierMetadataService metadataService) : IScopedDependency
{
    private const long TerminalActivitySkewMs = 1000;
    private const long UpdatedOrderingBucketMs = 5 * 60_000L;

    internal List<HappierSessionSummaryDto> ProjectAndOrderSessions(
        ResolvedHappierConfig cfg,
        IEnumerable<RawSessionRow> rawRows,
        IEnumerable<RawSessionRow> archivedRows,
        IReadOnlyDictionary<string, int> pinnedOrderMap,
        int clampedLimit,
        bool includeArchived,
        string orderingMode = "custom")
    {
        var normalizedMode = HappierPinSettingsService.NormalizeOrderingMode(orderingMode);
        var pinnedList = new List<HappierSessionSummaryDto>();
        var activeList = new List<HappierSessionSummaryDto>();
        var inactiveList = new List<HappierSessionSummaryDto>();
        var archivedList = new List<HappierSessionSummaryDto>();

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in archivedRows.Concat(rawRows))
        {
            if (string.IsNullOrWhiteSpace(row.Id) || !seenIds.Add(row.Id))
            {
                continue;
            }

            if (!includeArchived && row.ArchivedAt is > 0)
            {
                continue;
            }

            var (summary, isSystemSession) = BuildSessionSummary(cfg, row, pinnedOrderMap, includeAvailableModels: false);
            if (isSystemSession)
            {
                continue;
            }

            switch (summary.Section)
            {
                case "pinned":
                    pinnedList.Add(summary);
                    break;
                case "active":
                    activeList.Add(summary);
                    break;
                case "archived":
                    archivedList.Add(summary);
                    break;
                default:
                    inactiveList.Add(summary);
                    break;
            }
        }

        var orderedPinned = normalizedMode switch
        {
            "updated" => OrderByUpdatedBucket(pinnedList),
            "created" => OrderByCreatedDesc(pinnedList),
            _ => pinnedList
                .OrderBy(s => s.PinnedOrder ?? int.MaxValue)
                .ThenByDescending(s => s.CreatedAt)
                .ThenBy(s => s.Id, StringComparer.Ordinal)
                .ToList()
        };

        var orderedActive = normalizedMode == "updated"
            ? OrderByUpdatedBucket(activeList)
            : OrderByCreatedDesc(activeList);

        var orderedInactive = OrderByUpdatedBucket(inactiveList);

        var orderedArchived = archivedList
            .OrderByDescending(s => s.ArchivedAt ?? s.MeaningfulActivityAt)
            .ThenByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

        var maxTake = Math.Max(clampedLimit, orderedPinned.Count);
        var orderedNonArchived = orderedPinned
            .Concat(orderedActive)
            .Concat(orderedInactive)
            .Take(maxTake);

        return includeArchived
            ? orderedNonArchived.Concat(orderedArchived.Take(clampedLimit)).ToList()
            : orderedNonArchived.ToList();
    }

    private static List<HappierSessionSummaryDto> OrderByUpdatedBucket(List<HappierSessionSummaryDto> items) =>
        items
            .OrderByDescending(s => GetUpdatedBucket(s.MeaningfulActivityAt))
            .ThenByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

    private static List<HappierSessionSummaryDto> OrderByCreatedDesc(List<HappierSessionSummaryDto> items) =>
        items
            .OrderByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();

    internal (HappierSessionSummaryDto Summary, bool IsSystemSession) BuildSessionSummary(
        ResolvedHappierConfig cfg,
        RawSessionRow row,
        IReadOnlyDictionary<string, int> pinnedOrderMap,
        bool includeAvailableModels = false,
        HappierSteerCapabilitiesDto? steerCapabilities = null)
    {
        var meta = metadataService.GetOrDecryptSessionMetadata(cfg, row);
        var archived = row.ArchivedAt is > 0;
        var pinOrder = 0;
        var isPinned = !archived && pinnedOrderMap.TryGetValue(row.Id, out pinOrder);
        var section = archived
            ? "archived"
            : isPinned
                ? "pinned"
                : row.Active
                    ? "active"
                    : "inactive";

        var (attentionState, hasUnread, meaningfulAt) = DeriveSessionAttention(row);
        if (archived)
        {
            attentionState = "quiet";
            hasUnread = false;
        }

        var isWorking = !archived && string.Equals(attentionState, "working", StringComparison.Ordinal);

        var summary = new HappierSessionSummaryDto
        {
            Id = row.Id,
            Title = meta.Title,
            Path = meta.Path,
            Host = meta.Host,
            MachineId = meta.MachineId,
            Backend = meta.Backend,
            PermissionMode = meta.PermissionMode,
            CurrentModelId = meta.CurrentModelId,
            ModelPendingSync = row.Active && !archived && meta.ModelPendingSync,
            AvailableModels = includeAvailableModels
                ? metadataService.ResolveAvailableModels(meta.Backend, meta.AvailableModels)
                : null,
            ConfigOptions = includeAvailableModels
                ? ProjectConfigOptionsForSession(meta.ConfigOptions, row.Active && !archived)
                : null,
            CurrentSessionModeId = meta.AgentModeId,
            SessionModePendingSync = row.Active && !archived && meta.SessionModePendingSync,
            AvailableSessionModes = includeAvailableModels && meta.AvailableSessionModes is { Count: > 0 }
                ? meta.AvailableSessionModes.ToList()
                : null,
            Section = section,
            Pinned = isPinned,
            PinnedOrder = isPinned ? pinOrder : null,
            AttentionState = attentionState,
            HasUnread = hasUnread,
            LastViewedSessionSeq = row.LastViewedSessionSeq,
            Active = row.Active,
            Thinking = !archived && (row.Thinking || isWorking),
            LatestTurnStatus = row.LatestTurnStatus,
            PendingCount = row.PendingCount,
            PendingBlockedCount = row.PendingBlockedCount,
            PendingAttentionCount = row.PendingPermissionRequestCount + row.PendingUserActionRequestCount + row.PendingBlockedCount,
            SteerCapabilities = steerCapabilities,
            Seq = row.Seq,
            CreatedAt = row.CreatedAt,
            UpdatedAt = row.UpdatedAt,
            ActiveAt = row.ActiveAt,
            MeaningfulActivityAt = meaningfulAt,
            Archived = archived,
            ArchivedAt = archived ? row.ArchivedAt : null
        };
        return (summary, meta.IsSystemSession);
    }

    private static List<HappierConfigOptionDto>? ProjectConfigOptionsForSession(
        IReadOnlyList<HappierConfigOptionDto>? options,
        bool isActiveSession)
    {
        if (options is null || options.Count == 0)
        {
            return null;
        }

        if (isActiveSession)
        {
            return options.ToList();
        }

        return options
            .Select(o => new HappierConfigOptionDto
            {
                Id = o.Id,
                Name = o.Name,
                Description = o.Description,
                Category = o.Category,
                Type = o.Type,
                CurrentValue = o.CurrentValue,
                AppliedValue = o.AppliedValue,
                PendingSync = false,
                Options = o.Options
            })
            .ToList();
    }

    private static long GetUpdatedBucket(long meaningfulActivityAt) =>
        meaningfulActivityAt > 0 ? meaningfulActivityAt / UpdatedOrderingBucketMs : 0L;

    internal static (string AttentionState, bool HasUnread, long MeaningfulActivityAt) DeriveSessionAttention(RawSessionRow row)
    {
        var meaningfulAt = row.MeaningfulActivityAt is > 0
            ? row.MeaningfulActivityAt.Value
            : row.CreatedAt > 0
                ? row.CreatedAt
                : row.UpdatedAt;

        var isRuntimeWorking = row.Active &&
                               row.RuntimeActivityActiveCount is > 0 &&
                               !string.IsNullOrWhiteSpace(row.RuntimeActivityState) &&
                               !string.Equals(row.RuntimeActivityState, "idle", StringComparison.OrdinalIgnoreCase);

        var isWorking = row.Thinking ||
                        isRuntimeWorking ||
                        (row.Active && string.Equals(row.LatestTurnStatus, "running", StringComparison.OrdinalIgnoreCase));

        var lastViewedSeq = Math.Max(0, row.LastViewedSessionSeq ?? 0);
        var hasExplicitUnread = row.UnreadSince is > 0 ||
                                (row.LastViewedSessionSeq.HasValue && row.Seq > row.LastViewedSessionSeq.Value);

        bool hasUnseenTurnCompletion;
        if (row.LatestReadyEventSeq.HasValue)
        {
            hasUnseenTurnCompletion = row.LatestReadyEventSeq.Value > lastViewedSeq;
        }
        else if (string.Equals(row.LatestTurnStatus, "completed", StringComparison.OrdinalIgnoreCase))
        {
            if (row.LatestTurnStatusObservedAt is > 0 &&
                meaningfulAt > row.LatestTurnStatusObservedAt.Value + TerminalActivitySkewMs)
            {
                hasUnseenTurnCompletion = false;
            }
            else
            {
                hasUnseenTurnCompletion = row.Seq > lastViewedSeq;
            }
        }
        else
        {
            hasUnseenTurnCompletion = false;
        }

        var isReadyForReview = !isRuntimeWorking && hasUnseenTurnCompletion;
        var hasUnread = hasExplicitUnread || hasUnseenTurnCompletion;

        string attentionState;
        if (row.Active && (row.PendingUserActionRequestCount > 0 || row.PendingBlockedCount > 0))
        {
            attentionState = "action";
        }
        else if (row.Active && row.PendingPermissionRequestCount > 0)
        {
            attentionState = "permission";
        }
        else if (isWorking)
        {
            attentionState = "working";
        }
        else if (row.HasRuntimeIssue ||
                 (string.Equals(row.LatestTurnStatus, "failed", StringComparison.OrdinalIgnoreCase) &&
                  (hasExplicitUnread || row.Seq > lastViewedSeq)))
        {
            attentionState = "failed";
        }
        else if (isReadyForReview)
        {
            attentionState = "ready";
        }
        else if (hasUnread)
        {
            attentionState = "unread";
        }
        else if (row.Active && row.PendingCount > 0)
        {
            attentionState = "pending";
        }
        else
        {
            attentionState = "quiet";
        }

        return (attentionState, hasUnread, meaningfulAt);
    }
}
