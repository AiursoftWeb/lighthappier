import { state } from "./context.mjs";

const INACTIVE_ORDERING_BUCKET_MS = 5 * 60_000;

function compareIdsOrdinal(a, b) {
    const idA = String(a || "");
    const idB = String(b || "");
    return idA < idB ? -1 : (idA > idB ? 1 : 0);
}

function getInactiveUpdatedBucket(meaningfulActivityAt) {
    return typeof meaningfulActivityAt === "number" && meaningfulActivityAt > 0
        ? Math.floor(meaningfulActivityAt / INACTIVE_ORDERING_BUCKET_MS)
        : 0;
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
            const createdDiff = (b.createdAt || 0) - (a.createdAt || 0);
            return createdDiff !== 0 ? createdDiff : compareIdsOrdinal(a.id, b.id);
        }

        if (a.section === "pinned") {
            const orderA = typeof a.pinnedOrder === "number" ? a.pinnedOrder : Number.MAX_SAFE_INTEGER;
            const orderB = typeof b.pinnedOrder === "number" ? b.pinnedOrder : Number.MAX_SAFE_INTEGER;
            if (orderA !== orderB) {
                return orderA - orderB;
            }
            const createdDiff = (b.createdAt || 0) - (a.createdAt || 0);
            return createdDiff !== 0 ? createdDiff : compareIdsOrdinal(a.id, b.id);
        }

        if (a.section === "active") {
            const createdDiff = (b.createdAt || 0) - (a.createdAt || 0);
            return createdDiff !== 0 ? createdDiff : compareIdsOrdinal(a.id, b.id);
        }

        const bucketDiff = getInactiveUpdatedBucket(b.meaningfulActivityAt) - getInactiveUpdatedBucket(a.meaningfulActivityAt);
        if (bucketDiff !== 0) {
            return bucketDiff;
        }
        const createdDiff = (b.createdAt || 0) - (a.createdAt || 0);
        return createdDiff !== 0 ? createdDiff : compareIdsOrdinal(a.id, b.id);
    });
}
