import { CHECK_ICON_SVG, EDIT_ICON_SVG, els, L, state } from "./context.mjs";
import { apiFetch, escapeHtml, showError } from "./api.mjs";
import { normalizeSession, resolveAvailableModels } from "./session-model.mjs";
import { closeAllPopovers, positionFloatingMenu, syncChatHeaderControls } from "./popovers.mjs";
import { renderSessionList, updateActiveSessionHeader } from "./session-list.mjs";

const PERMISSION_MODES = ["yolo", "safe-yolo", "default", "read-only", "plan"];

function createModelMenuOptionButton({ modelId, name, showIdBadge, description, isSelected }) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = `lh-action-menu-item lh-model-option${isSelected ? " is-selected" : ""}`;
    btn.setAttribute("role", "menuitemradio");
    btn.setAttribute("aria-checked", isSelected ? "true" : "false");
    btn.dataset.modelOption = modelId;

    const idBadgeHtml = showIdBadge
        ? `<code class="lh-model-option-id">${escapeHtml(modelId)}</code>`
        : "";
    const descHtml = description
        ? `<span class="lh-model-option-desc">${escapeHtml(description)}</span>`
        : "";

    btn.innerHTML = `
        <div class="lh-model-option-main">
            <div class="lh-model-option-top">
                <span class="lh-model-option-name">${escapeHtml(name)}</span>
                ${idBadgeHtml}
            </div>
            ${descHtml}
        </div>
        ${isSelected ? CHECK_ICON_SVG : ""}
    `;

    btn.addEventListener("click", () => {
        if (state.activeSessionId) {
            switchSessionModel(state.activeSessionId, modelId);
        } else {
            closeAllPopovers();
        }
    });
    return btn;
}

function appendDivider(frag) {
    const divider = document.createElement("div");
    divider.className = "lh-menu-divider";
    divider.setAttribute("role", "separator");
    frag.appendChild(divider);
}

function createRuntimeSection({ label, pending, pills }) {
    const sec = document.createElement("div");
    sec.className = "lh-runtime-section";

    const head = document.createElement("div");
    head.className = "lh-runtime-head";

    const lbl = document.createElement("span");
    lbl.className = "lh-runtime-label";
    lbl.textContent = label;
    head.appendChild(lbl);

    if (pending) {
        const pendingSpan = document.createElement("span");
        pendingSpan.className = "lh-runtime-pending";
        pendingSpan.textContent = L.modelPending;
        head.appendChild(pendingSpan);
    }

    sec.appendChild(head);

    const pillsWrap = document.createElement("div");
    pillsWrap.className = "lh-runtime-pills";
    for (const pill of pills) {
        pillsWrap.appendChild(pill);
    }
    sec.appendChild(pillsWrap);
    return sec;
}

function buildConfigOptionsSections(frag, session) {
    const configOptions = Array.isArray(session.configOptions) ? session.configOptions : [];
    if (configOptions.length === 0) {
        return;
    }

    appendDivider(frag);
    for (const opt of configOptions) {
        if (!opt?.id) {
            continue;
        }
        const rawChoices = Array.isArray(opt.options) && opt.options.length > 0
            ? opt.options
            : (opt.type === "boolean"
                ? [{ value: "true", name: L.toggleOn }, { value: "false", name: L.toggleOff }]
                : []);
        if (rawChoices.length === 0) {
            continue;
        }

        const pills = rawChoices.map(choice => {
            const btn = document.createElement("button");
            btn.type = "button";
            const isSelected = String(opt.currentValue ?? "") === String(choice.value);
            btn.className = `lh-runtime-pill${isSelected ? " is-active" : ""}`;
            btn.dataset.configOptionId = opt.id;
            btn.dataset.configOptionValue = String(choice.value);
            btn.setAttribute("aria-pressed", isSelected ? "true" : "false");
            btn.textContent = choice.name || choice.value;
            if (choice.description) {
                btn.title = choice.description;
            }
            btn.addEventListener("click", () => {
                if (state.activeSessionId) {
                    switchSessionConfigOption(state.activeSessionId, opt.id, String(choice.value));
                }
            });
            return btn;
        });

        frag.appendChild(createRuntimeSection({
            label: opt.name || opt.id,
            pending: Boolean(opt.pendingSync),
            pills
        }));
    }
}

function buildSessionModesSection(frag, session) {
    const modes = Array.isArray(session.availableSessionModes) ? session.availableSessionModes : [];
    if (modes.length === 0) {
        return;
    }

    appendDivider(frag);
    const currentModeId = String(session.currentSessionModeId || "").trim();
    const pills = modes.map(mode => {
        const btn = document.createElement("button");
        btn.type = "button";
        const isSelected = currentModeId === mode.id;
        btn.className = `lh-runtime-pill${isSelected ? " is-active" : ""}`;
        btn.dataset.sessionModeOption = mode.id;
        btn.setAttribute("aria-pressed", isSelected ? "true" : "false");
        btn.textContent = mode.name || mode.id;
        if (mode.description) {
            btn.title = mode.description;
        }
        btn.addEventListener("click", () => {
            if (state.activeSessionId) {
                switchSessionMode(state.activeSessionId, mode.id);
            }
        });
        return btn;
    });

    frag.appendChild(createRuntimeSection({
        label: L.sessionModeLabel,
        pending: Boolean(session.sessionModePendingSync),
        pills
    }));
}

function buildPermissionModeSection(frag, session) {
    appendDivider(frag);
    const currentPerm = String(session.permissionMode || "default").trim();
    const pills = PERMISSION_MODES.map(mode => {
        const btn = document.createElement("button");
        btn.type = "button";
        const isSelected = currentPerm === mode;
        btn.className = `lh-runtime-pill${isSelected ? " is-active" : ""}`;
        btn.dataset.permissionModeOption = mode;
        btn.setAttribute("aria-pressed", isSelected ? "true" : "false");
        btn.textContent = mode;
        btn.addEventListener("click", () => {
            if (state.activeSessionId) {
                switchSessionPermissionMode(state.activeSessionId, mode);
            }
        });
        return btn;
    });

    frag.appendChild(createRuntimeSection({
        label: L.permissionModeLabel,
        pending: false,
        pills
    }));
}

export function openModelPickerMenu() {
    const session = state.activeSession;
    if (!session || !els.modelPickerMenu || !els.btnModelPicker || state.switchingModel) {
        return;
    }

    closeAllPopovers("model");
    const currentId = String(session.currentModelId || "").trim();
    const available = resolveAvailableModels(session);
    const frag = document.createDocumentFragment();

    frag.appendChild(createModelMenuOptionButton({
        modelId: "",
        name: L.modelDefault,
        showIdBadge: false,
        description: L.modelDefaultDesc,
        isSelected: !currentId
    }));

    const seenIds = new Set();
    for (const m of available) {
        const id = String(m?.id || "").trim();
        if (!id || id.toLowerCase() === "default" || seenIds.has(id)) {
            continue;
        }
        seenIds.add(id);
        const displayName = String(m.name || id).trim() || id;
        const showIdBadge = displayName.toLowerCase() !== id.toLowerCase();
        frag.appendChild(createModelMenuOptionButton({
            modelId: id,
            name: displayName,
            showIdBadge,
            description: m.description || "",
            isSelected: currentId === id
        }));
    }

    if (currentId && !seenIds.has(currentId)) {
        frag.appendChild(createModelMenuOptionButton({
            modelId: currentId,
            name: currentId,
            showIdBadge: false,
            description: session.modelPendingSync ? L.modelPending : "",
            isSelected: true
        }));
    }

    appendDivider(frag);

    const customBtn = document.createElement("button");
    customBtn.type = "button";
    customBtn.className = "lh-action-menu-item";
    customBtn.setAttribute("role", "menuitem");
    customBtn.dataset.modelCustom = "true";
    customBtn.innerHTML = `${EDIT_ICON_SVG}<span>${escapeHtml(L.modelCustom)}</span>`;
    customBtn.addEventListener("click", () => {
        closeAllPopovers();
        openCustomModelDialog();
    });
    frag.appendChild(customBtn);

    buildConfigOptionsSections(frag, session);
    buildSessionModesSection(frag, session);
    buildPermissionModeSection(frag, session);

    els.modelPickerMenu.replaceChildren(frag);
    els.modelPickerMenu.hidden = false;
    state.modelMenuOpen = true;
    els.btnModelPicker.setAttribute("aria-expanded", "true");
    positionFloatingMenu(els.modelPickerMenu, els.btnModelPicker.getBoundingClientRect(), true);
}

export function toggleModelPickerMenu() {
    if (state.modelMenuOpen) {
        closeAllPopovers();
    } else {
        openModelPickerMenu();
    }
}

export function openCustomModelDialog() {
    if (!state.activeSession || !els.modelDialog || !els.customModelInput) {
        return;
    }
    closeAllPopovers();
    els.customModelInput.value = state.activeSession.currentModelId || "";
    showError("");
    els.modelDialog.showModal();
    els.customModelInput.focus();
    els.customModelInput.select();
}

async function applyRuntimeControlMutation(sessionId, endpointSuffix, bodyObj) {
    closeAllPopovers();
    if (!sessionId || state.switchingModel) {
        return false;
    }

    state.switchingModel = true;
    if (els.btnModelPicker) {
        els.btnModelPicker.disabled = true;
    }
    if (state.activeSession && state.activeSession.id === sessionId) {
        syncChatHeaderControls(state.activeSession);
    }
    showError("");

    try {
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/${endpointSuffix}`, {
            method: "POST",
            body: JSON.stringify(bodyObj)
        });

        if (res?.session) {
            if (state.activeSessionId === sessionId) {
                updateActiveSessionHeader(res.session);
            } else {
                const idx = state.sessions.findIndex(x => x.id === sessionId);
                const normalized = normalizeSession(res.session);
                if (idx >= 0) {
                    state.sessions[idx] = normalized;
                }
                renderSessionList();
            }
        }
        return true;
    } catch (err) {
        showError(err.message);
        return false;
    } finally {
        state.switchingModel = false;
        if (els.btnModelPicker) {
            els.btnModelPicker.disabled = false;
        }
        if (state.activeSession && state.activeSession.id === sessionId) {
            syncChatHeaderControls(state.activeSession);
        }
    }
}

export async function switchSessionModel(sessionId, nextModelId) {
    const targetId = String(nextModelId ?? "").trim();
    return applyRuntimeControlMutation(sessionId, "model", { modelId: targetId || null });
}

export async function switchSessionConfigOption(sessionId, configId, value) {
    return applyRuntimeControlMutation(sessionId, "config-option", { configId, value });
}

export async function switchSessionMode(sessionId, modeId) {
    const targetMode = String(modeId ?? "").trim();
    return applyRuntimeControlMutation(sessionId, "mode", { modeId: targetMode || null });
}

export async function switchSessionPermissionMode(sessionId, permissionMode) {
    return applyRuntimeControlMutation(sessionId, "permission-mode", { permissionMode });
}

export async function submitCustomModel(e) {
    e.preventDefault();
    const sid = state.activeSessionId;
    if (!sid) {
        return;
    }

    const customVal = (els.customModelInput?.value || "").trim();
    if (els.btnSubmitModel) {
        els.btnSubmitModel.disabled = true;
        els.btnSubmitModel.textContent = L.modelSwitching;
    }

    try {
        const ok = await switchSessionModel(sid, customVal);
        if (ok) {
            els.modelDialog?.close();
        }
    } finally {
        if (els.btnSubmitModel) {
            els.btnSubmitModel.disabled = false;
            els.btnSubmitModel.textContent = L.apply;
        }
    }
}
