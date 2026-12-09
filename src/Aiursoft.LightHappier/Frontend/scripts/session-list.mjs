import { els, hooks, L, MORE_ICON_SVG, state } from "./context.mjs";
import { apiFetch, compactPath, escapeHtml, showError } from "./api.mjs";
import { renderAgentIconSvg, renderAttentionIndicatorHtml, syncAttentionBadges } from "./badges.mjs";
import { applyLocalReadState, normalizeSession, sortSessionsInPlace } from "./session-model.mjs";
import { closeAllPopovers, syncChatHeaderControls } from "./popovers.mjs";

export function renderSessionList() {
    sortSessionsInPlace();
    syncAttentionBadges();

    const q = state.filterQuery.trim().toLowerCase();
    const filtered = q
        ? state.sessions.filter(s =>
            (s.title || "").toLowerCase().includes(q) ||
            (s.path || "").toLowerCase().includes(q) ||
            (s.backend || "").toLowerCase().includes(q) ||
            (s.host || "").toLowerCase().includes(q))
        : state.sessions;

    if (filtered.length === 0) {
        els.sessionList.innerHTML = `<div class="lh-empty-hint">${escapeHtml(L.noSessions)}</div>`;
        return;
    }

    const sections = [
        { key: "pinned", label: L.sectionPinned, items: [] },
        { key: "active", label: L.sectionActive, items: [] },
        { key: "inactive", label: L.sectionInactive, items: [] },
        { key: "archived", label: L.sectionArchived, items: [] }
    ];

    for (const s of filtered) {
        if (s.section === "pinned") {
            sections[0].items.push(s);
        } else if (s.section === "active") {
            sections[1].items.push(s);
        } else if (s.section === "archived") {
            sections[3].items.push(s);
        } else {
            sections[2].items.push(s);
        }
    }

    const frag = document.createDocumentFragment();
    for (const sec of sections) {
        if (sec.items.length === 0) {
            continue;
        }

        const hdr = document.createElement("div");
        hdr.className = "lh-section-header";
        hdr.dataset.sectionHeader = sec.key;
        hdr.textContent = sec.label;
        frag.appendChild(hdr);

        for (const s of sec.items) {
            const isQuiet = (s.attentionState || "quiet") === "quiet";
            const row = document.createElement("div");
            row.className = `session-item ${isQuiet ? "is-quiet" : "is-emphasized"}${s.archived ? " is-archived" : ""}${s.id === state.activeSessionId ? " is-selected" : ""}${s.id === state.menuSessionId ? " is-menu-open" : ""}`;
            row.setAttribute("role", "listitem");
            row.tabIndex = 0;
            row.dataset.sessionId = s.id;
            row.dataset.section = s.section;
            row.dataset.attention = s.attentionState || "quiet";
            row.dataset.pinned = s.pinned ? "true" : "false";
            row.dataset.archived = s.archived ? "true" : "false";

            const badges = [];
            if (s.pendingAttentionCount > 0) {
                badges.push(`<span class="lh-pill lh-pill-warn">!${s.pendingAttentionCount}</span>`);
            } else if (s.pendingCount > 0) {
                badges.push(`<span class="lh-pill">${escapeHtml(L.queued)} ${s.pendingCount}</span>`);
            }

            const subText = compactPath(s.path) || s.host || s.id;

            row.innerHTML = `
                <span class="session-agent-icon" title="${escapeHtml(s.backend || "agent")}">${renderAgentIconSvg(s.backend)}</span>
                <div class="session-main">
                    <span class="session-title">${escapeHtml(s.title || s.id)}</span>
                    <div class="session-row-sub">
                        <span class="session-path">${escapeHtml(subText)}</span>
                        ${badges.join("")}
                    </div>
                </div>
                <div class="session-tail">
                    <div class="session-actions">
                        <button type="button"
                                class="session-action-btn session-action-more"
                                title="${escapeHtml(L.moreActions)}"
                                aria-label="${escapeHtml(L.moreActions)}">${MORE_ICON_SVG}</button>
                    </div>
                    <span class="session-indicator-slot">${renderAttentionIndicatorHtml(s)}</span>
                </div>
            `;

            const moreBtn = row.querySelector(".session-action-more");

            moreBtn?.addEventListener("click", e => {
                e.stopPropagation();
                const rect = moreBtn.getBoundingClientRect();
                openActionMenu(s.id, rect.right, rect.bottom + 4);
            });

            row.addEventListener("contextmenu", e => {
                e.preventDefault();
                openActionMenu(s.id, e.clientX, e.clientY);
            });

            row.addEventListener("click", e => {
                if (e.target.closest(".session-actions")) {
                    return;
                }
                closeAllPopovers();
                if (state.activeSessionId === s.id) {
                    state.engagedSessionId = s.id;
                    if (s.hasUnread) {
                        setSessionReadState(s.id, "read", true);
                    }
                    return;
                }
                hooks.selectSession?.(s.id, true, { markRead: true });
            });

            row.addEventListener("keydown", e => {
                if (e.target !== row) {
                    return;
                }
                if (e.key === "Enter" || e.key === " ") {
                    e.preventDefault();
                    closeAllPopovers();
                    hooks.selectSession?.(s.id, true, { markRead: true });
                }
            });

            frag.appendChild(row);
        }
    }

    els.sessionList.replaceChildren(frag);
}

hooks.renderSessionList = renderSessionList;

export function openActionMenu(sessionId, anchorX, anchorY) {
    const s = state.sessions.find(x => x.id === sessionId);
    if (!s || !els.rowActionMenu) {
        return;
    }

    if (state.menuSessionId === sessionId && !els.rowActionMenu.hidden) {
        closeAllPopovers();
        return;
    }

    closeAllPopovers("row");
    state.menuSessionId = sessionId;
    if (els.menuBtnPin) {
        els.menuBtnPin.hidden = Boolean(s.archived);
    }
    if (els.menuLabelPin) {
        els.menuLabelPin.textContent = s.pinned ? L.unpinSession : L.pinSession;
    }
    if (els.menuBtnRead) {
        els.menuBtnRead.hidden = Boolean(s.archived);
    }
    if (els.menuLabelRead) {
        els.menuLabelRead.textContent = s.hasUnread ? L.markRead : L.markUnread;
    }
    if (els.menuLabelArchive) {
        els.menuLabelArchive.textContent = s.archived ? L.unarchiveSession : L.archiveSession;
    }
    if (els.menuBtnArchive) {
        els.menuBtnArchive.disabled = state.archivingSessionIds.has(s.id);
    }

    els.rowActionMenu.hidden = false;
    const menuWidth = els.rowActionMenu.offsetWidth || 184;
    const menuHeight = els.rowActionMenu.offsetHeight || 118;
    const left = Math.max(8, Math.min(window.innerWidth - menuWidth - 8, anchorX - menuWidth + 16));
    const top = Math.max(8, Math.min(window.innerHeight - menuHeight - 8, anchorY));
    els.rowActionMenu.style.left = `${left}px`;
    els.rowActionMenu.style.top = `${top}px`;
    renderSessionList();
}

export async function setSessionReadState(sessionId, targetState, silent = false) {
    const s = state.sessions.find(x => x.id === sessionId);
    if (targetState === "read" && s) {
        const alreadyMarkedSeq = state.markedReadSeq.get(sessionId);
        if (!s.hasUnread && alreadyMarkedSeq === s.seq) {
            return;
        }
        state.markedReadSeq.set(sessionId, s.seq || 0);
    } else if (targetState === "unread") {
        state.markedReadSeq.delete(sessionId);
    }

    if (s) {
        applyLocalReadState(s, targetState);
        if (state.activeSession && state.activeSession.id === sessionId) {
            state.activeSession = s;
            syncChatHeaderControls(s);
        }
        renderSessionList();
    }

    try {
        await apiFetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/read-state`, {
            method: "POST",
            body: JSON.stringify({ state: targetState })
        });
    } catch (err) {
        if (!silent) {
            showError(err.message);
        }
    }
}

export async function toggleSessionPin(sessionId) {
    const s = state.sessions.find(x => x.id === sessionId);
    if (!s) {
        return;
    }

    const prevPinned = Boolean(s.pinned);
    const prevOrder = s.pinnedOrder;
    const prevSection = s.section;
    const nextPinned = !prevPinned;

    s.pinned = nextPinned;
    if (nextPinned) {
        const maxOrder = state.sessions
            .filter(x => x.pinned && x.id !== sessionId && typeof x.pinnedOrder === "number")
            .reduce((acc, x) => Math.max(acc, x.pinnedOrder), -1);
        s.pinnedOrder = maxOrder + 1;
        s.section = "pinned";
    } else {
        s.pinnedOrder = null;
        s.section = s.active ? "active" : "inactive";
    }

    if (state.activeSession && state.activeSession.id === sessionId) {
        state.activeSession = s;
        syncChatHeaderControls(s);
    }
    renderSessionList();

    try {
        showError("");
        await apiFetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/pin`, {
            method: "POST",
            body: JSON.stringify({ pinned: nextPinned })
        });
    } catch (err) {
        s.pinned = prevPinned;
        s.pinnedOrder = prevOrder;
        s.section = prevSection;
        if (state.activeSession && state.activeSession.id === sessionId) {
            syncChatHeaderControls(s);
        }
        renderSessionList();
        showError(err.message);
    }
}

export function openRenameDialog(sessionId) {
    const s = state.sessions.find(x => x.id === sessionId) ||
        (state.activeSession?.id === sessionId ? state.activeSession : null);
    if (!s || !els.renameDialog || !els.renameTitleInput) {
        return;
    }

    closeAllPopovers();
    state.renameSessionId = sessionId;
    els.renameTitleInput.value = s.title || "";
    showError("");
    els.renameDialog.showModal();
    els.renameTitleInput.focus();
    els.renameTitleInput.select();
}

export async function submitRenameSession(e) {
    e.preventDefault();
    const sid = state.renameSessionId;
    const newTitle = (els.renameTitleInput?.value || "").trim();
    if (!sid || !newTitle) {
        return;
    }

    els.btnSubmitRename.disabled = true;
    els.btnSubmitRename.textContent = L.saving;
    showError("");

    try {
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/rename`, {
            method: "POST",
            body: JSON.stringify({ title: newTitle })
        });

        const appliedTitle = res?.title || newTitle;
        const s = state.sessions.find(x => x.id === sid);
        if (s) {
            s.title = appliedTitle;
        }
        if (state.activeSession && state.activeSession.id === sid) {
            state.activeSession.title = appliedTitle;
            els.chatTitle.textContent = appliedTitle;
        }
        els.renameDialog.close();
        renderSessionList();
    } catch (err) {
        showError(err.message);
    } finally {
        els.btnSubmitRename.disabled = false;
        els.btnSubmitRename.textContent = L.save;
    }
}

export function syncArchivedToggleButton() {
    if (!els.btnToggleArchived) {
        return;
    }
    const active = Boolean(state.showArchived);
    els.btnToggleArchived.classList.toggle("is-active", active);
    els.btnToggleArchived.setAttribute("aria-pressed", active ? "true" : "false");
    const label = active ? L.hideArchived : L.showArchived;
    els.btnToggleArchived.title = label;
    els.btnToggleArchived.setAttribute("aria-label", label);
}

export function updateActiveSessionHeader(rawSession) {
    if (!rawSession) {
        return;
    }

    const idx = state.sessions.findIndex(x => x.id === rawSession.id);
    let merged = normalizeSession(rawSession);
    if (idx >= 0) {
        const prev = state.sessions[idx];
        if (rawSession.pinned === undefined) {
            merged.pinned = !merged.archived && prev.pinned;
            merged.pinnedOrder = merged.pinned ? prev.pinnedOrder : null;
            merged.section = merged.archived ? "archived" : (merged.pinned ? "pinned" : (merged.active ? "active" : "inactive"));
        }
        if (!Array.isArray(rawSession.availableModels) && Array.isArray(prev.availableModels)) {
            merged.availableModels = prev.availableModels;
        }
        if (merged.archived && !state.showArchived) {
            state.sessions.splice(idx, 1);
        } else {
            state.sessions[idx] = merged;
        }
    } else {
        if (!Array.isArray(merged.availableModels) &&
            state.activeSession?.id === merged.id &&
            Array.isArray(state.activeSession.availableModels)) {
            merged.availableModels = state.activeSession.availableModels;
        }
        if (!merged.archived || state.showArchived) {
            state.sessions.unshift(merged);
        }
    }

    if (state.engagedSessionId === merged.id && !document.hidden && merged.hasUnread) {
        setSessionReadState(merged.id, "read", true);
        merged = state.sessions.find(x => x.id === merged.id) || merged;
    }

    state.activeSession = merged;
    syncChatHeaderControls(merged);
    renderSessionList();
}

export function setSearchQuery(nextVal) {
    state.filterQuery = nextVal;
    if (els.sessionSearch && els.sessionSearch.value !== nextVal) {
        els.sessionSearch.value = nextVal;
    }
    if (els.btnClearSearch) {
        els.btnClearSearch.hidden = !nextVal;
    }
    renderSessionList();
}
