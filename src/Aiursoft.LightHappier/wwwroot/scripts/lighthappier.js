(() => {
    "use strict";

    const appEl = document.getElementById("lh-app");
    if (!appEl) {
        return;
    }

    const locEl = document.getElementById("loc-data");
    const L = {
        noSessions: locEl?.dataset.noSessions || "No sessions found.",
        noMessages: locEl?.dataset.noMessages || "No messages in this window yet.",
        thinking: locEl?.dataset.statusThinking || "Thinking",
        online: locEl?.dataset.statusOnline || "Active",
        idle: locEl?.dataset.statusIdle || "Idle",
        queued: locEl?.dataset.queued || "Queued",
        sending: locEl?.dataset.sending || "Sending...",
        spawning: locEl?.dataset.spawning || "Spawning...",
        createSession: locEl?.dataset.createSession || "Create Session",
        toolsPrefix: locEl?.dataset.toolsPrefix || "Tools",
        noMachines: locEl?.dataset.noMachines || "No machines found"
    };

    const csrfInput = document.querySelector('#csrf-form input[name="__RequestVerificationToken"]');
    const csrfToken = appEl.dataset.csrf || csrfInput?.value || "";

    const els = {
        netBadge: document.getElementById("net-badge"),
        errorToast: document.getElementById("error-toast"),
        btnBack: document.getElementById("btn-back-sessions"),
        btnNewSession: document.getElementById("btn-new-session"),
        btnEmptyNew: document.getElementById("btn-empty-new"),
        btnThemeToggle: document.getElementById("btn-theme-toggle"),
        sessionSearch: document.getElementById("session-search"),
        btnRefreshSessions: document.getElementById("btn-refresh-sessions"),
        sessionList: document.getElementById("session-list"),
        chatEmptyState: document.getElementById("chat-empty-state"),
        chatActiveView: document.getElementById("chat-active-view"),
        chatStatusDot: document.getElementById("chat-status-dot"),
        chatTitle: document.getElementById("chat-title"),
        chatBackendBadge: document.getElementById("chat-backend-badge"),
        chatSubtitle: document.getElementById("chat-subtitle"),
        msgLimitSelect: document.getElementById("msg-limit-select"),
        btnRefreshChat: document.getElementById("btn-refresh-chat"),
        chatScroll: document.getElementById("chat-scroll"),
        olderWrap: document.getElementById("older-wrap"),
        btnLoadOlder: document.getElementById("btn-load-older"),
        messageList: document.getElementById("message-list"),
        thinkingBar: document.getElementById("thinking-bar"),
        composerForm: document.getElementById("composer-form"),
        composerInput: document.getElementById("composer-input"),
        btnSendMsg: document.getElementById("btn-send-msg"),
        spawnDialog: document.getElementById("spawn-dialog"),
        spawnForm: document.getElementById("spawn-form"),
        btnCloseSpawn: document.getElementById("btn-close-spawn"),
        btnCancelSpawn: document.getElementById("btn-cancel-spawn"),
        btnSubmitSpawn: document.getElementById("btn-submit-spawn"),
        spawnMachine: document.getElementById("spawn-machine"),
        spawnDirectory: document.getElementById("spawn-directory"),
        recentDirsList: document.getElementById("recent-dirs-list"),
        spawnBackend: document.getElementById("spawn-backend"),
        spawnPerm: document.getElementById("spawn-perm"),
        spawnInitialMsg: document.getElementById("spawn-initial-msg")
    };

    const encoder = new TextEncoder();
    const state = {
        totalBytes: 0,
        sessions: [],
        filterQuery: "",
        activeSessionId: null,
        activeSession: null,
        messages: [],
        optimisticMessages: [],
        latestSeq: 0,
        oldestSeq: null,
        hasOlder: false,
        messageLimit: Number(els.msgLimitSelect?.value || 12),
        pollTimer: null,
        listTimer: null,
        loadingChat: false,
        sending: false
    };

    function addTransferredBytes(rawText) {
        if (!rawText) {
            return;
        }
        state.totalBytes += encoder.encode(rawText).length;
        if (els.netBadge) {
            if (state.totalBytes < 1024 * 1024) {
                els.netBadge.textContent = `${(state.totalBytes / 1024).toFixed(1)} KB`;
            } else {
                els.netBadge.textContent = `${(state.totalBytes / (1024 * 1024)).toFixed(2)} MB`;
            }
        }
    }

    function showError(msg) {
        if (!els.errorToast) {
            return;
        }
        if (!msg) {
            els.errorToast.hidden = true;
            els.errorToast.textContent = "";
            return;
        }
        els.errorToast.textContent = msg;
        els.errorToast.hidden = false;
    }

    async function apiFetch(path, options = {}) {
        const headers = {
            Accept: "application/json",
            ...(options.headers || {})
        };
        if (options.method && options.method !== "GET") {
            headers["Content-Type"] = "application/json";
            if (csrfToken) {
                headers.RequestVerificationToken = csrfToken;
            }
        }

        const resp = await fetch(path, {
            credentials: "same-origin",
            ...options,
            headers
        });

        const raw = await resp.text();
        addTransferredBytes(raw);

        let data = null;
        if (raw) {
            try {
                data = JSON.parse(raw);
            } catch {
                data = null;
            }
        }

        if (!resp.ok) {
            const errMsg = data?.error || `HTTP ${resp.status}`;
            throw new Error(errMsg);
        }

        return data;
    }

    function escapeHtml(str) {
        return String(str ?? "")
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }

    function formatInlineMarkdown(escapedLine) {
        let out = escapedLine.replace(/`([^`\n]+)`/g, "<code>$1</code>");
        out = out.replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>");
        out = out.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>');
        return out;
    }

    function renderLiteMarkdown(rawText) {
        const text = String(rawText ?? "");
        if (!text) {
            return "";
        }

        const segments = text.split(/```/);
        const htmlParts = [];

        for (let i = 0; i < segments.length; i++) {
            if (i % 2 === 1) {
                let codeBlock = segments[i];
                const firstNewline = codeBlock.indexOf("\n");
                if (firstNewline >= 0) {
                    const firstLine = codeBlock.slice(0, firstNewline).trim();
                    if (/^[a-zA-Z0-9_+-]{1,24}$/.test(firstLine)) {
                        codeBlock = codeBlock.slice(firstNewline + 1);
                    }
                }
                htmlParts.push(`<pre><code>${escapeHtml(codeBlock.replace(/\n$/, ""))}</code></pre>`);
            } else {
                const prose = segments[i].trim();
                if (!prose) {
                    continue;
                }
                const paragraphs = prose.split(/\n{2,}/);
                for (const para of paragraphs) {
                    const escaped = escapeHtml(para);
                    const formatted = formatInlineMarkdown(escaped).replace(/\n/g, "<br>");
                    htmlParts.push(`<p>${formatted}</p>`);
                }
            }
        }

        return htmlParts.join("");
    }

    function formatRelativeTime(epochMs) {
        if (!epochMs) {
            return "";
        }
        const diffSec = Math.max(0, Math.floor((Date.now() - epochMs) / 1000));
        if (diffSec < 45) {
            return "now";
        }
        if (diffSec < 3600) {
            return `${Math.floor(diffSec / 60)}m`;
        }
        if (diffSec < 86400) {
            return `${Math.floor(diffSec / 3600)}h`;
        }
        return `${Math.floor(diffSec / 86400)}d`;
    }

    function formatClockTime(epochMs) {
        if (!epochMs) {
            return "";
        }
        try {
            return new Date(epochMs).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
        } catch {
            return "";
        }
    }

    function makeLocalId() {
        if (window.crypto && typeof window.crypto.randomUUID === "function") {
            return window.crypto.randomUUID();
        }
        return `lh-${Date.now()}-${Math.random().toString(16).slice(2, 10)}`;
    }

    function readHashSessionId() {
        const hash = window.location.hash || "";
        const m = hash.match(/session=([^&]+)/);
        return m ? decodeURIComponent(m[1]) : null;
    }

    function updateUrlHash(sessionId, push = true) {
        const target = sessionId ? `#session=${encodeURIComponent(sessionId)}` : window.location.pathname;
        if (push) {
            window.history.pushState({ sessionId }, "", target);
        } else {
            window.history.replaceState({ sessionId }, "", target);
        }
    }

    function renderSessionList() {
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

        const frag = document.createDocumentFragment();
        for (const s of filtered) {
            const btn = document.createElement("button");
            btn.type = "button";
            btn.className = `session-item${s.id === state.activeSessionId ? " is-selected" : ""}`;
            btn.dataset.sessionId = s.id;

            const dotClass = s.thinking
                ? "status-dot is-thinking"
                : s.active
                    ? "status-dot is-active"
                    : "status-dot";

            const lastTs = Math.max(s.updatedAt || 0, s.activeAt || 0, s.createdAt || 0);
            const badges = [];
            if (s.backend) {
                badges.push(`<span class="lh-pill">${escapeHtml(s.backend)}</span>`);
            }
            if (s.pendingAttentionCount > 0) {
                badges.push(`<span class="lh-pill lh-pill-warn">!${s.pendingAttentionCount}</span>`);
            } else if (s.pendingCount > 0) {
                badges.push(`<span class="lh-pill">${L.queued} ${s.pendingCount}</span>`);
            }

            btn.innerHTML = `
                <div class="session-row-top">
                    <span class="${dotClass}"></span>
                    <span class="session-title">${escapeHtml(s.title || s.id)}</span>
                    <span class="session-time">${escapeHtml(formatRelativeTime(lastTs))}</span>
                </div>
                <div class="session-row-sub">
                    <span class="session-path">${escapeHtml(s.path || s.host || s.id)}</span>
                    ${badges.join("")}
                </div>
            `;
            btn.addEventListener("click", () => selectSession(s.id, true));
            frag.appendChild(btn);
        }

        els.sessionList.replaceChildren(frag);
    }

    function updateActiveSessionHeader(session) {
        if (!session) {
            return;
        }
        state.activeSession = session;

        const idx = state.sessions.findIndex(x => x.id === session.id);
        if (idx >= 0) {
            state.sessions[idx] = session;
        } else {
            state.sessions.unshift(session);
        }

        els.chatTitle.textContent = session.title || session.id;
        els.chatStatusDot.className = session.thinking
            ? "status-dot is-thinking"
            : session.active
                ? "status-dot is-active"
                : "status-dot";

        if (session.backend) {
            els.chatBackendBadge.textContent = session.backend;
            els.chatBackendBadge.hidden = false;
        } else {
            els.chatBackendBadge.hidden = true;
        }

        const statusWord = session.thinking ? L.thinking : session.active ? L.online : L.idle;
        const subParts = [statusWord];
        if (session.host) {
            subParts.push(session.host);
        }
        if (session.path) {
            subParts.push(session.path);
        }
        els.chatSubtitle.textContent = subParts.join(" · ");
        els.thinkingBar.hidden = !session.thinking;
        renderSessionList();
    }

    function isNearBottom() {
        const el = els.chatScroll;
        return el.scrollHeight - el.scrollTop - el.clientHeight < 90;
    }

    function scrollToBottom() {
        els.chatScroll.scrollTop = els.chatScroll.scrollHeight;
    }

    function renderMessages(forceScrollBottom = false) {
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
                const toolsLabel = (m.tools || []).join(" · ");
                row.innerHTML = `<div class="tool-pill-line">⚙ ${escapeHtml(L.toolsPrefix)}: ${escapeHtml(toolsLabel)}</div>`;
                frag.appendChild(row);
                continue;
            }

            if (m.kind === "event" || m.role === "system") {
                row.className = "msg-row msg-row-event";
                row.innerHTML = `<div class="event-line">• ${escapeHtml(m.text)}</div>`;
                frag.appendChild(row);
                continue;
            }

            const isUser = m.role === "user";
            row.className = `msg-row ${isUser ? "msg-row-user" : "msg-row-agent"}${m.optimistic ? " is-optimistic" : ""}`;

            const bubble = document.createElement("div");
            bubble.className = "msg-bubble";
            if (isUser) {
                bubble.textContent = m.text || "";
            } else {
                const bodyDiv = document.createElement("div");
                bodyDiv.className = "msg-body";
                bodyDiv.innerHTML = renderLiteMarkdown(m.text || "");
                bubble.appendChild(bodyDiv);
            }
            row.appendChild(bubble);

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
            meta.textContent = m.optimistic
                ? (m.statusLabel || L.sending)
                : formatClockTime(m.createdAt);
            row.appendChild(meta);

            frag.appendChild(row);
        }

        els.messageList.replaceChildren(frag);
        if (stickToBottom) {
            scrollToBottom();
        }
    }

    function mergeToolLists(existingTools, incomingTools) {
        const counts = new Map();
        const parseEntry = entry => {
            const match = String(entry).match(/^(.*?)\s*×(\d+)$/);
            if (match) {
                return { name: match[1].trim(), count: Number(match[2]) };
            }
            return { name: String(entry).trim(), count: 1 };
        };

        for (const item of [...(existingTools || []), ...(incomingTools || [])]) {
            const { name, count } = parseEntry(item);
            if (!name) {
                continue;
            }
            counts.set(name, (counts.get(name) || 0) + count);
        }

        return Array.from(counts.entries()).map(([name, count]) => (count > 1 ? `${name} ×${count}` : name));
    }

    function reconcileOptimisticMessages(incomingMessages) {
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
            const byText = state.optimisticMessages.findIndex(o => o.text.trim() === (msg.text || "").trim());
            if (byText >= 0) {
                state.optimisticMessages.splice(byText, 1);
            }
        }
    }

    async function loadSessions(silent = false) {
        if (appEl.dataset.configured !== "true") {
            els.sessionList.innerHTML = `<div class="lh-empty-hint">${escapeHtml(L.noSessions)}</div>`;
            return;
        }

        try {
            if (!silent) {
                showError("");
            }
            const res = await apiFetch("/api/happier/sessions?limit=40");
            state.sessions = res.sessions || [];
            renderSessionList();

            const hashSession = readHashSessionId();
            if (!state.activeSessionId && hashSession) {
                await selectSession(hashSession, false);
            } else if (!state.activeSessionId && window.innerWidth >= 860 && state.sessions.length > 0) {
                await selectSession(state.sessions[0].id, false);
            }
        } catch (err) {
            if (!silent) {
                showError(err.message);
            }
        }
    }

    async function selectSession(sessionId, pushHistory = true) {
        if (!sessionId) {
            return;
        }

        clearTimeout(state.pollTimer);
        state.activeSessionId = sessionId;
        state.messages = [];
        state.optimisticMessages = [];
        state.latestSeq = 0;
        state.oldestSeq = null;
        state.hasOlder = false;

        document.body.dataset.mobileView = "chat";
        updateUrlHash(sessionId, pushHistory);

        els.chatEmptyState.hidden = true;
        els.chatActiveView.hidden = false;
        renderSessionList();

        const cached = state.sessions.find(s => s.id === sessionId);
        if (cached) {
            updateActiveSessionHeader(cached);
        }

        await fetchSessionWindow(true);
    }

    async function fetchSessionWindow(forceScrollBottom = false) {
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
            reconcileOptimisticMessages(state.messages);
            updateActiveSessionHeader(res.session);
            renderMessages(forceScrollBottom);
        } catch (err) {
            showError(err.message);
        } finally {
            state.loadingChat = false;
            scheduleNextPoll();
        }
    }

    async function loadOlderMessages() {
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

    async function pollDelta() {
        const sid = state.activeSessionId;
        if (!sid || document.hidden || state.loadingChat) {
            scheduleNextPoll();
            return;
        }

        try {
            const res = await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/messages?afterSeq=${state.latestSeq}`);
            if (state.activeSessionId !== sid) {
                return;
            }

            updateActiveSessionHeader(res.session);
            const incoming = res.messages || [];
            if (res.latestSeq > state.latestSeq) {
                state.latestSeq = res.latestSeq;
            }

            if (incoming.length > 0) {
                reconcileOptimisticMessages(incoming);
                for (const item of incoming) {
                    const last = state.messages[state.messages.length - 1];
                    if (last && last.kind === "tools" && item.kind === "tools") {
                        last.tools = mergeToolLists(last.tools, item.tools);
                        last.seq = item.seq;
                    } else if (!state.messages.some(m => m.seq === item.seq && m.kind === item.kind)) {
                        state.messages.push(item);
                    }
                }
                renderMessages(false);
            }
        } catch {
            // Silent retry on transient mobile drops during background poll.
        } finally {
            scheduleNextPoll();
        }
    }

    function scheduleNextPoll() {
        clearTimeout(state.pollTimer);
        if (!state.activeSessionId || document.hidden) {
            return;
        }

        const fast = state.activeSession?.thinking || state.optimisticMessages.length > 0;
        const intervalMs = fast ? 2500 : state.activeSession?.active ? 6000 : 15000;
        state.pollTimer = setTimeout(pollDelta, intervalMs);
    }

    function autoGrowComposer() {
        const el = els.composerInput;
        el.style.height = "auto";
        el.style.height = `${Math.min(150, el.scrollHeight)}px`;
    }

    async function sendMessageText(rawText) {
        const sid = state.activeSessionId;
        const text = String(rawText ?? "").trim();
        if (!sid || !text || state.sending) {
            return;
        }

        state.sending = true;
        els.btnSendMsg.disabled = true;
        showError("");

        const localId = makeLocalId();
        const optimisticItem = {
            id: `opt-${localId}`,
            localId,
            role: "user",
            kind: "message",
            text,
            createdAt: Date.now(),
            optimistic: true,
            statusLabel: L.sending
        };
        state.optimisticMessages.push(optimisticItem);
        renderMessages(true);

        try {
            await apiFetch(`/api/happier/sessions/${encodeURIComponent(sid)}/messages`, {
                method: "POST",
                body: JSON.stringify({ text, localId })
            });
            optimisticItem.statusLabel = L.queued;
            renderMessages(true);
            clearTimeout(state.pollTimer);
            state.pollTimer = setTimeout(pollDelta, 900);
        } catch (err) {
            const idx = state.optimisticMessages.indexOf(optimisticItem);
            if (idx >= 0) {
                state.optimisticMessages.splice(idx, 1);
            }
            renderMessages(false);
            els.composerInput.value = text;
            autoGrowComposer();
            showError(err.message);
        } finally {
            state.sending = false;
            els.btnSendMsg.disabled = false;
        }
    }

    async function openSpawnDialog() {
        showError("");
        els.spawnDialog.showModal();

        try {
            const targets = await apiFetch("/api/happier/spawn-targets");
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
        } catch (err) {
            showError(err.message);
        }
    }

    async function submitSpawnSession(e) {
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
                    initialMessage: els.spawnInitialMsg.value.trim() || null
                })
            });

            els.spawnInitialMsg.value = "";
            els.spawnDialog.close();

            if (res.session) {
                const existingIdx = state.sessions.findIndex(s => s.id === res.sessionId);
                if (existingIdx >= 0) {
                    state.sessions[existingIdx] = res.session;
                } else {
                    state.sessions.unshift(res.session);
                }
            } else {
                await loadSessions(true);
            }

            await selectSession(res.sessionId, true);
        } catch (err) {
            showError(err.message);
        } finally {
            els.btnSubmitSpawn.disabled = false;
            els.btnSubmitSpawn.textContent = L.createSession;
        }
    }

    async function toggleTheme() {
        const html = document.documentElement;
        const nextTheme = html.dataset.theme === "dark" ? "light" : "dark";
        html.dataset.theme = nextTheme;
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

    // Event bindings
    els.btnBack?.addEventListener("click", () => {
        document.body.dataset.mobileView = "list";
        clearTimeout(state.pollTimer);
        state.activeSessionId = null;
        updateUrlHash(null, true);
        renderSessionList();
    });

    window.addEventListener("popstate", () => {
        const sid = readHashSessionId();
        if (sid) {
            selectSession(sid, false);
        } else {
            document.body.dataset.mobileView = "list";
            clearTimeout(state.pollTimer);
            state.activeSessionId = null;
            renderSessionList();
        }
    });

    els.sessionSearch?.addEventListener("input", () => {
        state.filterQuery = els.sessionSearch.value;
        renderSessionList();
    });

    els.btnRefreshSessions?.addEventListener("click", () => loadSessions(false));
    els.btnRefreshChat?.addEventListener("click", () => fetchSessionWindow(false));
    els.btnLoadOlder?.addEventListener("click", loadOlderMessages);

    els.msgLimitSelect?.addEventListener("change", () => {
        state.messageLimit = Number(els.msgLimitSelect.value || 12);
        fetchSessionWindow(true);
    });

    els.composerInput?.addEventListener("input", autoGrowComposer);
    els.composerInput?.addEventListener("keydown", e => {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            const val = els.composerInput.value;
            els.composerInput.value = "";
            autoGrowComposer();
            sendMessageText(val);
        }
    });

    els.composerForm?.addEventListener("submit", e => {
        e.preventDefault();
        const val = els.composerInput.value;
        els.composerInput.value = "";
        autoGrowComposer();
        sendMessageText(val);
    });

    els.btnNewSession?.addEventListener("click", openSpawnDialog);
    els.btnEmptyNew?.addEventListener("click", openSpawnDialog);
    els.btnCloseSpawn?.addEventListener("click", () => els.spawnDialog.close());
    els.btnCancelSpawn?.addEventListener("click", () => els.spawnDialog.close());
    els.spawnForm?.addEventListener("submit", submitSpawnSession);
    els.btnThemeToggle?.addEventListener("click", toggleTheme);

    document.addEventListener("visibilitychange", () => {
        if (document.hidden) {
            clearTimeout(state.pollTimer);
        } else {
            loadSessions(true);
            if (state.activeSessionId) {
                pollDelta();
            }
        }
    });

    // Initial boot
    loadSessions(false);
    state.listTimer = setInterval(() => {
        if (!document.hidden) {
            loadSessions(true);
        }
    }, 20000);
})();
