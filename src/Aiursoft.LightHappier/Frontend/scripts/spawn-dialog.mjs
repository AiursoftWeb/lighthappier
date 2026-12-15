import { els, L, state } from "./context.mjs";
import { apiFetch, showError } from "./api.mjs";
import { normalizeSession } from "./session-model.mjs";
import { closeAllPopovers } from "./popovers.mjs";
import { loadSessions, selectSession } from "./chat-sync.mjs";

export function syncSpawnModelSuggestions() {
    const backendKey = String(els.spawnBackend?.value || "").trim().toLowerCase();

    if (els.spawnModelsList) {
        const fromTargets = (backendKey && state.spawnModelsByBackend[backendKey]) || [];
        const fromSessions = (backendKey && state.modelsByBackend.get(backendKey)) || [];
        const seen = new Set();
        els.spawnModelsList.innerHTML = "";

        for (const m of [...fromTargets, ...fromSessions]) {
            const id = String(m?.id || "").trim();
            if (!id || id.toLowerCase() === "default" || seen.has(id)) {
                continue;
            }
            seen.add(id);
            const opt = document.createElement("option");
            opt.value = id;
            if (m.name && m.name !== id) {
                opt.label = m.name;
            }
            els.spawnModelsList.appendChild(opt);
        }
    }

    const configOpts = (backendKey && state.spawnConfigOptionsByBackend[backendKey]) || [];
    const effortOpt = configOpts.find(o =>
        o && Array.isArray(o.options) && o.options.length > 0 &&
        (o.id === "thought_level" || o.id === "reasoning_effort" || o.id === "effort" || o.category === "thought_level")
    ) || null;

    if (els.spawnEffortField && els.spawnEffort) {
        if (effortOpt) {
            els.spawnEffort.innerHTML = "";
            els.spawnEffort.dataset.configOptionId = effortOpt.id;
            const defOpt = document.createElement("option");
            defOpt.value = "";
            defOpt.textContent = L.modelDefault;
            els.spawnEffort.appendChild(defOpt);
            for (const c of effortOpt.options) {
                const o = document.createElement("option");
                o.value = c.value;
                o.textContent = c.name || c.value;
                els.spawnEffort.appendChild(o);
            }
            if (els.spawnEffortLabel) {
                els.spawnEffortLabel.textContent = `${effortOpt.name || "Thinking"} (Optional)`;
            }
            els.spawnEffortField.hidden = false;
        } else {
            els.spawnEffort.innerHTML = "";
            delete els.spawnEffort.dataset.configOptionId;
            els.spawnEffortField.hidden = true;
        }
    }

    const modes = (backendKey && state.spawnModesByBackend[backendKey]) || [];
    if (els.spawnModeField && els.spawnMode) {
        if (modes.length > 0) {
            els.spawnMode.innerHTML = "";
            const defOpt = document.createElement("option");
            defOpt.value = "";
            defOpt.textContent = L.modelDefault;
            els.spawnMode.appendChild(defOpt);
            for (const m of modes) {
                const o = document.createElement("option");
                o.value = m.id;
                o.textContent = m.name || m.id;
                els.spawnMode.appendChild(o);
            }
            els.spawnModeField.hidden = false;
        } else {
            els.spawnMode.innerHTML = "";
            els.spawnModeField.hidden = true;
        }
    }

    if (els.spawnControlsGrid) {
        const anyControlVisible = Boolean(effortOpt) || modes.length > 0;
        els.spawnControlsGrid.hidden = !anyControlVisible;
    }
}

export async function openSpawnDialog() {
    closeAllPopovers();
    showError("");
    els.spawnDialog.showModal();

    try {
        const targets = await apiFetch("/api/happier/spawn-targets");
        state.spawnModelsByBackend = targets.modelsByBackend || {};
        state.spawnConfigOptionsByBackend = targets.configOptionsByBackend || {};
        state.spawnModesByBackend = targets.modesByBackend || {};

        els.spawnMachine.innerHTML = "";
        if (!targets.machines || targets.machines.length === 0) {
            const opt = document.createElement("option");
            opt.value = "";
            opt.textContent = L.noMachines;
            els.spawnMachine.appendChild(opt);
        } else {
            for (const m of targets.machines) {
                const opt = document.createElement("option");
                opt.value = m.id;
                opt.textContent = `${m.host}${m.active ? " (online)" : " (offline)"}`;
                if (m.id === targets.defaultMachineId) {
                    opt.selected = true;
                }
                els.spawnMachine.appendChild(opt);
            }
        }

        els.recentDirsList.innerHTML = "";
        for (const dir of targets.recentDirectories || []) {
            const opt = document.createElement("option");
            opt.value = dir;
            els.recentDirsList.appendChild(opt);
        }
        if (!els.spawnDirectory.value && targets.defaultDirectory) {
            els.spawnDirectory.value = targets.defaultDirectory;
        }

        els.spawnBackend.innerHTML = "";
        for (const b of targets.backends || []) {
            const opt = document.createElement("option");
            opt.value = b.id;
            opt.textContent = `${b.label} (${b.id})`;
            if (b.id === targets.defaultBackend) {
                opt.selected = true;
            }
            els.spawnBackend.appendChild(opt);
        }

        if (targets.defaultPermissionMode) {
            els.spawnPerm.value = targets.defaultPermissionMode;
        }

        syncSpawnModelSuggestions();
    } catch (err) {
        showError(err.message);
    }
}

export async function submitSpawnSession(e) {
    e.preventDefault();
    const machineId = els.spawnMachine.value;
    const directory = els.spawnDirectory.value.trim();
    if (!directory) {
        return;
    }

    els.btnSubmitSpawn.disabled = true;
    els.btnSubmitSpawn.textContent = L.spawning;
    showError("");

    try {
        const spawnBody = {
            machineId,
            directory,
            backend: els.spawnBackend.value,
            permissionMode: els.spawnPerm.value,
            modelId: els.spawnModel?.value.trim() || null,
            initialMessage: els.spawnInitialMsg.value.trim() || null
        };
        const selectedMode = els.spawnMode && !els.spawnModeField?.hidden ? els.spawnMode.value.trim() : "";
        if (selectedMode) {
            spawnBody.agentModeId = selectedMode;
        }
        const effortConfigId = els.spawnEffort?.dataset.configOptionId || "";
        const selectedEffort = els.spawnEffort && !els.spawnEffortField?.hidden ? els.spawnEffort.value.trim() : "";
        if (effortConfigId && selectedEffort) {
            spawnBody.configOptions = { [effortConfigId]: selectedEffort };
        }

        const res = await apiFetch("/api/happier/sessions/spawn", {
            method: "POST",
            body: JSON.stringify(spawnBody)
        });

        els.spawnInitialMsg.value = "";
        if (els.spawnModel) {
            els.spawnModel.value = "";
        }
        els.spawnDialog.close();

        if (res.session) {
            const normalized = normalizeSession(res.session);
            const existingIdx = state.sessions.findIndex(s => s.id === res.sessionId);
            if (existingIdx >= 0) {
                state.sessions[existingIdx] = normalized;
            } else {
                state.sessions.unshift(normalized);
            }
        } else {
            await loadSessions(true);
        }

        await selectSession(res.sessionId, true, { markRead: true });
    } catch (err) {
        showError(err.message);
    } finally {
        els.btnSubmitSpawn.disabled = false;
        els.btnSubmitSpawn.textContent = L.createSession;
    }
}
