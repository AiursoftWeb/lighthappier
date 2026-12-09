import { state } from "./context.mjs";

const UPDATED_ORDERING_BUCKET_MS = 5 * 60_000;

function compareIdsOrdinal(a, b) {
    const idA = String(a || "");
    const idB = String(b || "");
    return idA < idB ? -1 : (idA > idB ? 1 : 0);
}

function getUpdatedBucket(meaningfulActivityAt) {
    return typeof meaningfulActivityAt === "number" && meaningfulActivityAt > 0
        ? Math.floor(meaningfulActivityAt / UPDATED_ORDERING_BUCKET_MS)
        : 0;
}

function compareByCreatedDesc(a, b) {
    const createdDiff = (b.createdAt || 0) - (a.createdAt || 0);
    return createdDiff !== 0 ? createdDiff : compareIdsOrdinal(a.id, b.id);
}

function compareByUpdatedBucket(a, b) {
    const bucketDiff = getUpdatedBucket(b.meaningfulActivityAt) - getUpdatedBucket(a.meaningfulActivityAt);
    if (bucketDiff !== 0) {
        return bucketDiff;
    }
    return compareByCreatedDesc(a, b);
}

export function rememberSessionModels(session) {
    if (!session || !Array.isArray(session.availableModels) || session.availableModels.length === 0) {
        return;
    }
    const backendKey = String(session.backend || "").trim().toLowerCase();
    if (backendKey) {
        state.modelsByBackend.set(backendKey, session.availableModels);
    }
}

export function resolveAvailableModels(session) {
    if (Array.isArray(session?.availableModels) && session.availableModels.length > 0) {
        return session.availableModels;
    }
    const backendKey = String(session?.backend || "").trim().toLowerCase();
    if (backendKey && state.modelsByBackend.has(backendKey)) {
        return state.modelsByBackend.get(backendKey) || [];
    }
    if (backendKey && Array.isArray(state.spawnModelsByBackend[backendKey])) {
        return state.spawnModelsByBackend[backendKey];
    }
    return [];
}

export function getSectionRank(section) {
    if (section === "pinned") {
        return 0;
    }
    if (section === "active") {
        return 1;
    }
    if (section === "archived") {
        return 3;
    }
    return 2;
}

export function applyLocalReadState(session, targetState) {
    if (targetState === "read") {
        session.hasUnread = false;
        session.lastViewedSessionSeq = session.seq || 0;
        if (session.attentionState === "ready" ||
            session.attentionState === "unread" ||
            (session.attentionState === "failed" && session.latestTurnStatus === "failed")) {
            session.attentionState = session.thinking
                ? "working"
                : (session.active && session.pendingCount > 0 ? "pending" : "quiet");
        }
    } else {
        session.hasUnread = true;
        session.lastViewedSessionSeq = Math.max(0, (session.seq || 1) - 1);
        if (session.attentionState === "quiet" || session.attentionState === "pending") {
            session.attentionState = session.latestTurnStatus === "completed" ? "ready" : "unread";
        }
    }
}

export function normalizeSession(s) {
    rememberSessionModels(s);
    const archived = Boolean(s.archived);
    const pinned = !archived && Boolean(s.pinned);
    const section = archived ? "archived" : (pinned ? "pinned" : (s.active ? "active" : "inactive"));
    const meaningfulActivityAt = s.meaningfulActivityAt || s.createdAt || s.updatedAt || 0;
    const attentionState = archived ? "quiet" : (s.attentionState || (s.thinking ? "working" : "quiet"));
    const normalized = {
        ...s,
        archived,
        pinned,
        section,
        meaningfulActivityAt,
        attentionState,
        thinking: !archived && Boolean(s.thinking),
        hasUnread: !archived && Boolean(s.hasUnread),
        modelPendingSync: Boolean(s.modelPendingSync)
    };

    const clientReadSeq = state.markedReadSeq.get(normalized.id);
    if (!archived && typeof clientReadSeq === "number" && (normalized.seq || 0) <= clientReadSeq) {
        applyLocalReadState(normalized, "read");
    }
    return normalized;
}

export function sortSessionsInPlace() {
    const mode = state.orderingMode === "updated" || state.orderingMode === "created"
        ? state.orderingMode
        : "custom";

    state.sessions.sort((a, b) => {
        const secDiff = getSectionRank(a.section) - getSectionRank(b.section);
        if (secDiff !== 0) {
            return secDiff;
        }

        if (a.section === "archived") {
            const archDiff = (b.archivedAt || b.meaningfulActivityAt || 0) - (a.archivedAt || a.meaningfulActivityAt || 0);
            if (archDiff !== 0) {
                return archDiff;
            }
            return compareByCreatedDesc(a, b);
        }

        if (a.section === "pinned") {
            if (mode === "updated") {
                return compareByUpdatedBucket(a, b);
            }
            if (mode === "created") {
                return compareByCreatedDesc(a, b);
            }
            const orderA = typeof a.pinnedOrder === "number" ? a.pinnedOrder : Number.MAX_SAFE_INTEGER;
            const orderB = typeof b.pinnedOrder === "number" ? b.pinnedOrder : Number.MAX_SAFE_INTEGER;
            if (orderA !== orderB) {
                return orderA - orderB;
            }
            return compareByCreatedDesc(a, b);
        }

        if (a.section === "active") {
            return mode === "updated"
                ? compareByUpdatedBucket(a, b)
                : compareByCreatedDesc(a, b);
        }

        return compareByUpdatedBucket(a, b);
    });
}
