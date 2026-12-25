import { appEl, els, hooks, state, syncCadence, syncState } from "./context.mjs";
import {
    copyTextToClipboard,
    flashCopyFeedback,
    readHashSessionId,
    updateOfflineUi,
    updateUrlHash
} from "./api.mjs";
import {
    closeAllPopovers,
    setFontSize,
    syncChatActionMenuState,
    syncFontSizeUi,
    syncThemeColorMeta,
    toggleChatActionMenu,
    toggleSessionInfoPopover,
    toggleTheme,
    toggleTopbarMenu
} from "./popovers.mjs";
import {
    openRenameDialog,
    renderSessionList,
    setSearchQuery,
    setSessionReadState,
    submitRenameSession,
    syncArchivedToggleButton,
    toggleSessionPin
} from "./session-list.mjs";
import { submitCustomModel, toggleModelPickerMenu } from "./model-picker.mjs";
import {
    abortActiveSession,
    autoGrowComposer,
    fetchSessionWindow,
    loadOlderMessages,
    loadSessions,
    renderMessages,
    resumeForegroundSync,
    scheduleNextListSync,
    scheduleNextPoll,
    selectSession,
    submitComposer,
    toggleSessionArchive,
    toggleShowArchived
} from "./chat-sync.mjs";
import { bindAttachmentEvents } from "./attachments.mjs";
import { clearPendingRequestsDock } from "./pending-requests.mjs";
import { bindPendingQueueEvents, clearPendingQueueTray } from "./pending-queue.mjs";
import { openSpawnDialog, submitSpawnSession, syncSpawnModelSuggestions } from "./spawn-dialog.mjs";

function bootLightHappier() {
    if (!appEl) {
        return;
    }

    // Delegated interactions inside rendered Markdown (code copy button & inline file:// badges)
    els.messageList?.addEventListener("click", async e => {
        const copyBtn = e.target.closest(".lh-code-copy");
        if (copyBtn) {
            const codeEl = copyBtn.closest(".lh-code-block")?.querySelector("pre code");
            const ok = await copyTextToClipboard(codeEl?.textContent || "");
            if (ok) {
                flashCopyFeedback(copyBtn);
            }
            return;
        }

        const fileRef = e.target.closest(".lh-file-ref");
        if (fileRef) {
            const ok = await copyTextToClipboard(fileRef.dataset.filePath || "");
            if (ok) {
                fileRef.classList.add("is-copied");
                setTimeout(() => fileRef.classList.remove("is-copied"), 1200);
            }
        }
    });

    els.messageList?.addEventListener("keydown", e => {
        if (e.key !== "Enter" && e.key !== " ") {
            return;
        }
        const fileRef = e.target.closest(".lh-file-ref");
        if (fileRef) {
            e.preventDefault();
            fileRef.click();
        }
    });

    // Progressive upgrade if @aiursoft/uistack-markdown-ui async bundle finishes loading after first paint
    const markdownScriptEl = document.getElementById("lh-markdown-ui-script");
    markdownScriptEl?.addEventListener("load", () => {
        if (state.messages.length > 0) {
            renderMessages(false);
        }
    });

    els.btnBack?.addEventListener("click", () => {
        closeAllPopovers();
        clearPendingRequestsDock();
        clearPendingQueueTray();
        document.body.dataset.mobileView = "list";
        clearTimeout(state.pollTimer);
        state.activeSessionId = null;
        state.activeSession = null;
        state.engagedSessionId = null;
        updateUrlHash(null, true);
        renderSessionList();
    });

    window.addEventListener("popstate", () => {
        closeAllPopovers();
        const sid = readHashSessionId();
        if (sid) {
            selectSession(sid, false, { markRead: true });
        } else {
            clearPendingRequestsDock();
            clearPendingQueueTray();
            document.body.dataset.mobileView = "list";
            clearTimeout(state.pollTimer);
            state.activeSessionId = null;
            state.activeSession = null;
            state.engagedSessionId = null;
            renderSessionList();
        }
    });

    els.sessionSearch?.addEventListener("input", () => {
        setSearchQuery(els.sessionSearch.value);
    });

    els.sessionSearch?.addEventListener("keydown", e => {
        if (e.key === "Escape") {
            e.preventDefault();
            setSearchQuery("");
            els.sessionSearch.blur();
        }
    });

    els.btnClearSearch?.addEventListener("click", () => {
        setSearchQuery("");
        els.sessionSearch?.focus();
    });

    document.addEventListener("keydown", e => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
            e.preventDefault();
            els.sessionSearch?.focus();
            els.sessionSearch?.select();
            return;
        }
        if (e.key === "Escape") {
            closeAllPopovers();
        }
    });

    document.addEventListener("click", e => {
        if (state.topbarMenuOpen && !e.target.closest("#topbar-menu") && !e.target.closest("#btn-topbar-menu")) {
            closeAllPopovers();
        }
        if (state.menuSessionId && !e.target.closest("#row-action-menu") && !e.target.closest(".session-action-more")) {
            closeAllPopovers();
        }
        if (state.modelMenuOpen && !e.target.closest("#model-picker-menu") && !e.target.closest("#btn-model-picker")) {
            closeAllPopovers();
        }
        if (state.infoPopoverOpen && !e.target.closest("#session-info-popover") && !e.target.closest("#btn-session-info")) {
            closeAllPopovers();
        }
        if (state.chatMenuOpen && !e.target.closest("#chat-action-menu") && !e.target.closest("#btn-chat-actions")) {
            closeAllPopovers();
        }
    });

    els.sessionList?.addEventListener("scroll", () => {
        if (state.menuSessionId) {
            closeAllPopovers();
        }
    });

    window.addEventListener("resize", () => {
        closeAllPopovers();
    });

    els.btnTopbarMenu?.addEventListener("click", e => {
        e.stopPropagation();
        toggleTopbarMenu();
    });

    els.menuBtnRename?.addEventListener("click", () => {
        const sid = state.menuSessionId;
        closeAllPopovers();
        if (sid) {
            openRenameDialog(sid);
        }
    });

    els.menuBtnPin?.addEventListener("click", () => {
        const sid = state.menuSessionId;
        closeAllPopovers();
        if (sid) {
            toggleSessionPin(sid);
        }
    });

    els.menuBtnRead?.addEventListener("click", () => {
        const sid = state.menuSessionId;
        const s = state.sessions.find(x => x.id === sid);
        closeAllPopovers();
        if (sid && s) {
            setSessionReadState(sid, s.hasUnread ? "read" : "unread", false);
        }
    });

    els.menuBtnArchive?.addEventListener("click", () => {
        const sid = state.menuSessionId;
        closeAllPopovers();
        if (sid) {
            toggleSessionArchive(sid);
        }
    });

    els.btnModelPicker?.addEventListener("click", e => {
        e.stopPropagation();
        toggleModelPickerMenu();
    });

    els.btnSessionInfo?.addEventListener("click", e => {
        e.stopPropagation();
        toggleSessionInfoPopover();
    });

    els.btnCopyInfoPath?.addEventListener("click", async () => {
        const path = state.activeSession?.path || "";
        if (path && await copyTextToClipboard(path)) {
            flashCopyFeedback(els.btnCopyInfoPath);
        }
    });

    els.btnCopyInfoId?.addEventListener("click", async () => {
        const sid = state.activeSession?.id || "";
        if (sid && await copyTextToClipboard(sid)) {
            flashCopyFeedback(els.btnCopyInfoId);
        }
    });

    els.btnChatActions?.addEventListener("click", e => {
        e.stopPropagation();
        toggleChatActionMenu();
    });

    els.chatMenuRename?.addEventListener("click", () => {
        const sid = state.activeSessionId;
        closeAllPopovers();
        if (sid) {
            openRenameDialog(sid);
        }
    });

    els.chatMenuPin?.addEventListener("click", () => {
        const sid = state.activeSessionId;
        closeAllPopovers();
        if (sid) {
            toggleSessionPin(sid);
        }
    });

    els.chatMenuRead?.addEventListener("click", () => {
        const sid = state.activeSessionId;
        const s = state.sessions.find(x => x.id === sid) || state.activeSession;
        closeAllPopovers();
        if (sid && s) {
            setSessionReadState(sid, s.hasUnread ? "read" : "unread", false);
        }
    });

    els.chatMenuRefresh?.addEventListener("click", () => {
        closeAllPopovers();
        fetchSessionWindow(false);
    });

    els.chatMenuArchive?.addEventListener("click", () => {
        const sid = state.activeSessionId;
        closeAllPopovers();
        if (sid) {
            toggleSessionArchive(sid);
        }
    });

    for (const pill of els.windowLimitPills) {
        pill.addEventListener("click", () => {
            const nextLimit = Number(pill.dataset.msgLimit || 12);
            if (!nextLimit || nextLimit === state.messageLimit) {
                closeAllPopovers();
                return;
            }
            state.messageLimit = nextLimit;
            syncChatActionMenuState(state.activeSession);
            closeAllPopovers();
            fetchSessionWindow(true);
        });
    }

    for (const pill of els.fontSizePills) {
        pill.addEventListener("click", () => {
            setFontSize(pill.dataset.fontSize);
        });
    }

    els.btnCloseRename?.addEventListener("click", () => els.renameDialog?.close());
    els.btnCancelRename?.addEventListener("click", () => els.renameDialog?.close());
    els.renameForm?.addEventListener("submit", submitRenameSession);

    els.btnCloseModel?.addEventListener("click", () => els.modelDialog?.close());
    els.btnCancelModel?.addEventListener("click", () => els.modelDialog?.close());
    els.modelForm?.addEventListener("submit", submitCustomModel);

    els.btnToggleArchived?.addEventListener("click", toggleShowArchived);
    els.btnRefreshSessions?.addEventListener("click", () => loadSessions(false));
    els.btnLoadOlder?.addEventListener("click", loadOlderMessages);
    els.btnAbortSession?.addEventListener("click", abortActiveSession);
    bindAttachmentEvents();
    bindPendingQueueEvents();

    els.composerInput?.addEventListener("input", autoGrowComposer);
    els.composerInput?.addEventListener("keydown", e => {
        if (e.key === "Enter" && (e.ctrlKey || e.metaKey) && !e.isComposing) {
            e.preventDefault();
            submitComposer();
        }
    });

    els.composerForm?.addEventListener("submit", e => {
        e.preventDefault();
        submitComposer();
    });

    els.btnNewSession?.addEventListener("click", openSpawnDialog);
    els.btnEmptyNew?.addEventListener("click", openSpawnDialog);
    els.btnCloseSpawn?.addEventListener("click", () => els.spawnDialog.close());
    els.btnCancelSpawn?.addEventListener("click", () => els.spawnDialog.close());
    els.spawnBackend?.addEventListener("change", syncSpawnModelSuggestions);
    els.spawnForm?.addEventListener("submit", submitSpawnSession);
    els.btnThemeToggle?.addEventListener("click", toggleTheme);

    let viewportSettleTimers = [];

    function syncViewportBounds() {
        const root = document.documentElement;
        const vv = window.visualViewport;
        const scale = vv && typeof vv.scale === "number" ? vv.scale : 1;
        const isPinchZoomed = scale > 1.02;

        const scrollEl = els.chatScroll;
        const wasNearBottom = Boolean(
            scrollEl &&
            !els.chatActiveView?.hidden &&
            scrollEl.scrollHeight - scrollEl.scrollTop - scrollEl.clientHeight < 90
        );

        const candidates = [window.innerHeight, root.clientHeight];
        if (!isPinchZoomed && vv && vv.height > 0) {
            candidates.push(vv.height);
        }
        const validHeights = candidates.filter(v => Number.isFinite(v) && v > 120);
        if (validHeights.length > 0) {
            const targetH = Math.floor(Math.min(...validHeights));
            const targetTop = !isPinchZoomed && vv ? Math.max(0, Math.floor(vv.offsetTop || 0)) : 0;
            root.style.setProperty("--lh-vv-height", `${targetH}px`);
            root.style.setProperty("--lh-vv-top", `${targetTop}px`);
        } else {
            root.style.removeProperty("--lh-vv-height");
            root.style.removeProperty("--lh-vv-top");
        }

        if (!isPinchZoomed && document.body.classList.contains("lh-has-shell") && (window.scrollY !== 0 || window.scrollX !== 0)) {
            window.scrollTo(0, 0);
        }

        if (wasNearBottom && scrollEl) {
            scrollEl.scrollTop = scrollEl.scrollHeight;
        }
    }

    function scheduleViewportSync() {
        syncViewportBounds();
        for (const t of viewportSettleTimers) {
            clearTimeout(t);
        }
        viewportSettleTimers = [
            setTimeout(syncViewportBounds, 120),
            setTimeout(syncViewportBounds, 360)
        ];
    }

    hooks.syncViewportBounds = scheduleViewportSync;

    window.addEventListener("resize", syncViewportBounds);
    window.addEventListener("orientationchange", scheduleViewportSync);
    window.visualViewport?.addEventListener("resize", syncViewportBounds);
    window.visualViewport?.addEventListener("scroll", syncViewportBounds);
    els.composerInput?.addEventListener("focus", scheduleViewportSync);
    els.composerInput?.addEventListener("blur", scheduleViewportSync);

    document.addEventListener("visibilitychange", () => {
        if (document.hidden) {
            clearTimeout(state.pollTimer);
            appEl.dataset.chatPollPaused = "true";
            scheduleNextListSync();
        } else {
            scheduleViewportSync();
            resumeForegroundSync(false);
        }
    });

    window.addEventListener("pageshow", e => {
        scheduleViewportSync();
        if (e.persisted) {
            resumeForegroundSync(true);
        }
    });

    window.addEventListener("focus", () => {
        scheduleViewportSync();
        if (!document.hidden && Date.now() - syncState.lastListSyncAt >= syncCadence.fgWorkingListMs) {
            resumeForegroundSync(false);
        }
    });

    window.addEventListener("online", () => {
        updateOfflineUi(false);
        resumeForegroundSync(true);
    });

    window.addEventListener("offline", () => {
        clearTimeout(state.pollTimer);
        clearTimeout(state.listTimer);
        appEl.dataset.chatPollPaused = "true";
        scheduleNextListSync();
    });

    // Initial boot
    scheduleViewportSync();
    syncThemeColorMeta(document.documentElement.dataset.theme || "dark");
    syncFontSizeUi(document.documentElement.dataset.fontSize || "sm");
    syncArchivedToggleButton();
    scheduleNextPoll();
    loadSessions(false);
}

bootLightHappier();
