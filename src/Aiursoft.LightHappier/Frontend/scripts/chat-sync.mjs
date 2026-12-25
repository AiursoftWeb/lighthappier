import { appEl, COPY_ICON_SVG, els, hooks, L, MAX_ATTACHMENT_BYTES, state, syncCadence, syncState } from "./context.mjs";
import {
    apiFetch,
    copyTextToClipboard,
    escapeHtml,
    flashCopyFeedback,
    formatClockTime,
    isBrowserOffline,
    makeLocalId,
    readHashSessionId,
    showError,
    updateOfflineUi,
    updateUrlHash
} from "./api.mjs";
import { mergeToolLists, renderAgentMarkdownInto } from "./markdown.mjs";
import { syncAttentionBadges } from "./badges.mjs";
import { normalizeSession } from "./session-model.mjs";
import { closeAllPopovers, syncChatHeaderControls } from "./popovers.mjs";
import {
    renderSessionList,
    setSessionReadState,
    syncArchivedToggleButton,
    updateActiveSessionHeader
} from "./session-list.mjs";
import {
    buildMessageAttachmentsNode,
    getStagedAttachments,
    renderStagedAttachments,
    uploadSingleAttachment
} from "./attachments.mjs";
import { clearPendingRequestsDock, syncPendingRequests } from "./pending-requests.mjs";
import {
    clearPendingQueueTray,
    resolveComposerSendMode,
    syncComposerSendModeBar,
    syncPendingMessages
} from "./pending-queue.mjs";

function isNearBottom() {
    const el = els.chatScroll;
    return el.scrollHeight - el.scrollTop - el.clientHeight < 90;
}

function scrollToBottom() {
    els.chatScroll.scrollTop = els.chatScroll.scrollHeight;
}

export function renderMessages(forceScrollBottom = false) {
    const stickToBottom = forceScrollBottom || isNearBottom();
    els.olderWrap.hidden = !state.hasOlder;

    const combined = [...state.messages, ...state.optimisticMessages];
    if (combined.length === 0) {
        els.messageList.innerHTML = `<div class="lh-empty-hint">${escapeHtml(L.noMessages)}</div>`;
        return;
    }

    const frag = document.createDocumentFragment();
    for (const m of combined) {
        const row = document.createElement("div");

        if (m.kind === "tools") {
            row.className = "msg-row msg-row-tools";
            const toolsLabel = (m.tools || []).join(" \u00b7 ");
            row.innerHTML = `<div class="tool-pill-line">\u2699 ${escapeHtml(L.toolsPrefix)}: ${escapeHtml(toolsLabel)}</div>`;
            frag.appendChild(row);
            continue;
        }

        if (m.kind === "event" || m.role === "system") {
            row.className = "msg-row msg-row-event";
            row.innerHTML = `<div class="event-line">\u2022 ${escapeHtml(m.text)}</div>`;
            frag.appendChild(row);
            continue;
        }

        const isUser = m.role === "user";
        row.className = `msg-row ${isUser ? "msg-row-user" : "msg-row-agent"}${m.optimistic ? " is-optimistic" : ""}`;

        const textVal = String(m.text || "");
        const hasAttachments = Array.isArray(m.attachments) && m.attachments.length > 0;
        const hasUnavailableMedia = Array.isArray(m.unavailableMedia) && m.unavailableMedia.length > 0;
        const hasMedia = hasAttachments || hasUnavailableMedia;

        if (textVal.trim().length > 0 || !hasMedia) {
            const bubble = document.createElement("div");
            bubble.className = "msg-bubble";
            if (isUser) {
                bubble.textContent = textVal;
            } else {
                const bodyDiv = document.createElement("div");
                renderAgentMarkdownInto(bodyDiv, textVal);
                bubble.appendChild(bodyDiv);
            }
            row.appendChild(bubble);
        }

        if (hasMedia) {
            row.appendChild(buildMessageAttachmentsNode(m.attachments || [], m.unavailableMedia || []));
        }

        if (!isUser && Array.isArray(m.options) && m.options.length > 0) {
            const optsWrap = document.createElement("div");
            optsWrap.className = "msg-options";
            for (const optText of m.options) {
                const chip = document.createElement("button");
                chip.type = "button";
                chip.className = "option-chip";
                chip.textContent = optText;
                chip.addEventListener("click", () => sendMessageText(optText));
                optsWrap.appendChild(chip);
            }
            row.appendChild(optsWrap);
        }

        const meta = document.createElement("div");
        meta.className = "msg-meta";
        const timeSpan = document.createElement("span");
        timeSpan.className = "msg-time";
        timeSpan.textContent = m.optimistic
            ? (m.statusLabel || L.sending)
            : formatClockTime(m.createdAt);
        meta.appendChild(timeSpan);

        if (!m.optimistic && textVal.trim().length > 0) {
            const copyBtn = document.createElement("button");
            copyBtn.type = "button";
            copyBtn.className = "msg-copy-btn";
            const copyTitle = isUser ? L.copyMessage : L.copyMarkdown;
            copyBtn.title = copyTitle;
            copyBtn.setAttribute("aria-label", copyTitle);
            copyBtn.innerHTML = `${COPY_ICON_SVG}<span class="lh-copy-label">${escapeHtml(L.copy)}</span>`;
            copyBtn.addEventListener("click", async () => {
                const ok = await copyTextToClipboard(textVal);
                if (ok) {
                    flashCopyFeedback(copyBtn);
                }
            });
            meta.appendChild(copyBtn);
        }

        row.appendChild(meta);

        frag.appendChild(row);
    }

    els.messageList.replaceChildren(frag);
    if (stickToBottom) {
        scrollToBottom();
    }
}

hooks.renderMessages = renderMessages;

export function reconcileOptimisticMessages(incomingMessages) {
    if (state.optimisticMessages.length === 0 || incomingMessages.length === 0) {
        return;
    }

    for (const msg of incomingMessages) {
        if (msg.role !== "user") {
            continue;
        }
        const byLocalId = msg.localId
            ? state.optimisticMessages.findIndex(o => o.localId === msg.localId)
            : -1;
        if (byLocalId >= 0) {
            state.optimisticMessages.splice(byLocalId, 1);
            continue;
        }
        const incomingTrimmed = (msg.text || "").trim();
        const byText = incomingTrimmed.length > 0
            ? state.optimisticMessages.findIndex(o => (o.text || "").trim() === incomingTrimmed)
            : -1;
        if (byText >= 0) {
            state.optimisticMessages.splice(byText, 1);
        }
    }
}

export function computeAdaptiveListIntervalMs() {
    if (!appEl || appEl.dataset.configured !== "true" || isBrowserOffline()) {
        return 0;
    }

    const hasWorkingOrPending = state.sessions.some(s =>
        !s.archived && (
            s.thinking ||
            s.attentionState === "working" ||
            s.attentionState === "pending" ||
            s.attentionState === "permission" ||
            s.attentionState === "action"));
    const hasActive = state.sessions.some(s => !s.archived && s.active);

    if (document.hidden) {
        return hasWorkingOrPending ? syncCadence.bgWorkingListMs : syncCadence.bgIdleListMs;
    }
    if (hasWorkingOrPending) {
        return syncCadence.fgWorkingListMs;
    }
    return hasActive ? syncCadence.fgActiveListMs : syncCadence.fgIdleListMs;
}

export function scheduleNextListSync() {
    clearTimeout(state.listTimer);
    const offline = isBrowserOffline();
    updateOfflineUi(offline);

    if (!appEl) {
        return;
    }

    if (offline) {
        appEl.dataset.syncMode = "offline";
        appEl.dataset.listIntervalMs = "0";
        return;
    }

    appEl.dataset.syncMode = document.hidden ? "background" : "foreground";
    const intervalMs = computeAdaptiveListIntervalMs();
    appEl.dataset.listIntervalMs = String(intervalMs);
    if (intervalMs > 0) {
        state.listTimer = setTimeout(() => {
            loadSessions(true);
        }, intervalMs);
    }
}

export async function loadSessions(silent = false) {
    if (!appEl || appEl.dataset.configured !== "true") {
        syncAttentionBadges();
        if (els.sessionList) {
            els.sessionList.innerHTML = `<div class="lh-empty-hint">${escapeHtml(L.noSessions)}</div>`;
        }
        scheduleNextListSync();
        return;
    }

    if (silent && isBrowserOffline()) {
        scheduleNextListSync();
        return;
    }

    if (syncState.inFlightSessions) {
        return syncState.inFlightSessions;
    }

    syncState.inFlightSessions = (async () => {
        try {
            if (!silent) {
                showError("");
            }
            const prevModelsBySession = new Map();
            for (const existing of state.sessions) {
                if (Array.isArray(existing.availableModels) && existing.availableModels.length > 0) {
                    prevModelsBySession.set(existing.id, existing.availableModels);
                }
            }

            const listUrl = state.showArchived
                ? "/api/happier/sessions?limit=60&includeArchived=true"
                : "/api/happier/sessions?limit=60";
            const res = await apiFetch(listUrl);
            syncState.lastListSyncAt = Date.now();
            if (res.orderingMode === "updated" || res.orderingMode === "created" || res.orderingMode === "custom") {
                state.orderingMode = res.orderingMode;
            }
            if (res.workingIndicatorStyle === "pulse" || res.workingIndicatorStyle === "spinner") {
                state.workingIndicatorStyle = res.workingIndicatorStyle;
            }
            if (res.messageSendMode) {
                state.messageSendMode = res.messageSendMode;
            }
            if (res.busySteerSendPolicy) {
                state.busySteerSendPolicy = res.busySteerSendPolicy;
            }
            if (res.defaultBusySendBehavior) {
                state.defaultBusySendBehavior = res.defaultBusySendBehavior;
            }
            if (typeof res.attachmentMaxFileBytes === "number" && res.attachmentMaxFileBytes > 0) {
                state.maxAttachmentBytes = res.attachmentMaxFileBytes;
            } else {
                state.maxAttachmentBytes = MAX_ATTACHMENT_BYTES;
            }
            state.sessions = (res.sessions || []).map(raw => {
                const normalized = normalizeSession(raw);
                if (!Array.isArray(normalized.availableModels) && prevModelsBySession.has(normalized.id)) {
                    normalized.availableModels = prevModelsBySession.get(normalized.id);
                }
                if (!normalized.steerCapabilities && state.activeSession?.id === normalized.id && state.activeSession.steerCapabilities) {
                    normalized.steerCapabilities = state.activeSession.steerCapabilities;
                }
                if (!Array.isArray(normalized.configOptions) && state.activeSession?.id === normalized.id && Array.isArray(state.activeSession.configOptions)) {
                    normalized.configOptions = state.activeSession.configOptions;
                }
                if (!Array.isArray(normalized.availableSessionModes) && state.activeSession?.id === normalized.id && Array.isArray(state.activeSession.availableSessionModes)) {
                    normalized.availableSessionModes = state.activeSession.availableSessionModes;
                }
                return normalized;
            });
            renderSessionList();

            const hashSession = readHashSessionId();
            if (!state.activeSessionId && hashSession) {
                await selectSession(hashSession, false, { markRead: true });
            } else if (!state.activeSessionId && window.innerWidth >= 860 && state.sessions.length > 0) {
                // Passive desktop boot preview: show the first non-archived session without wiping its unread dot until user interacts.
                const bootTarget = state.sessions.find(s => !s.archived) || state.sessions[0];
                await selectSession(bootTarget.id, false, { markRead: false });
            } else if (state.activeSessionId) {
                const updatedActive = state.sessions.find(s => s.id === state.activeSessionId);
                if (updatedActive) {
                    const prevThinking = Boolean(state.activeSession?.thinking);
                    state.activeSession = updatedActive;
                    syncChatHeaderControls(updatedActive);
                    syncComposerSendModeBar();
                    if (prevThinking && !updatedActive.thinking) {
                        state.pendingTailRefresh = true;
                        hooks.pollDeltaSoon?.(150);
                    }
                }
            }
        } catch (err) {
            if (!silent) {
                showError(err.message);
            }
        } finally {
            syncState.inFlightSessions = null;
            scheduleNextListSync();
        }
    })();

    return syncState.inFlightSessions;
}

export async function selectSession(sessionId, pushHistory = true, options = {}) {
    if (!sessionId) {
        return;
    }

    closeAllPopovers();
    clearPendingRequestsDock();
    clearPendingQueueTray();
    const shouldMarkRead = options.markRead !== false;
    clearTimeout(state.pollTimer);
    const cached = state.sessions.find(s => s.id === sessionId);
    state.activeSessionId = sessionId;
    state.activeSession = cached || null;
    if (shouldMarkRead) {
        state.engagedSessionId = sessionId;
    }
    state.messages = [];
    state.optimisticMessages = [];
    state.latestSeq = 0;
    state.oldestSeq = null;
    state.hasOlder = false;
    state.pendingTailRefresh = false;
    state.staleStreamingPolls = 0;

    document.body.dataset.mobileView = "chat";
    updateUrlHash(sessionId, pushHistory);

    els.chatEmptyState.hidden = true;
    els.chatActiveView.hidden = false;
    hooks.syncViewportBounds?.();
    renderStagedAttachments();
    if (cached && shouldMarkRead && cached.hasUnread) {
        setSessionReadState(sessionId, "read", true);
    }

    renderSessionList();
    if (cached) {
        updateActiveSessionHeader(cached);
    }

    await fetchSessionWindow(true);
}

hooks.selectSession = selectSession;

export async function fetchSessionWindow(forceScrollBottom = false) {
    const sid = state.activeSessionId;
    if (!sid || state.loadingChat) {
        return;
    }

    state.loadingChat = true;
    try {
        showError("");
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/messages?limit=${state.messageLimit}`);
        if (state.activeSessionId !== sid) {
            return;
        }

        state.messages = res.messages || [];
        state.latestSeq = res.latestSeq || 0;
        state.oldestSeq = res.oldestSeq ?? null;
        state.hasOlder = Boolean(res.hasOlder);
        state.pendingTailRefresh = false;
        state.staleStreamingPolls = 0;
        reconcileOptimisticMessages(state.messages);
        updateActiveSessionHeader(res.session);
        syncPendingRequests(res.pendingRequests || []);
        syncPendingMessages(res.pendingMessages || []);
        renderMessages(forceScrollBottom);
    } catch (err) {
        showError(err.message);
    } finally {
        state.loadingChat = false;
        scheduleNextPoll();
    }
}

export async function loadOlderMessages() {
    const sid = state.activeSessionId;
    if (!sid || !state.oldestSeq || state.loadingChat) {
        return;
    }

    state.loadingChat = true;
    try {
        const prevHeight = els.chatScroll.scrollHeight;
        const res = await apiFetch(
            `/api/happier/sessions/${encodeURIComponent(sid)}/messages?limit=${state.messageLimit}&beforeSeq=${state.oldestSeq}`
        );
        if (state.activeSessionId !== sid) {
            return;
        }

        const older = res.messages || [];
        const existingIds = new Set(state.messages.map(m => `${m.seq}:${m.kind}`));
        const uniqueOlder = older.filter(m => !existingIds.has(`${m.seq}:${m.kind}`));
        state.messages = [...uniqueOlder, ...state.messages];
        state.oldestSeq = res.oldestSeq ?? state.oldestSeq;
        state.hasOlder = Boolean(res.hasOlder);
        renderMessages(false);
        els.chatScroll.scrollTop = Math.max(0, els.chatScroll.scrollHeight - prevHeight);
    } catch (err) {
        showError(err.message);
    } finally {
        state.loadingChat = false;
    }
}

function hasActiveStreamingMessage() {
    if (!state.messages.some(m => m.streamState === "streaming")) {
        return false;
    }
    if (state.activeSession?.thinking) {
        return true;
    }
    return Boolean(state.activeSession?.active) && state.staleStreamingPolls < 6;
}

function computeRefreshFromSeq() {
    if (hasActiveStreamingMessage()) {
        const streamingMsg = state.messages.find(m => m.streamState === "streaming" && typeof m.seq === "number" && m.seq > 0);
        if (streamingMsg) {
            return streamingMsg.seq;
        }
    }

    if (state.activeSession?.thinking || state.pendingTailRefresh) {
        for (let i = state.messages.length - 1; i >= 0; i--) {
            const m = state.messages[i];
            if (m.role === "agent" && m.kind === "message" && typeof m.seq === "number" && m.seq > 0) {
                if (state.latestSeq - m.seq <= 30) {
                    return m.seq;
                }
                break;
            }
        }
    }

    return null;
}

function messagesDiffer(existing, incoming) {
    if (!existing || !incoming) {
        return true;
    }
    return (
        existing.id !== incoming.id ||
        existing.seq !== incoming.seq ||
        existing.text !== incoming.text ||
        (existing.streamState || null) !== (incoming.streamState || null) ||
        (existing.streamSegmentLocalId || null) !== (incoming.streamSegmentLocalId || null) ||
        JSON.stringify(existing.options || []) !== JSON.stringify(incoming.options || []) ||
        JSON.stringify(existing.attachments || null) !== JSON.stringify(incoming.attachments || null) ||
        JSON.stringify(existing.unavailableMedia || null) !== JSON.stringify(incoming.unavailableMedia || null)
    );
}

function upsertIncomingMessages(incoming) {
    let changed = false;
    for (const item of incoming) {
        if (item.kind === "tools") {
            if (state.messages.some(m => m.seq === item.seq && m.kind === "tools")) {
                continue;
            }
            const last = state.messages[state.messages.length - 1];
            if (last && last.kind === "tools" && item.seq > last.seq) {
                last.tools = mergeToolLists(last.tools, item.tools);
                last.seq = item.seq;
                changed = true;
            } else {
                state.messages.push(item);
                changed = true;
            }
            continue;
        }

        let existingIdx = -1;
        if (item.role === "agent" && item.kind === "message" && item.streamSegmentLocalId) {
            existingIdx = state.messages.findIndex(
                m => m.role === "agent" && m.kind === "message" && m.streamSegmentLocalId === item.streamSegmentLocalId
            );
        }
        if (existingIdx < 0 && item.id) {
            existingIdx = state.messages.findIndex(m => m.id === item.id && m.kind === item.kind);
        }
        if (existingIdx < 0) {
            existingIdx = state.messages.findIndex(m => m.seq === item.seq && m.kind === item.kind);
        }

        if (existingIdx >= 0) {
            if (messagesDiffer(state.messages[existingIdx], item)) {
                state.messages[existingIdx] = item;
                changed = true;
            }
        } else {
            state.messages.push(item);
            changed = true;
        }
    }
    return changed;
}

export async function pollDelta() {
    const sid = state.activeSessionId;
    if (!sid || document.hidden || isBrowserOffline() || state.loadingChat) {
        scheduleNextPoll();
        return;
    }

    const prevThinking = Boolean(state.activeSession?.thinking);
    const refreshFromSeq = computeRefreshFromSeq();

    try {
        let deltaUrl = `/api/happier/sessions/${encodeURIComponent(sid)}/messages?afterSeq=${state.latestSeq}`;
        if (refreshFromSeq) {
            deltaUrl += `&refreshFromSeq=${refreshFromSeq}`;
        }
        const res = await apiFetch(deltaUrl);
        if (state.activeSessionId !== sid) {
            return;
        }

        const nowThinking = Boolean(res.session?.thinking);
        updateActiveSessionHeader(res.session);
        syncPendingRequests(res.pendingRequests || []);
        syncPendingMessages(res.pendingMessages || []);
        const incoming = res.messages || [];
        if (res.latestSeq > state.latestSeq) {
            state.latestSeq = res.latestSeq;
        }

        let changed = false;
        if (incoming.length > 0) {
            reconcileOptimisticMessages(incoming);
            changed = upsertIncomingMessages(incoming);
            if (changed) {
                state.staleStreamingPolls = 0;
                renderMessages(false);
            }
        }

        if (nowThinking) {
            state.staleStreamingPolls = 0;
        } else if (!changed && state.messages.some(m => m.streamState === "streaming")) {
            state.staleStreamingPolls += 1;
        }

        if (refreshFromSeq) {
            state.pendingTailRefresh = false;
        } else if (prevThinking && !nowThinking && state.messages.some(m => m.role === "agent" && m.kind === "message")) {
            state.pendingTailRefresh = true;
        }
    } catch {
        // Silent retry on transient mobile drops during background poll.
    } finally {
        scheduleNextPoll();
    }
}

export function scheduleNextPoll() {
    clearTimeout(state.pollTimer);
    if (!state.activeSessionId || document.hidden || isBrowserOffline()) {
        if (appEl) {
            appEl.dataset.chatPollPaused = "true";
        }
        return;
    }

    if (appEl) {
        appEl.dataset.chatPollPaused = "false";
    }
    const fast =
        state.activeSession?.thinking ||
        hasActiveStreamingMessage() ||
        state.pendingTailRefresh ||
        state.optimisticMessages.length > 0 ||
        state.pendingRequests.length > 0 ||
        state.pendingMessages.length > 0 ||
        state.activeSession?.attentionState === "permission" ||
        state.activeSession?.attentionState === "action";
    const intervalMs = state.pendingTailRefresh
        ? 400
        : fast
            ? 2500
            : state.activeSession?.active
                ? 6000
                : 15000;
    state.pollTimer = setTimeout(pollDelta, intervalMs);
}

hooks.pollDeltaSoon = (delayMs = 350) => {
    clearTimeout(state.pollTimer);
    state.pollTimer = setTimeout(pollDelta, delayMs);
};

hooks.refreshSessionsSoon = (delayMs = 600) => {
    clearTimeout(state.listTimer);
    state.listTimer = setTimeout(() => {
        loadSessions(true);
    }, delayMs);
};

hooks.refreshActiveSessionWindow = () => fetchSessionWindow(false);

export function autoGrowComposer() {
    const el = els.composerInput;
    if (!el) {
        return;
    }
    el.style.height = "auto";
    el.style.height = `${Math.min(150, el.scrollHeight)}px`;
}

hooks.autoGrowComposer = autoGrowComposer;

export async function sendComposerPayload(rawText, stagedItems = []) {
    const sid = state.activeSessionId;
    const text = String(rawText ?? "").trim();
    if (!sid || (!text && stagedItems.length === 0) || state.sending) {
        return;
    }

    state.engagedSessionId = sid;
    const activeRow = state.sessions.find(s => s.id === sid);
    if (activeRow?.hasUnread) {
        setSessionReadState(sid, "read", true);
    }

    state.sending = true;
    els.btnSendMsg.disabled = true;
    if (els.btnAttachImage) {
        els.btnAttachImage.disabled = true;
    }
    showError("");

    const localId = makeLocalId();
    const optimisticAttachments = stagedItems.map(item => ({
        name: item.name,
        path: "",
        mimeType: item.mimeType,
        sizeBytes: item.sizeBytes,
        isImage: true,
        localBlobUrl: item.previewUrl
    }));

    const optimisticItem = {
        id: `opt-${localId}`,
        localId,
        role: "user",
        kind: "message",
        text,
        attachments: optimisticAttachments.length > 0 ? optimisticAttachments : null,
        createdAt: Date.now(),
        optimistic: true,
        statusLabel: stagedItems.length > 0 ? L.uploadingImages : L.sending
    };
    state.optimisticMessages.push(optimisticItem);
    renderMessages(true);

    try {
        const uploadedAttachments = [];
        for (let i = 0; i < stagedItems.length; i++) {
            const uploaded = await uploadSingleAttachment(sid, stagedItems[i], localId);
            optimisticAttachments[i].path = uploaded.path;
            uploadedAttachments.push({
                name: uploaded.name,
                path: uploaded.path,
                mimeType: uploaded.mimeType,
                sizeBytes: uploaded.sizeBytes,
                sha256: uploaded.sha256
            });
        }

        if (uploadedAttachments.length > 0) {
            optimisticItem.statusLabel = L.sending;
            renderMessages(true);
        }

        const sendMode = resolveComposerSendMode(state.activeSession);
        const payload = { text, localId, sendMode };
        if (uploadedAttachments.length > 0) {
            payload.attachments = uploadedAttachments;
        }

        const sendRes = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/messages`, {
            method: "POST",
            body: JSON.stringify(payload)
        });
        optimisticItem.statusLabel = sendRes?.requestedAction === "steer_if_active"
            ? L.queueStatusSteering
            : L.queued;
        renderMessages(true);
        clearTimeout(state.pollTimer);
        state.pollTimer = setTimeout(pollDelta, 500);
    } catch (err) {
        const idx = state.optimisticMessages.indexOf(optimisticItem);
        if (idx >= 0) {
            state.optimisticMessages.splice(idx, 1);
        }
        renderMessages(false);

        if (text && !els.composerInput.value) {
            els.composerInput.value = text;
            autoGrowComposer();
        }
        if (stagedItems.length > 0) {
            const currentList = getStagedAttachments(sid);
            currentList.unshift(...stagedItems);
            if (state.activeSessionId === sid) {
                renderStagedAttachments();
            }
        }
        showError(err.message);
    } finally {
        state.sending = false;
        els.btnSendMsg.disabled = false;
        if (els.btnAttachImage) {
            els.btnAttachImage.disabled = false;
        }
    }
}

export async function sendMessageText(rawText) {
    await sendComposerPayload(rawText, []);
}

export function submitComposer() {
    const sid = state.activeSessionId;
    if (!sid || state.sending) {
        return;
    }
    const val = els.composerInput.value;
    const stagedList = getStagedAttachments(sid);
    if (!val.trim() && stagedList.length === 0) {
        return;
    }
    const detached = stagedList.splice(0, stagedList.length);
    els.composerInput.value = "";
    autoGrowComposer();
    renderStagedAttachments();
    sendComposerPayload(val, detached);
}

export async function abortActiveSession() {
    const sid = state.activeSessionId;
    if (!sid || state.aborting) {
        return;
    }

    state.aborting = true;
    if (state.activeSession) {
        syncChatHeaderControls(state.activeSession);
    }
    showError("");

    try {
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/abort`, {
            method: "POST",
            body: JSON.stringify({})
        });
        state.aborting = false;
        if (res?.session && state.activeSessionId === sid) {
            updateActiveSessionHeader(res.session);
            syncComposerSendModeBar();
        } else if (state.activeSession && state.activeSession.id === sid) {
            state.activeSession.thinking = false;
            if (state.activeSession.attentionState === "working") {
                state.activeSession.attentionState = "quiet";
            }
            syncChatHeaderControls(state.activeSession);
            syncComposerSendModeBar();
            renderSessionList();
        }
        clearTimeout(state.pollTimer);
        state.pollTimer = setTimeout(pollDelta, 350);
    } catch (err) {
        state.aborting = false;
        if (state.activeSession && state.activeSession.id === sid) {
            syncChatHeaderControls(state.activeSession);
        }
        showError(err.message);
    }
}

export async function toggleShowArchived() {
    closeAllPopovers();
    state.showArchived = !state.showArchived;
    syncArchivedToggleButton();

    if (!state.showArchived && state.activeSession?.archived) {
        clearTimeout(state.pollTimer);
        clearPendingRequestsDock();
        clearPendingQueueTray();
        state.activeSessionId = null;
        state.activeSession = null;
        state.engagedSessionId = null;
        document.body.dataset.mobileView = "list";
        els.chatActiveView.hidden = true;
        els.chatEmptyState.hidden = false;
        updateUrlHash(null, true);
    }

    await loadSessions(false);
}

export async function toggleSessionArchive(sessionId) {
    if (!sessionId || state.archivingSessionIds.has(sessionId)) {
        return;
    }

    const existing = state.sessions.find(x => x.id === sessionId) ||
        (state.activeSession?.id === sessionId ? state.activeSession : null);
    if (!existing) {
        return;
    }

    const nextArchived = !Boolean(existing.archived);
    state.archivingSessionIds.add(sessionId);
    showError("");

    try {
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/archive`, {
            method: "POST",
            body: JSON.stringify({ archived: nextArchived })
        });

        const updatedRaw = res?.session || {
            ...existing,
            archived: nextArchived,
            archivedAt: nextArchived ? Date.now() : null,
            active: nextArchived ? false : existing.active,
            thinking: nextArchived ? false : existing.thinking
        };
        const normalized = normalizeSession(updatedRaw);

        if (nextArchived && !state.showArchived) {
            state.sessions = state.sessions.filter(x => x.id !== sessionId);
            if (state.activeSessionId === sessionId) {
                clearTimeout(state.pollTimer);
                clearPendingRequestsDock();
                clearPendingQueueTray();
                if (window.innerWidth >= 860 && state.sessions.length > 0) {
                    renderSessionList();
                    await selectSession(state.sessions[0].id, true, { markRead: false });
                    return;
                }
                state.activeSessionId = null;
                state.activeSession = null;
                state.engagedSessionId = null;
                document.body.dataset.mobileView = "list";
                els.chatActiveView.hidden = true;
                els.chatEmptyState.hidden = false;
                updateUrlHash(null, true);
            }
            renderSessionList();
            return;
        }

        const idx = state.sessions.findIndex(x => x.id === sessionId);
        if (idx >= 0) {
            state.sessions[idx] = normalized;
        } else {
            state.sessions.push(normalized);
        }

        if (state.activeSessionId === sessionId) {
            state.activeSession = normalized;
            syncChatHeaderControls(normalized);
            if (nextArchived) {
                clearPendingRequestsDock();
                clearPendingQueueTray();
            } else {
                syncComposerSendModeBar();
            }
        }
        renderSessionList();
    } catch (err) {
        showError(err.message);
    } finally {
        state.archivingSessionIds.delete(sessionId);
    }
}

export function resumeForegroundSync(forceImmediate = false) {
    if (document.hidden || isBrowserOffline()) {
        scheduleNextPoll();
        scheduleNextListSync();
        return;
    }

    if (state.sessions.length > 0) {
        renderSessionList();
    }

    const elapsed = Date.now() - syncState.lastListSyncAt;
    if (forceImmediate || elapsed >= syncCadence.resumeDedupeMs) {
        loadSessions(true);
    } else {
        scheduleNextListSync();
    }

    if (state.activeSessionId) {
        pollDelta();
    } else {
        scheduleNextPoll();
    }
}
