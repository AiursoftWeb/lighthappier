import { els, hooks, L, state } from "./context.mjs";
import { formatTransferredBytes } from "./api.mjs";
import { formatSessionStatusLabel, renderHeaderIndicatorHtml } from "./badges.mjs";
import { resolveAvailableModels } from "./session-model.mjs";

const VALID_FONT_SIZES = new Set(["xs", "sm", "md", "lg", "xl"]);

export function normalizeFontSize(size) {
    const val = String(size || "").trim().toLowerCase();
    return VALID_FONT_SIZES.has(val) ? val : "sm";
}

export function syncFontSizeUi(size) {
    const normalized = normalizeFontSize(size ?? document.documentElement.dataset.fontSize);
    for (const pill of els.fontSizePills) {
        const val = pill.dataset.fontSize || "";
        const active = val === normalized;
        pill.classList.toggle("is-active", active);
        pill.setAttribute("aria-pressed", active ? "true" : "false");
    }
}

export function positionFloatingMenu(menuEl, anchorRect, alignRight = true) {
    if (!menuEl || !anchorRect) {
        return;
    }
    const menuWidth = menuEl.offsetWidth || 200;
    const menuHeight = menuEl.offsetHeight || 160;
    const desiredLeft = alignRight ? anchorRect.right - menuWidth : anchorRect.left;
    const left = Math.max(8, Math.min(window.innerWidth - menuWidth - 8, desiredLeft));
    const top = Math.max(8, Math.min(window.innerHeight - menuHeight - 8, anchorRect.bottom + 5));
    menuEl.style.left = `${left}px`;
    menuEl.style.top = `${top}px`;
}

export function closeAllPopovers(except = null) {
    if (except !== "topbar" && state.topbarMenuOpen) {
        state.topbarMenuOpen = false;
        if (els.topbarMenu) {
            els.topbarMenu.hidden = true;
        }
        els.btnTopbarMenu?.setAttribute("aria-expanded", "false");
    }

    if (except !== "row" && state.menuSessionId) {
        state.menuSessionId = null;
        if (els.rowActionMenu) {
            els.rowActionMenu.hidden = true;
        }
        hooks.renderSessionList?.();
    }

    if (except !== "model" && state.modelMenuOpen) {
        state.modelMenuOpen = false;
        if (els.modelPickerMenu) {
            els.modelPickerMenu.hidden = true;
        }
        els.btnModelPicker?.setAttribute("aria-expanded", "false");
    }

    if (except !== "info" && state.infoPopoverOpen) {
        state.infoPopoverOpen = false;
        if (els.sessionInfoPopover) {
            els.sessionInfoPopover.hidden = true;
        }
        els.btnSessionInfo?.setAttribute("aria-expanded", "false");
    }

    if (except !== "chat" && state.chatMenuOpen) {
        state.chatMenuOpen = false;
        if (els.chatActionMenu) {
            els.chatActionMenu.hidden = true;
        }
        els.btnChatActions?.setAttribute("aria-expanded", "false");
    }
}

export function toggleTopbarMenu() {
    if (!els.topbarMenu || !els.btnTopbarMenu) {
        return;
    }
    if (state.topbarMenuOpen) {
        closeAllPopovers();
        return;
    }
    closeAllPopovers("topbar");
    syncFontSizeUi();
    els.topbarMenu.hidden = false;
    state.topbarMenuOpen = true;
    els.btnTopbarMenu.setAttribute("aria-expanded", "true");
    positionFloatingMenu(els.topbarMenu, els.btnTopbarMenu.getBoundingClientRect(), true);
}

function findPrimaryEffortOption(session) {
    const opts = Array.isArray(session?.configOptions) ? session.configOptions : [];
    return opts.find(o =>
        o && (o.id === "thought_level" || o.id === "reasoning_effort" || o.id === "effort" || o.category === "thought_level")
    ) || null;
}

function formatConfigOptionValueLabel(opt) {
    if (!opt || !opt.currentValue) {
        return "";
    }
    const choices = Array.isArray(opt.options) ? opt.options : [];
    const matched = choices.find(c => c.value === opt.currentValue);
    return matched?.name || opt.currentValue;
}

export function populateSessionInfoPopover(session) {
    if (!session || !els.sessionInfoPopover) {
        return;
    }
    if (els.infoStatus) {
        els.infoStatus.textContent = formatSessionStatusLabel(session);
    }
    if (els.infoBackend) {
        els.infoBackend.textContent = session.backend || "\u2014";
    }
    if (els.infoModel) {
        const currentId = String(session.currentModelId || "").trim();
        const models = resolveAvailableModels(session);
        const matched = currentId ? models.find(m => m.id === currentId) : null;
        if (currentId) {
            let modelText = matched?.name && matched.name.toLowerCase() !== currentId.toLowerCase()
                ? `${matched.name} (${currentId})`
                : currentId;
            if (session.modelPendingSync) {
                modelText += ` \u00b7 ${L.modelPending}`;
            }
            els.infoModel.textContent = modelText;
        } else {
            els.infoModel.textContent = L.modelDefault;
        }
    }
    const effortOpt = findPrimaryEffortOption(session);
    if (els.infoRowEffort && els.infoEffort) {
        const effortVal = formatConfigOptionValueLabel(effortOpt);
        if (effortVal) {
            els.infoRowEffort.hidden = false;
            els.infoEffort.textContent = effortOpt.pendingSync ? `${effortVal} \u00b7 ${L.modelPending}` : effortVal;
        } else {
            els.infoRowEffort.hidden = true;
        }
    }
    if (els.infoRowMode && els.infoMode) {
        const modeId = String(session.currentSessionModeId || "").trim();
        if (modeId) {
            const modes = Array.isArray(session.availableSessionModes) ? session.availableSessionModes : [];
            const matchedMode = modes.find(m => m.id === modeId);
            const modeLabel = matchedMode?.name || modeId;
            els.infoRowMode.hidden = false;
            els.infoMode.textContent = session.sessionModePendingSync ? `${modeLabel} \u00b7 ${L.modelPending}` : modeLabel;
        } else {
            els.infoRowMode.hidden = true;
        }
    }
    if (els.infoPermission) {
        els.infoPermission.textContent = session.permissionMode || "default";
    }
    if (els.infoRowHost && els.infoHost) {
        if (session.host) {
            els.infoRowHost.hidden = false;
            els.infoHost.textContent = session.host;
        } else {
            els.infoRowHost.hidden = true;
        }
    }
    if (els.infoRowPath && els.infoPath) {
        if (session.path) {
            els.infoRowPath.hidden = false;
            els.infoPath.textContent = session.path;
        } else {
            els.infoRowPath.hidden = true;
        }
    }
    if (els.infoSessionId) {
        els.infoSessionId.textContent = session.id || "\u2014";
    }
    if (els.netBadge) {
        els.netBadge.textContent = formatTransferredBytes(state.totalBytes);
    }
}

export function toggleSessionInfoPopover() {
    const session = state.activeSession;
    if (!session || !els.sessionInfoPopover || !els.btnSessionInfo) {
        return;
    }
    if (state.infoPopoverOpen) {
        closeAllPopovers();
        return;
    }
    closeAllPopovers("info");
    populateSessionInfoPopover(session);
    els.sessionInfoPopover.hidden = false;
    state.infoPopoverOpen = true;
    els.btnSessionInfo.setAttribute("aria-expanded", "true");
    positionFloatingMenu(els.sessionInfoPopover, els.btnSessionInfo.getBoundingClientRect(), true);
}

export function syncChatActionMenuState(session) {
    if (!session) {
        return;
    }
    if (els.chatMenuPin) {
        els.chatMenuPin.hidden = Boolean(session.archived);
    }
    if (els.chatMenuLabelPin) {
        els.chatMenuLabelPin.textContent = session.pinned ? L.unpinSession : L.pinSession;
    }
    if (els.chatMenuRead) {
        els.chatMenuRead.hidden = Boolean(session.archived);
    }
    if (els.chatMenuLabelRead) {
        els.chatMenuLabelRead.textContent = session.hasUnread ? L.markRead : L.markUnread;
    }
    if (els.chatMenuLabelArchive) {
        els.chatMenuLabelArchive.textContent = session.archived ? L.unarchiveSession : L.archiveSession;
    }
    if (els.chatMenuArchive) {
        els.chatMenuArchive.disabled = state.archivingSessionIds.has(session.id);
    }
    for (const pill of els.windowLimitPills) {
        const limitVal = Number(pill.dataset.msgLimit || 0);
        pill.classList.toggle("is-active", limitVal === state.messageLimit);
    }
}

export function toggleChatActionMenu() {
    const session = state.activeSession;
    if (!session || !els.chatActionMenu || !els.btnChatActions) {
        return;
    }
    if (state.chatMenuOpen) {
        closeAllPopovers();
        return;
    }
    closeAllPopovers("chat");
    syncChatActionMenuState(session);
    els.chatActionMenu.hidden = false;
    state.chatMenuOpen = true;
    els.btnChatActions.setAttribute("aria-expanded", "true");
    positionFloatingMenu(els.chatActionMenu, els.btnChatActions.getBoundingClientRect(), true);
}

export function syncChatHeaderControls(session) {
    if (!session) {
        return;
    }

    els.chatTitle.textContent = session.title || session.id;
    els.chatStatusDot.innerHTML = renderHeaderIndicatorHtml(session);

    if (els.btnModelPicker && els.chatModelLabel) {
        const currentId = String(session.currentModelId || "").trim();
        const models = resolveAvailableModels(session);
        const matched = currentId ? models.find(m => m.id === currentId) : null;
        const displayLabel = state.switchingModel
            ? L.modelSwitching
            : (matched?.name || currentId || L.modelDefault);

        const effortOpt = findPrimaryEffortOption(session);
        const effortVal = formatConfigOptionValueLabel(effortOpt);
        const anyPendingSync = Boolean(
            session.modelPendingSync ||
            session.sessionModePendingSync ||
            (Array.isArray(session.configOptions) && session.configOptions.some(o => o?.pendingSync))
        );

        els.chatModelLabel.textContent = displayLabel;
        if (els.chatEffortBadge) {
            if (effortVal && !state.switchingModel) {
                els.chatEffortBadge.hidden = false;
                els.chatEffortBadge.textContent = effortVal;
            } else {
                els.chatEffortBadge.hidden = true;
                els.chatEffortBadge.textContent = "";
            }
        }
        els.btnModelPicker.dataset.modelId = currentId;
        els.btnModelPicker.dataset.modelPending = anyPendingSync ? "true" : "false";
        els.btnModelPicker.classList.toggle("is-custom", Boolean(currentId));
        els.btnModelPicker.classList.toggle("is-pending", anyPendingSync);

        if (els.chatModelSync) {
            els.chatModelSync.hidden = !anyPendingSync;
        }

        const tooltip = currentId
            ? `${L.switchModel} (${currentId}${effortVal ? ` / ${effortVal}` : ""}${anyPendingSync ? ` \u00b7 ${L.modelPending}` : ""})`
            : L.switchModel;
        els.btnModelPicker.title = tooltip;
    }

    if (state.infoPopoverOpen) {
        populateSessionInfoPopover(session);
    }
    if (state.chatMenuOpen) {
        syncChatActionMenuState(session);
    }

    const isWorking = Boolean(session.thinking || session.attentionState === "working");
    if (els.btnAbortSession) {
        els.btnAbortSession.hidden = !(isWorking || state.aborting);
        els.btnAbortSession.disabled = state.aborting;
    }
    if (els.abortBtnLabel) {
        els.abortBtnLabel.textContent = state.aborting ? L.stopping : L.stop;
    }

    els.thinkingBar.hidden = !session.thinking;
}

export function syncThemeColorMeta(theme) {
    const themeMeta = document.getElementById("meta-theme-color");
    if (themeMeta) {
        themeMeta.setAttribute("content", theme === "dark" ? "#111827" : "#ffffff");
    }
}

export async function toggleTheme() {
    closeAllPopovers();
    const html = document.documentElement;
    const nextTheme = html.dataset.theme === "dark" ? "light" : "dark";
    html.dataset.theme = nextTheme;
    syncThemeColorMeta(nextTheme);
    try {
        await fetch("/api/switch-theme", {
            method: "POST",
            credentials: "same-origin",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ Theme: nextTheme })
        });
    } catch {
        // Theme still applies locally.
    }
}

export async function setFontSize(size) {
    const nextSize = normalizeFontSize(size);
    const html = document.documentElement;
    html.dataset.fontSize = nextSize;
    syncFontSizeUi(nextSize);
    hooks.autoGrowComposer?.();
    if (state.topbarMenuOpen && els.topbarMenu && els.btnTopbarMenu) {
        positionFloatingMenu(els.topbarMenu, els.btnTopbarMenu.getBoundingClientRect(), true);
    }
    try {
        await fetch("/api/switch-font-size", {
            method: "POST",
            credentials: "same-origin",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ FontSize: nextSize })
        });
    } catch {
        // Font size still applies locally.
    }
}
