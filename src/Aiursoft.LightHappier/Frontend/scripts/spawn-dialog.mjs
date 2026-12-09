import { els, L, state } from "./context.mjs";
import { apiFetch, showError } from "./api.mjs";
import { normalizeSession } from "./session-model.mjs";
import { closeAllPopovers } from "./popovers.mjs";
import { loadSessions, selectSession } from "./chat-sync.mjs";

export function syncSpawnModelSuggestions() {
    if (!els.spawnModelsList) {
        return;
    }

    const backendKey = String(els.spawnBackend?.value || "").trim().toLowerCase();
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

export async function openSpawnDialog() {
    closeAllPopovers();
    showError("");
    els.spawnDialog.showModal();

    try {
        const targets = await apiFetch("/api/happier/spawn-targets");
        state.spawnModelsByBackend = targets.modelsByBackend || {};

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
        const res = await apiFetch("/api/happier/sessions/spawn", {
            method: "POST",
            body: JSON.stringify({
                machineId,
                directory,
                backend: els.spawnBackend.value,
                permissionMode: els.spawnPerm.value,
                modelId: els.spawnModel?.value.trim() || null,
                initialMessage: els.spawnInitialMsg.value.trim() || null
            })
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
