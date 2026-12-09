import { CHECK_ICON_SVG, EDIT_ICON_SVG, els, L, state } from "./context.mjs";
import { apiFetch, escapeHtml, showError } from "./api.mjs";
import { normalizeSession, resolveAvailableModels } from "./session-model.mjs";
import { closeAllPopovers, positionFloatingMenu, syncChatHeaderControls } from "./popovers.mjs";
import { renderSessionList, updateActiveSessionHeader } from "./session-list.mjs";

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

    const divider = document.createElement("div");
    divider.className = "lh-menu-divider";
    divider.setAttribute("role", "separator");
    frag.appendChild(divider);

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

export async function switchSessionModel(sessionId, nextModelId) {
    const targetId = String(nextModelId ?? "").trim();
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
        const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/model`, {
            method: "POST",
            body: JSON.stringify({ modelId: targetId || null })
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
