import { els, hooks, L, state } from "./context.mjs";
import { apiFetch, showError } from "./api.mjs";

function mapDefaultBehaviorToSendMode(behavior) {
    if (behavior === "interrupt") {
        return "interrupt";
    }
    if (behavior === "wait_for_turn") {
        return "queue";
    }
    return "steer";
}

export function isInFlightSteerAvailable(session) {
    if (!session || !session.active || session.archived) {
        return false;
    }
    const caps = session.steerCapabilities;
    if (!caps) {
        return true;
    }
    if (caps.controlledByUser) {
        return false;
    }
    return Boolean(caps.inFlightSteerSupported && caps.inFlightSteerAvailable);
}

function getSteerUnavailableHint(session) {
    const caps = session?.steerCapabilities;
    if (!caps) {
        return "";
    }
    if (caps.controlledByUser || caps.inFlightSteerUnavailableReason === "controlled_by_user") {
        return L.steerUnavailableLocal;
    }
    if (!caps.inFlightSteerSupported || !caps.inFlightSteerAvailable) {
        return L.steerUnavailableGeneric;
    }
    return "";
}

export function isSessionBusy(session) {
    if (!session || !session.active || session.archived) {
        return false;
    }
    return Boolean(
        session.thinking ||
        session.attentionState === "working" ||
        session.latestTurnStatus === "running"
    );
}

export function resolveComposerSendMode(session) {
    if (!session || !session.active || session.archived) {
        return "auto";
    }
    const busyOrHasQueue = isSessionBusy(session) || state.pendingMessages.length > 0;
    if (!busyOrHasQueue) {
        return "auto";
    }

    const explicit = state.sendModeBySession.get(session.id);
    let desired = explicit || mapDefaultBehaviorToSendMode(state.defaultBusySendBehavior);
    if (desired === "steer" && !isInFlightSteerAvailable(session)) {
        desired = "queue";
    }
    return desired;
}

export function syncComposerSendModeBar() {
    const bar = els.composerModeBar;
    if (!bar) {
        return;
    }

    const session = state.activeSession;
    const showBar = Boolean(
        session &&
        session.active &&
        !session.archived &&
        (isSessionBusy(session) || state.pendingMessages.length > 0)
    );

    bar.hidden = !showBar;
    if (!showBar) {
        return;
    }

    const steerAvailable = isInFlightSteerAvailable(session);
    const steerHint = getSteerUnavailableHint(session);
    const activeMode = resolveComposerSendMode(session);

    for (const pill of els.composerModePills) {
        const mode = pill.dataset.sendMode;
        const disabled = mode === "steer" && !steerAvailable;
        pill.disabled = disabled;
        const isActive = !disabled && mode === activeMode;
        pill.classList.toggle("is-active", isActive);
        pill.setAttribute("aria-pressed", isActive ? "true" : "false");
        if (mode === "steer") {
            pill.title = disabled ? steerHint : "";
        }
    }

    if (els.composerModeHint) {
        const showHint = !steerAvailable && Boolean(steerHint);
        els.composerModeHint.hidden = !showHint;
        els.composerModeHint.textContent = showHint ? steerHint : "";
    }
}

export function setSessionComposerSendMode(mode) {
    const sid = state.activeSessionId;
    if (!sid || !["steer", "queue", "interrupt"].includes(mode)) {
        return;
    }
    if (mode === "steer" && !isInFlightSteerAvailable(state.activeSession)) {
        return;
    }
    state.sendModeBySession.set(sid, mode);
    syncComposerSendModeBar();
}

export function bindPendingQueueEvents() {
    for (const pill of els.composerModePills) {
        pill.addEventListener("click", () => {
            setSessionComposerSendMode(pill.dataset.sendMode);
        });
    }
}

function computePendingQueueFingerprint(items) {
    if (!Array.isArray(items) || items.length === 0) {
        return "";
    }
    const steerAvail = isInFlightSteerAvailable(state.activeSession);
    const busy = isSessionBusy(state.activeSession);
    return JSON.stringify({
        s: steerAvail,
        b: busy,
        ed: state.editingPendingLocalId || "",
        items: items.map(item => ({
            id: item.localId,
            t: item.text || "",
            st: item.status || "queued",
            ds: item.deliveryState || "",
            br: item.deliveryBlockedReason || "",
            ra: item.requestedAction || "enqueue",
            att: Array.isArray(item.attachments) ? item.attachments.length : 0,
            df: Boolean(item.decryptFailed),
            busy: state.busyPendingLocalIds.has(item.localId)
        }))
    });
}

export function clearPendingQueueTray() {
    state.pendingMessages = [];
    state.pendingQueueFingerprint = "";
    state.busyPendingLocalIds.clear();
    state.editingPendingLocalId = null;
    state.editingPendingDraft = "";
    if (els.pendingQueueTray) {
        els.pendingQueueTray.hidden = true;
        els.pendingQueueTray.replaceChildren();
    }
    syncComposerSendModeBar();
}

export function syncPendingMessages(rawItems, forceRender = false) {
    const normalized = Array.isArray(rawItems)
        ? rawItems.filter(item => item && typeof item.localId === "string" && item.localId.length > 0)
        : [];

    if (state.editingPendingLocalId && !normalized.some(i => i.localId === state.editingPendingLocalId)) {
        state.editingPendingLocalId = null;
        state.editingPendingDraft = "";
    }

    // Deduplicate optimistic bubbles that are now persisted on the server pending queue.
    if (state.optimisticMessages.length > 0 && normalized.length > 0) {
        const pendingIds = new Set(normalized.map(i => i.localId));
        const beforeCount = state.optimisticMessages.length;
        state.optimisticMessages = state.optimisticMessages.filter(o => !o.localId || !pendingIds.has(o.localId));
        if (state.optimisticMessages.length !== beforeCount) {
            hooks.renderMessages?.(false);
        }
    }

    state.pendingMessages = normalized;
    syncComposerSendModeBar();

    const nextFp = computePendingQueueFingerprint(normalized);
    if (!forceRender && nextFp === state.pendingQueueFingerprint) {
        if (els.pendingQueueTray) {
            els.pendingQueueTray.hidden = normalized.length === 0;
        }
        return;
    }

    state.pendingQueueFingerprint = nextFp;
    renderPendingQueueTray();
}

function formatBlockedReason(rawReason) {
    if (!rawReason) {
        return "";
    }
    if (rawReason === "steering_unavailable") {
        return L.blockedSteeringUnavailable;
    }
    return rawReason.replace(/_/g, " ");
}

function getPendingStatusBadge(item) {
    if (item.deliveryState === "blocked") {
        return { label: L.queueStatusBlocked, cls: "is-blocked" };
    }
    if (item.deliveryState === "delivering") {
        return { label: L.queueStatusDelivering, cls: "is-delivering" };
    }
    if (item.requestedAction === "steer_now" || item.requestedAction === "steer_if_active") {
        return { label: L.queueStatusSteering, cls: "is-steering" };
    }
    if (item.requestedAction === "send_now") {
        return { label: L.queueStatusSendNow, cls: "is-send-now" };
    }
    return { label: L.queueStatusQueued, cls: "is-queued" };
}

async function runPendingMutation(localId, mutator) {
    const sid = state.activeSessionId;
    if (!sid || !localId || state.busyPendingLocalIds.has(localId)) {
        return;
    }

    state.busyPendingLocalIds.add(localId);
    state.pendingQueueFingerprint = computePendingQueueFingerprint(state.pendingMessages);
    showError("");
    renderPendingQueueTray();

    try {
        const res = await mutator(sid);
        state.busyPendingLocalIds.delete(localId);
        if (state.activeSessionId !== sid) {
            return;
        }

        if (state.editingPendingLocalId === localId) {
            state.editingPendingLocalId = null;
            state.editingPendingDraft = "";
        }

        if (Array.isArray(res?.pendingMessages)) {
            syncPendingMessages(res.pendingMessages, true);
        }
        hooks.pollDeltaSoon?.(350);
        hooks.refreshSessionsSoon?.(700);
    } catch (err) {
        state.busyPendingLocalIds.delete(localId);
        showError(err.message);
        if (state.activeSessionId !== sid) {
            return;
        }
        if (err.status === 404 || err.status === 409) {
            hooks.pollDeltaSoon?.(150);
        }
        state.pendingQueueFingerprint = computePendingQueueFingerprint(state.pendingMessages);
        renderPendingQueueTray();
    }
}

export function renderPendingQueueTray() {
    const tray = els.pendingQueueTray;
    if (!tray) {
        return;
    }

    const items = state.pendingMessages;
    if (!Array.isArray(items) || items.length === 0) {
        tray.hidden = true;
        tray.replaceChildren();
        return;
    }

    const session = state.activeSession;
    const steerAvailable = isInFlightSteerAvailable(session);
    const sessionBusy = isSessionBusy(session);

    const inner = document.createElement("div");
    inner.className = "lh-queue-inner";

    const header = document.createElement("div");
    header.className = "lh-queue-header";

    const countWrap = document.createElement("span");
    countWrap.className = "lh-queue-count";
    const headingSpan = document.createElement("span");
    headingSpan.textContent = L.queueHeading;
    const countBadge = document.createElement("span");
    countBadge.className = "lh-queue-count-badge";
    countBadge.textContent = String(items.length);
    countWrap.appendChild(headingSpan);
    countWrap.appendChild(countBadge);
    header.appendChild(countWrap);
    inner.appendChild(header);

    for (const item of items) {
        const isBusy = state.busyPendingLocalIds.has(item.localId);
        const isBlocked = item.deliveryState === "blocked";
        const isDelivering = item.deliveryState === "delivering";
        const isEditing = state.editingPendingLocalId === item.localId;

        const card = document.createElement("div");
        card.className = `lh-queue-item${isBlocked ? " is-blocked" : ""}${isDelivering ? " is-delivering" : ""}${isBusy ? " is-busy" : ""}`;
        card.dataset.localId = item.localId;
        card.dataset.deliveryState = item.deliveryState || "";
        card.dataset.requestedAction = item.requestedAction || "enqueue";

        const top = document.createElement("div");
        top.className = "lh-queue-item-top";

        const badgeInfo = getPendingStatusBadge(item);
        const pill = document.createElement("span");
        pill.className = `lh-queue-pill ${badgeInfo.cls}`;
        pill.textContent = badgeInfo.label;

        if (!isEditing) {
            const textEl = document.createElement("div");
            textEl.className = `lh-queue-item-text${item.decryptFailed ? " is-muted" : ""}`;
            const attCount = Array.isArray(item.attachments) ? item.attachments.length : 0;
            const previewText = item.decryptFailed
                ? L.queueDecryptFailed
                : (item.text || (attCount > 0 ? `[${attCount} image(s)]` : ""));
            textEl.textContent = previewText;
            top.appendChild(textEl);
            top.appendChild(pill);
            card.appendChild(top);
        } else {
            top.appendChild(pill);
            card.appendChild(top);
        }

        if (isBlocked && item.deliveryBlockedReason) {
            const reasonEl = document.createElement("div");
            reasonEl.className = "lh-queue-reason";
            reasonEl.textContent = formatBlockedReason(item.deliveryBlockedReason);
            card.appendChild(reasonEl);
        }

        if (isEditing) {
            const editWrap = document.createElement("div");
            editWrap.className = "lh-queue-edit-wrap";

            const textarea = document.createElement("textarea");
            textarea.className = "lh-textarea lh-queue-edit-input";
            textarea.maxLength = 65536;
            textarea.value = state.editingPendingDraft;
            textarea.disabled = isBusy;
            textarea.addEventListener("input", () => {
                state.editingPendingDraft = textarea.value;
            });
            textarea.addEventListener("keydown", e => {
                if (e.key === "Escape") {
                    e.preventDefault();
                    state.editingPendingLocalId = null;
                    state.editingPendingDraft = "";
                    state.pendingQueueFingerprint = computePendingQueueFingerprint(state.pendingMessages);
                    renderPendingQueueTray();
                } else if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
                    e.preventDefault();
                    const nextText = state.editingPendingDraft.trim();
                    if (nextText) {
                        runPendingMutation(item.localId, sid =>
                            apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}`, {
                                method: "PATCH",
                                body: JSON.stringify({ text: nextText })
                            })
                        );
                    }
                }
            });
            editWrap.appendChild(textarea);

            const editActions = document.createElement("div");
            editActions.className = "lh-queue-actions";

            const saveBtn = document.createElement("button");
            saveBtn.type = "button";
            saveBtn.className = "lh-queue-btn lh-queue-btn-primary";
            saveBtn.dataset.queueAction = "save_edit";
            saveBtn.disabled = isBusy;
            saveBtn.textContent = isBusy ? L.saving : L.save;
            saveBtn.addEventListener("click", () => {
                const nextText = state.editingPendingDraft.trim();
                if (!nextText) {
                    return;
                }
                runPendingMutation(item.localId, sid =>
                    apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}`, {
                        method: "PATCH",
                        body: JSON.stringify({ text: nextText })
                    })
                );
            });
            editActions.appendChild(saveBtn);

            const cancelBtn = document.createElement("button");
            cancelBtn.type = "button";
            cancelBtn.className = "lh-queue-btn";
            cancelBtn.dataset.queueAction = "cancel_edit";
            cancelBtn.disabled = isBusy;
            cancelBtn.textContent = L.queueActionCancel;
            cancelBtn.addEventListener("click", () => {
                state.editingPendingLocalId = null;
                state.editingPendingDraft = "";
                state.pendingQueueFingerprint = computePendingQueueFingerprint(state.pendingMessages);
                renderPendingQueueTray();
            });
            editActions.appendChild(cancelBtn);

            editWrap.appendChild(editActions);
            card.appendChild(editWrap);
        } else {
            const actions = document.createElement("div");
            actions.className = "lh-queue-actions";

            if (isBlocked) {
                const retryBtn = document.createElement("button");
                retryBtn.type = "button";
                retryBtn.className = "lh-queue-btn lh-queue-btn-primary";
                retryBtn.dataset.queueAction = "send_as_new";
                retryBtn.disabled = isBusy;
                retryBtn.textContent = L.queueActionRetry;
                retryBtn.addEventListener("click", () => {
                    runPendingMutation(item.localId, sid =>
                        apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}/recover`, {
                            method: "POST",
                            body: JSON.stringify({ action: "send_as_new" })
                        })
                    );
                });
                actions.appendChild(retryBtn);

                const dismissBtn = document.createElement("button");
                dismissBtn.type = "button";
                dismissBtn.className = "lh-queue-btn lh-queue-btn-danger";
                dismissBtn.dataset.queueAction = "dismiss";
                dismissBtn.disabled = isBusy;
                dismissBtn.textContent = L.dismiss;
                dismissBtn.addEventListener("click", () => {
                    runPendingMutation(item.localId, sid =>
                        apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}/recover`, {
                            method: "POST",
                            body: JSON.stringify({ action: "dismiss" })
                        })
                    );
                });
                actions.appendChild(dismissBtn);
            } else if (!isDelivering) {
                if (session?.active && steerAvailable && item.requestedAction === "enqueue") {
                    const steerBtn = document.createElement("button");
                    steerBtn.type = "button";
                    steerBtn.className = "lh-queue-btn lh-queue-btn-primary";
                    steerBtn.dataset.queueAction = "steer_now";
                    steerBtn.disabled = isBusy;
                    steerBtn.textContent = L.queueActionSteer;
                    steerBtn.addEventListener("click", () => {
                        runPendingMutation(item.localId, sid =>
                            apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}/action`, {
                                method: "PATCH",
                                body: JSON.stringify({ action: "steer_now" })
                            })
                        );
                    });
                    actions.appendChild(steerBtn);
                }

                if (sessionBusy) {
                    const interruptBtn = document.createElement("button");
                    interruptBtn.type = "button";
                    interruptBtn.className = "lh-queue-btn lh-queue-btn-warn";
                    interruptBtn.dataset.queueAction = "interrupt_and_run";
                    interruptBtn.disabled = isBusy;
                    interruptBtn.textContent = L.queueActionInterrupt;
                    interruptBtn.addEventListener("click", () => {
                        runPendingMutation(item.localId, sid =>
                            apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}/interrupt-and-run`, {
                                method: "POST",
                                body: JSON.stringify({})
                            })
                        );
                    });
                    actions.appendChild(interruptBtn);
                }

                if (!item.decryptFailed) {
                    const editBtn = document.createElement("button");
                    editBtn.type = "button";
                    editBtn.className = "lh-queue-btn";
                    editBtn.dataset.queueAction = "edit";
                    editBtn.disabled = isBusy;
                    editBtn.textContent = L.queueActionEdit;
                    editBtn.addEventListener("click", () => {
                        state.editingPendingLocalId = item.localId;
                        state.editingPendingDraft = item.text || "";
                        state.pendingQueueFingerprint = computePendingQueueFingerprint(state.pendingMessages);
                        renderPendingQueueTray();
                        const inputEl = tray.querySelector(".lh-queue-edit-input");
                        inputEl?.focus();
                    });
                    actions.appendChild(editBtn);
                }

                const removeBtn = document.createElement("button");
                removeBtn.type = "button";
                removeBtn.className = "lh-queue-btn lh-queue-btn-danger";
                removeBtn.dataset.queueAction = "delete";
                removeBtn.disabled = isBusy;
                removeBtn.textContent = L.queueActionRemove;
                removeBtn.addEventListener("click", () => {
                    runPendingMutation(item.localId, sid =>
                        apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/pending/${encodeURIComponent(item.localId)}`, {
                            method: "DELETE"
                        })
                    );
                });
                actions.appendChild(removeBtn);
            }

            if (actions.childElementCount > 0) {
                card.appendChild(actions);
            }
        }

        inner.appendChild(card);
    }

    tray.replaceChildren(inner);
    tray.hidden = false;
}
