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
        sectionPinned: locEl?.dataset.sectionPinned || "Pinned",
        sectionActive: locEl?.dataset.sectionActive || "Active",
        sectionInactive: locEl?.dataset.sectionInactive || "Inactive",
        sectionArchived: locEl?.dataset.sectionArchived || "Archived",
        pinSession: locEl?.dataset.pinSession || "Pin session",
        unpinSession: locEl?.dataset.unpinSession || "Unpin session",
        renameSession: locEl?.dataset.renameSession || "Rename session",
        archiveSession: locEl?.dataset.archiveSession || "Archive session",
        unarchiveSession: locEl?.dataset.unarchiveSession || "Unarchive session",
        showArchived: locEl?.dataset.showArchived || "Show archived sessions",
        hideArchived: locEl?.dataset.hideArchived || "Hide archived sessions",
        markRead: locEl?.dataset.markRead || "Mark as read",
        markUnread: locEl?.dataset.markUnread || "Mark as unread",
        moreActions: locEl?.dataset.moreActions || "Session actions",
        thinking: locEl?.dataset.statusThinking || "Working",
        ready: locEl?.dataset.statusReady || "Ready for review",
        online: locEl?.dataset.statusOnline || "Active",
        idle: locEl?.dataset.statusIdle || "Idle",
        archivedStatus: locEl?.dataset.statusArchived || "Archived",
        attention: locEl?.dataset.statusAttention || "Needs attention",
        failed: locEl?.dataset.statusFailed || "Failed",
        stop: locEl?.dataset.stop || "Stop",
        stopping: locEl?.dataset.stopping || "Stopping...",
        queued: locEl?.dataset.queued || "Queued",
        sending: locEl?.dataset.sending || "Sending...",
        saving: locEl?.dataset.saving || "Saving...",
        save: locEl?.dataset.save || "Save",
        spawning: locEl?.dataset.spawning || "Spawning...",
        createSession: locEl?.dataset.createSession || "Create Session",
        toolsPrefix: locEl?.dataset.toolsPrefix || "Tools",
        noMachines: locEl?.dataset.noMachines || "No machines found",
        copy: locEl?.dataset.copy || "Copy",
        copied: locEl?.dataset.copied || "Copied",
        modelDefault: locEl?.dataset.modelDefault || "Default",
        modelDefaultDesc: locEl?.dataset.modelDefaultDesc || "Use backend default model",
        modelCustom: locEl?.dataset.modelCustom || "Custom model...",
        modelSwitching: locEl?.dataset.modelSwitching || "Switching...",
        modelPending: locEl?.dataset.modelPending || "Applying on runner",
        switchModel: locEl?.dataset.switchModel || "Switch runtime model",
        apply: locEl?.dataset.apply || "Apply",
        offline: locEl?.dataset.offline || "Offline — waiting for connection",
        netTooltip: locEl?.dataset.netTooltip || "Total API payload transferred in this tab"
    };

    const csrfInput = document.querySelector('#csrf-form input[name="__RequestVerificationToken"]');
    const csrfToken = appEl.dataset.csrf || csrfInput?.value || "";

    const els = {
        netBadge: document.getElementById("net-badge"),
        errorToast: document.getElementById("error-toast"),
        btnBack: document.getElementById("btn-back-sessions"),
        btnNewSession: document.getElementById("btn-new-session"),
        btnEmptyNew: document.getElementById("btn-empty-new"),
        btnTopbarMenu: document.getElementById("btn-topbar-menu"),
        topbarMenu: document.getElementById("topbar-menu"),
        btnThemeToggle: document.getElementById("btn-theme-toggle"),
        sessionSearch: document.getElementById("session-search"),
        btnClearSearch: document.getElementById("btn-clear-search"),
        btnToggleArchived: document.getElementById("btn-toggle-archived"),
        btnRefreshSessions: document.getElementById("btn-refresh-sessions"),
        sessionList: document.getElementById("session-list"),
        chatEmptyState: document.getElementById("chat-empty-state"),
        chatActiveView: document.getElementById("chat-active-view"),
        chatStatusDot: document.getElementById("chat-status-dot"),
        chatTitle: document.getElementById("chat-title"),
        btnModelPicker: document.getElementById("btn-model-picker"),
        chatModelLabel: document.getElementById("chat-model-label"),
        chatModelSync: document.getElementById("chat-model-sync"),
        modelPickerMenu: document.getElementById("model-picker-menu"),
        btnSessionInfo: document.getElementById("btn-session-info"),
        sessionInfoPopover: document.getElementById("session-info-popover"),
        infoStatus: document.getElementById("info-status"),
        infoBackend: document.getElementById("info-backend"),
        infoModel: document.getElementById("info-model"),
        infoRowHost: document.getElementById("info-row-host"),
        infoHost: document.getElementById("info-host"),
        infoRowPath: document.getElementById("info-row-path"),
        infoPath: document.getElementById("info-path"),
        btnCopyInfoPath: document.getElementById("btn-copy-info-path"),
        infoSessionId: document.getElementById("info-session-id"),
        btnCopyInfoId: document.getElementById("btn-copy-info-id"),
        btnChatActions: document.getElementById("btn-chat-actions"),
        chatActionMenu: document.getElementById("chat-action-menu"),
        chatMenuRename: document.getElementById("chat-menu-rename"),
        chatMenuPin: document.getElementById("chat-menu-pin"),
        chatMenuLabelPin: document.getElementById("chat-menu-label-pin"),
        chatMenuRead: document.getElementById("chat-menu-read"),
        chatMenuLabelRead: document.getElementById("chat-menu-label-read"),
        chatMenuRefresh: document.getElementById("chat-menu-refresh"),
        chatMenuArchive: document.getElementById("chat-menu-archive"),
        chatMenuLabelArchive: document.getElementById("chat-menu-label-archive"),
        windowLimitPills: Array.from(document.querySelectorAll("[data-msg-limit]")),
        chatScroll: document.getElementById("chat-scroll"),
        olderWrap: document.getElementById("older-wrap"),
        btnLoadOlder: document.getElementById("btn-load-older"),
        messageList: document.getElementById("message-list"),
        thinkingBar: document.getElementById("thinking-bar"),
        composerForm: document.getElementById("composer-form"),
        composerInput: document.getElementById("composer-input"),
        btnAbortSession: document.getElementById("btn-abort-session"),
        abortBtnLabel: document.getElementById("abort-btn-label"),
        btnSendMsg: document.getElementById("btn-send-msg"),
        rowActionMenu: document.getElementById("row-action-menu"),
        menuBtnRename: document.getElementById("menu-btn-rename"),
        menuBtnPin: document.getElementById("menu-btn-pin"),
        menuLabelPin: document.getElementById("menu-label-pin"),
        menuBtnRead: document.getElementById("menu-btn-read"),
        menuLabelRead: document.getElementById("menu-label-read"),
        menuBtnArchive: document.getElementById("menu-btn-archive"),
        menuLabelArchive: document.getElementById("menu-label-archive"),
        renameDialog: document.getElementById("rename-dialog"),
        renameForm: document.getElementById("rename-form"),
        renameTitleInput: document.getElementById("rename-title-input"),
        btnCloseRename: document.getElementById("btn-close-rename"),
        btnCancelRename: document.getElementById("btn-cancel-rename"),
        btnSubmitRename: document.getElementById("btn-submit-rename"),
        modelDialog: document.getElementById("model-dialog"),
        modelForm: document.getElementById("model-form"),
        customModelInput: document.getElementById("custom-model-input"),
        btnCloseModel: document.getElementById("btn-close-model"),
        btnCancelModel: document.getElementById("btn-cancel-model"),
        btnSubmitModel: document.getElementById("btn-submit-model"),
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
        spawnModel: document.getElementById("spawn-model"),
        spawnModelsList: document.getElementById("spawn-models-list"),
        spawnInitialMsg: document.getElementById("spawn-initial-msg")
    };

    const MORE_ICON_SVG = '<svg viewBox="0 0 24 24" width="14" height="14" fill="currentColor"><circle cx="5" cy="12" r="1.8"/><circle cx="12" cy="12" r="1.8"/><circle cx="19" cy="12" r="1.8"/></svg>';
    const CHECK_ICON_SVG = '<svg class="lh-model-option-check" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>';
    const EDIT_ICON_SVG = '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 20h9"/><path d="M16.5 3.5a2.12 2.12 0 0 1 3 3L7 19l-4 1 1-4Z"/></svg>';

    const encoder = new TextEncoder();
    const state = {
        totalBytes: 0,
        sessions: [],
        filterQuery: "",
        showArchived: false,
        activeSessionId: null,
        activeSession: null,
        engagedSessionId: null,
        menuSessionId: null,
        renameSessionId: null,
        topbarMenuOpen: false,
        modelMenuOpen: false,
        infoPopoverOpen: false,
        chatMenuOpen: false,
        switchingModel: false,
        modelsByBackend: new Map(),
        spawnModelsByBackend: {},
        markedReadSeq: new Map(),
        messages: [],
        optimisticMessages: [],
        latestSeq: 0,
        oldestSeq: null,
        hasOlder: false,
        messageLimit: 12,
        pollTimer: null,
        listTimer: null,
        loadingChat: false,
        sending: false,
        aborting: false,
        archivingSessionIds: new Set()
    };

    let cachedMarkdownRenderer = null;

    function formatTransferredBytes(bytes) {
        if (bytes < 1024 * 1024) {
            return `${(bytes / 1024).toFixed(1)} KB`;
        }
        return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
    }

    function addTransferredBytes(rawText) {
        if (!rawText) {
            return;
        }
        state.totalBytes += encoder.encode(rawText).length;
        if (els.netBadge) {
            els.netBadge.textContent = formatTransferredBytes(state.totalBytes);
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

    async function copyTextToClipboard(text) {
        if (!text) {
            return false;
        }
        if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
            try {
                await navigator.clipboard.writeText(text);
                return true;
            } catch {
                // Fall back to execCommand when Clipboard API permission is restricted.
            }
        }
        try {
            const ta = document.createElement("textarea");
            ta.value = text;
            ta.setAttribute("readonly", "");
            ta.style.position = "fixed";
            ta.style.opacity = "0";
            document.body.appendChild(ta);
            ta.select();
            const copied = document.execCommand("copy");
            ta.remove();
            return copied;
        } catch {
            return false;
        }
    }

    function flashCopyFeedback(btnEl) {
        if (!btnEl) {
            return;
        }
        btnEl.textContent = L.copied;
        btnEl.classList.add("is-copied");
        setTimeout(() => {
            btnEl.textContent = L.copy;
            btnEl.classList.remove("is-copied");
        }, 1400);
    }

    function normalizeFileUrl(href) {
        const raw = String(href || "").trim();
        try {
            const parsed = new URL(raw);
            let pathname = decodeURIComponent(parsed.pathname || "");
            if (/^\/[a-zA-Z]:\//.test(pathname)) {
                pathname = pathname.slice(1);
            }
            const hashSuffix = parsed.hash ? parsed.hash.replace(/^#/, ":") : "";
            return (pathname || raw) + hashSuffix;
        } catch {
            return raw.replace(/^file:\/\//i, "");
        }
    }

    function getAiursoftMarkdownRenderer() {
        if (cachedMarkdownRenderer) {
            return cachedMarkdownRenderer;
        }

        const ui = window.AiursoftMarkdownUi;
        if (!ui || typeof ui.createMarkdownIt !== "function") {
            return null;
        }

        const md = ui.createMarkdownIt({
            breaks: false,
            linkify: true,
            typographer: false
        });

        // Allow file:// references in Markdown AST while preserving strict XSS blocking (javascript:, data:, vbscript:).
        const origValidate = md.validateLink.bind(md);
        md.validateLink = url => /^file:\/\//i.test(String(url || "").trim()) || origValidate(url);

        const defaultRender = (tokens, idx, options, env, self) => self.renderToken(tokens, idx, options);
        const origLinkOpen = md.renderer.rules.link_open || defaultRender;
        const origLinkClose = md.renderer.rules.link_close || defaultRender;

        md.renderer.rules.link_open = (tokens, idx, options, env, self) => {
            const href = tokens[idx].attrGet("href") || "";
            if (/^file:\/\//i.test(href)) {
                if (!Array.isArray(env.__lhLinkCloseTags)) {
                    env.__lhLinkCloseTags = [];
                }
                env.__lhLinkCloseTags.push("</span>");
                const cleanPath = normalizeFileUrl(href);
                const safePath = escapeHtml(cleanPath);
                return `<span class="lh-file-ref" role="button" tabindex="0" title="${safePath}" data-file-path="${safePath}">`;
            }
            if (Array.isArray(env.__lhLinkCloseTags) && env.__lhLinkCloseTags.length > 0) {
                env.__lhLinkCloseTags.push(null);
            }
            return origLinkOpen(tokens, idx, options, env, self);
        };

        md.renderer.rules.link_close = (tokens, idx, options, env, self) => {
            if (Array.isArray(env.__lhLinkCloseTags) && env.__lhLinkCloseTags.length > 0) {
                const customClose = env.__lhLinkCloseTags.pop();
                if (customClose) {
                    return customClose;
                }
            }
            return origLinkClose(tokens, idx, options, env, self);
        };

        cachedMarkdownRenderer = md;
        return cachedMarkdownRenderer;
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
                let langAttr = "";
                const firstNewline = codeBlock.indexOf("\n");
                if (firstNewline >= 0) {
                    const firstLine = codeBlock.slice(0, firstNewline).trim();
                    if (/^[a-zA-Z0-9_+-]{1,24}$/.test(firstLine)) {
                        langAttr = ` class="language-${escapeHtml(firstLine.toLowerCase())}"`;
                        codeBlock = codeBlock.slice(firstNewline + 1);
                    }
                }
                htmlParts.push(`<pre><code${langAttr}>${escapeHtml(codeBlock.replace(/\n$/, ""))}</code></pre>`);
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

    function decorateCodeBlocks(container) {
        const preNodes = Array.from(container.querySelectorAll("pre"));
        for (const pre of preNodes) {
            if (pre.parentElement?.classList.contains("lh-code-block")) {
                continue;
            }

            const codeEl = pre.querySelector("code");
            let lang = "";
            if (codeEl) {
                const langMatch = codeEl.className.match(/\blanguage-([a-zA-Z0-9_+-]+)/);
                if (langMatch) {
                    lang = langMatch[1];
                }
            }

            const wrapper = document.createElement("div");
            wrapper.className = "lh-code-block";

            const header = document.createElement("div");
            header.className = "lh-code-header";

            const langSpan = document.createElement("span");
            langSpan.className = "lh-code-lang";
            langSpan.textContent = lang || "code";

            const copyBtn = document.createElement("button");
            copyBtn.type = "button";
            copyBtn.className = "lh-code-copy";
            copyBtn.textContent = L.copy;

            header.appendChild(langSpan);
            header.appendChild(copyBtn);

            pre.parentNode?.insertBefore(wrapper, pre);
            wrapper.appendChild(header);
            wrapper.appendChild(pre);
        }
    }

    function renderAgentMarkdownInto(bodyDiv, rawText) {
        bodyDiv.className = "msg-body markdown-content";
        const text = String(rawText ?? "");
        if (!text) {
            bodyDiv.textContent = "";
            return;
        }

        const md = getAiursoftMarkdownRenderer();
        if (md) {
            bodyDiv.innerHTML = md.render(text);
            window.AiursoftMarkdownUi?.enhanceMarkdown?.({
                container: bodyDiv,
                tableClassNames: ["lh-md-table"],
                tableWrapperClassName: "lh-table-wrap",
                openLinksInNewTab: true
            });
        } else {
            bodyDiv.innerHTML = renderLiteMarkdown(text);
        }

        decorateCodeBlocks(bodyDiv);
    }

    function renderAgentIconSvg(backend) {
        const b = String(backend || "").toLowerCase();
        if (b === "agy" || b.includes("antigravity")) {
            return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 3.5L4.5 19.5l3.3-1.6L12 9.4l4.2 8.5 3.3 1.6L12 3.5z"/></svg>';
        }
        if (b === "codex" || b.includes("openai")) {
            return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round"><polygon points="12 2.8 19.8 7.3 19.8 16.7 12 21.2 4.2 16.7 4.2 7.3"/><circle cx="12" cy="12" r="3.2"/></svg>';
        }
        if (b === "claude") {
            return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M12 3v18M3 12h18M5.6 5.6l12.8 12.8M18.4 5.6L5.6 18.4"/></svg>';
        }
        if (b === "gemini") {
            return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linejoin="round"><path d="M12 2.8c1.4 5.2 4 7.8 9.2 9.2-5.2 1.4-7.8 4-9.2 9.2-1.4-5.2-4-7.8-9.2-9.2 5.2-1.4 7.8-4 9.2-9.2z"/></svg>';
        }
        return '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="5 8 10 12 5 16"/><line x1="12" y1="16" x2="19" y2="16"/></svg>';
    }

    function rememberSessionModels(session) {
        if (!session || !Array.isArray(session.availableModels) || session.availableModels.length === 0) {
            return;
        }
        const backendKey = String(session.backend || "").trim().toLowerCase();
        if (backendKey) {
            state.modelsByBackend.set(backendKey, session.availableModels);
        }
    }

    function resolveAvailableModels(session) {
        if (Array.isArray(session?.availableModels) && session.availableModels.length > 0) {
            return session.availableModels;
        }
        const backendKey = String(session?.backend || "").trim().toLowerCase();
        if (backendKey && state.modelsByBackend.has(backendKey)) {
            return state.modelsByBackend.get(backendKey) || [];
        }
        if (backendKey && Array.isArray(state.spawnModelsByBackend[backendKey])) {
            return state.spawnModelsByBackend[backendKey];
        }
        return [];
    }

    function getAttentionRank(attentionState) {
        switch (attentionState) {
            case "action":
                return 0;
            case "permission":
                return 1;
            case "failed":
                return 2;
            case "working":
                return 3;
            case "ready":
                return 4;
            case "unread":
                return 5;
            case "pending":
                return 6;
            default:
                return 10;
        }
    }

    function getSectionRank(section) {
        if (section === "pinned") {
            return 0;
        }
        if (section === "active") {
            return 1;
        }
        if (section === "archived") {
            return 3;
        }
        return 2;
    }

    function normalizeSession(s) {
        rememberSessionModels(s);
        const archived = Boolean(s.archived);
        const pinned = !archived && Boolean(s.pinned);
        const section = archived ? "archived" : (pinned ? "pinned" : (s.active ? "active" : "inactive"));
        const meaningfulActivityAt = s.meaningfulActivityAt || Math.max(s.updatedAt || 0, s.createdAt || 0);
        const attentionState = archived ? "quiet" : (s.attentionState || (s.thinking ? "working" : "quiet"));
        const normalized = {
            ...s,
            archived,
            pinned,
            section,
            meaningfulActivityAt,
            attentionState,
            thinking: !archived && Boolean(s.thinking),
            hasUnread: !archived && Boolean(s.hasUnread),
            modelPendingSync: Boolean(s.modelPendingSync)
        };

        const clientReadSeq = state.markedReadSeq.get(normalized.id);
        if (!archived && typeof clientReadSeq === "number" && (normalized.seq || 0) <= clientReadSeq) {
            applyLocalReadState(normalized, "read");
        }
        return normalized;
    }

    function sortSessionsInPlace() {
        state.sessions.sort((a, b) => {
            const secDiff = getSectionRank(a.section) - getSectionRank(b.section);
            if (secDiff !== 0) {
                return secDiff;
            }

            if (a.section === "archived") {
                const archDiff = (b.archivedAt || b.meaningfulActivityAt || 0) - (a.archivedAt || a.meaningfulActivityAt || 0);
                if (archDiff !== 0) {
                    return archDiff;
                }
                return (b.createdAt || 0) - (a.createdAt || 0);
            }

            const rankA = getAttentionRank(a.attentionState);
            const rankB = getAttentionRank(b.attentionState);
            if (rankA !== rankB) {
                return rankA - rankB;
            }

            if (a.section === "pinned") {
                if (rankA < 10) {
                    const actDiff = (b.meaningfulActivityAt || 0) - (a.meaningfulActivityAt || 0);
                    if (actDiff !== 0) {
                        return actDiff;
                    }
                }
                const orderA = typeof a.pinnedOrder === "number" ? a.pinnedOrder : Number.MAX_SAFE_INTEGER;
                const orderB = typeof b.pinnedOrder === "number" ? b.pinnedOrder : Number.MAX_SAFE_INTEGER;
                if (orderA !== orderB) {
                    return orderA - orderB;
                }
                return (b.meaningfulActivityAt || 0) - (a.meaningfulActivityAt || 0);
            }

            const actDiff = (b.meaningfulActivityAt || 0) - (a.meaningfulActivityAt || 0);
            if (actDiff !== 0) {
                return actDiff;
            }
            return (b.createdAt || 0) - (a.createdAt || 0);
        });
    }

    const baseDocumentTitle = (document.title || "LightHappier").trim() || "LightHappier";
    const shortBrandTitle = /^Aiursoft\s+/i.test(baseDocumentTitle) && baseDocumentTitle.length > 14
        ? baseDocumentTitle.replace(/^Aiursoft\s+/i, "").trim()
        : baseDocumentTitle;

    function resolveCoreDocumentTitle() {
        const activeId = state.activeSessionId;
        if (!activeId) {
            return baseDocumentTitle;
        }
        const activeObj = state.sessions.find(s => s.id === activeId) ||
            (state.activeSession?.id === activeId ? state.activeSession : null);
        const sessionTitle = String(activeObj?.title || activeId || "").trim();
        return sessionTitle ? `${sessionTitle} \u2014 ${shortBrandTitle}` : baseDocumentTitle;
    }
    const faviconLinkEl = document.getElementById("app-favicon") || document.querySelector('link[rel~="icon"]');
    const defaultFaviconHref = faviconLinkEl?.getAttribute("href") || "/favicon.svg";
    let lastFaviconTone = "quiet";
    let lastAppliedAppBadge = -1;

    function buildBadgedFaviconDataUri(dotColor) {
        const svg =
            `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">` +
            `<rect x="4" y="4" width="52" height="52" rx="14" fill="#0f172a" stroke="#334155" stroke-width="2.5"/>` +
            `<path d="M33.5 13L18 33h11.5L26.5 47 42 27H30.5L33.5 13z" fill="#60a5fa"/>` +
            `<circle cx="50" cy="50" r="12.5" fill="${dotColor}" stroke="#090d16" stroke-width="3.5"/>` +
            `</svg>`;
        return `data:image/svg+xml,${encodeURIComponent(svg)}`;
    }

    function syncStatusFavicon(tone) {
        if (!faviconLinkEl || tone === lastFaviconTone) {
            return;
        }
        lastFaviconTone = tone;
        faviconLinkEl.dataset.faviconState = tone;

        const colorByTone = {
            failed: "#ef4444",
            urgent: "#f59e0b",
            ready: "#22c55e",
            working: "#3b82f6"
        };
        const dotColor = colorByTone[tone];
        faviconLinkEl.setAttribute("href", dotColor ? buildBadgedFaviconDataUri(dotColor) : defaultFaviconHref);
    }

    function syncAttentionBadges() {
        let urgentCount = 0;
        let failedCount = 0;
        let unreadCount = 0;
        let workingCount = 0;

        for (const s of state.sessions) {
            if (s.archived) {
                continue;
            }
            const att = s.attentionState || (s.thinking ? "working" : "quiet");
            if (att === "failed") {
                urgentCount += 1;
                failedCount += 1;
            } else if (att === "action" || att === "permission") {
                urgentCount += 1;
            } else if (att === "ready" || att === "unread" || (s.hasUnread && att !== "working")) {
                unreadCount += 1;
            }

            if (att === "working" || s.thinking) {
                workingCount += 1;
            }
        }

        const badgeCount = urgentCount + unreadCount;
        appEl.dataset.badgeCount = String(badgeCount);
        appEl.dataset.urgentCount = String(urgentCount);
        appEl.dataset.unreadCount = String(unreadCount);
        appEl.dataset.workingCount = String(workingCount);

        const coreTitle = resolveCoreDocumentTitle();
        let nextTitle = coreTitle;
        if (badgeCount > 0 && urgentCount > 0) {
            nextTitle = `(${badgeCount} !) ${coreTitle}`;
        } else if (badgeCount > 0) {
            nextTitle = `(${badgeCount}) ${coreTitle}`;
        } else if (workingCount > 0) {
            nextTitle = `[${workingCount} ${L.thinking}] ${coreTitle}`;
        }

        if (document.title !== nextTitle) {
            document.title = nextTitle;
        }

        if (badgeCount !== lastAppliedAppBadge) {
            lastAppliedAppBadge = badgeCount;
            try {
                if (badgeCount > 0 && typeof navigator.setAppBadge === "function") {
                    Promise.resolve(navigator.setAppBadge(badgeCount)).catch(() => {});
                } else if (badgeCount === 0 && typeof navigator.clearAppBadge === "function") {
                    Promise.resolve(navigator.clearAppBadge()).catch(() => {});
                }
            } catch {
                // App Badging API may be restricted in non-installed contexts.
            }
        }

        const faviconTone = failedCount > 0
            ? "failed"
            : urgentCount > 0
                ? "urgent"
                : unreadCount > 0
                    ? "ready"
                    : workingCount > 0
                        ? "working"
                        : "quiet";
        syncStatusFavicon(faviconTone);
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
        const days = Math.floor(diffSec / 86400);
        if (days < 7) {
            return `${days}d`;
        }
        return `${Math.floor(days / 7)}w`;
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

    function compactPath(rawPath) {
        const p = String(rawPath || "").trim();
        if (!p) {
            return "";
        }
        if (p === "/home/anduin") {
            return "~";
        }
        if (p.startsWith("/home/anduin/")) {
            return `~/${p.slice("/home/anduin/".length)}`;
        }
        return p;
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

    function renderAttentionIndicatorHtml(s) {
        const att = s.attentionState || "quiet";
        const lastTs = s.meaningfulActivityAt || Math.max(s.updatedAt || 0, s.activeAt || 0, s.createdAt || 0);

        switch (att) {
            case "working":
                return `<span class="lh-dot-working${s.hasUnread ? " has-unread" : ""}" data-dot="working" title="${escapeHtml(L.thinking)}"></span>`;
            case "ready":
                return `<span class="lh-dot lh-dot-ready" data-dot="ready" title="${escapeHtml(L.ready)}"></span>`;
            case "unread":
                return `<span class="lh-dot lh-dot-unread" data-dot="unread" title="Unread"></span>`;
            case "permission":
            case "action":
                return `<span class="lh-dot lh-dot-warn" data-dot="warn" title="${escapeHtml(L.attention)}"></span>`;
            case "failed":
                return `<span class="lh-dot lh-dot-failed" data-dot="failed" title="${escapeHtml(L.failed)}"></span>`;
            case "pending":
                return `<span class="lh-dot lh-dot-pending" data-dot="pending" title="${escapeHtml(L.queued)}"></span>`;
            default:
                return `<span class="session-time">${escapeHtml(formatRelativeTime(lastTs))}</span>`;
        }
    }

    function renderHeaderIndicatorHtml(s) {
        const att = s.attentionState || "quiet";
        if (att === "working" || s.thinking) {
            return `<span class="lh-dot-working"></span>`;
        }
        if (att === "permission" || att === "action") {
            return `<span class="lh-dot lh-dot-warn"></span>`;
        }
        if (att === "failed") {
            return `<span class="lh-dot lh-dot-failed"></span>`;
        }
        if (att === "ready" || s.active) {
            return `<span class="lh-header-dot-online"></span>`;
        }
        return `<span class="lh-header-dot-idle"></span>`;
    }

    function positionFloatingMenu(menuEl, anchorRect, alignRight = true) {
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

    function closeAllPopovers(except = null) {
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
            renderSessionList();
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

    function toggleTopbarMenu() {
        if (!els.topbarMenu || !els.btnTopbarMenu) {
            return;
        }
        if (state.topbarMenuOpen) {
            closeAllPopovers();
            return;
        }
        closeAllPopovers("topbar");
        els.topbarMenu.hidden = false;
        state.topbarMenuOpen = true;
        els.btnTopbarMenu.setAttribute("aria-expanded", "true");
        positionFloatingMenu(els.topbarMenu, els.btnTopbarMenu.getBoundingClientRect(), true);
    }

    function formatSessionStatusLabel(session) {
        if (session.archived) {
            return L.archivedStatus;
        }
        const att = session.attentionState || "quiet";
        if (session.thinking || att === "working") {
            return L.thinking;
        }
        if (att === "permission" || att === "action") {
            return L.attention;
        }
        if (att === "failed") {
            return L.failed;
        }
        if (att === "ready") {
            return L.ready;
        }
        return session.active ? L.online : L.idle;
    }

    function populateSessionInfoPopover(session) {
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

    function toggleSessionInfoPopover() {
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

    function syncChatActionMenuState(session) {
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

    function toggleChatActionMenu() {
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

    function renderSessionList() {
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
                    selectSession(s.id, true, { markRead: true });
                });

                row.addEventListener("keydown", e => {
                    if (e.target !== row) {
                        return;
                    }
                    if (e.key === "Enter" || e.key === " ") {
                        e.preventDefault();
                        closeAllPopovers();
                        selectSession(s.id, true, { markRead: true });
                    }
                });

                frag.appendChild(row);
            }
        }

        els.sessionList.replaceChildren(frag);
    }

    function openActionMenu(sessionId, anchorX, anchorY) {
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

    function openModelPickerMenu() {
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

    function toggleModelPickerMenu() {
        if (state.modelMenuOpen) {
            closeAllPopovers();
        } else {
            openModelPickerMenu();
        }
    }

    function openCustomModelDialog() {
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

    async function switchSessionModel(sessionId, nextModelId) {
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

    async function submitCustomModel(e) {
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

    function applyLocalReadState(session, targetState) {
        if (targetState === "read") {
            session.hasUnread = false;
            session.lastViewedSessionSeq = session.seq || 0;
            if (session.attentionState === "ready" ||
                session.attentionState === "unread" ||
                (session.attentionState === "failed" && session.latestTurnStatus === "failed")) {
                session.attentionState = session.thinking
                    ? "working"
                    : (session.active && session.pendingCount > 0 ? "pending" : "quiet");
            }
        } else {
            session.hasUnread = true;
            session.lastViewedSessionSeq = Math.max(0, (session.seq || 1) - 1);
            if (session.attentionState === "quiet" || session.attentionState === "pending") {
                session.attentionState = session.latestTurnStatus === "completed" ? "ready" : "unread";
            }
        }
    }

    async function setSessionReadState(sessionId, targetState, silent = false) {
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

    async function toggleSessionPin(sessionId) {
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

    function openRenameDialog(sessionId) {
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

    async function submitRenameSession(e) {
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

    function syncChatHeaderControls(session) {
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

            els.chatModelLabel.textContent = displayLabel;
            els.btnModelPicker.dataset.modelId = currentId;
            els.btnModelPicker.dataset.modelPending = session.modelPendingSync ? "true" : "false";
            els.btnModelPicker.classList.toggle("is-custom", Boolean(currentId));
            els.btnModelPicker.classList.toggle("is-pending", Boolean(session.modelPendingSync));

            if (els.chatModelSync) {
                els.chatModelSync.hidden = !session.modelPendingSync;
            }

            const tooltip = currentId
                ? `${L.switchModel} (${currentId}${session.modelPendingSync ? ` \u00b7 ${L.modelPending}` : ""})`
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

    async function abortActiveSession() {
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
            } else if (state.activeSession && state.activeSession.id === sid) {
                state.activeSession.thinking = false;
                if (state.activeSession.attentionState === "working") {
                    state.activeSession.attentionState = "quiet";
                }
                syncChatHeaderControls(state.activeSession);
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

    function syncArchivedToggleButton() {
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

    async function toggleShowArchived() {
        closeAllPopovers();
        state.showArchived = !state.showArchived;
        syncArchivedToggleButton();

        if (!state.showArchived && state.activeSession?.archived) {
            clearTimeout(state.pollTimer);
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

    async function toggleSessionArchive(sessionId) {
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
            }
            renderSessionList();
        } catch (err) {
            showError(err.message);
        } finally {
            state.archivingSessionIds.delete(sessionId);
        }
    }

    function updateActiveSessionHeader(rawSession) {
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

            const bubble = document.createElement("div");
            bubble.className = "msg-bubble";
            if (isUser) {
                bubble.textContent = m.text || "";
            } else {
                const bodyDiv = document.createElement("div");
                renderAgentMarkdownInto(bodyDiv, m.text || "");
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
            const match = String(entry).match(/^(.*?)\s*\u00d7(\d+)$/);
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

        return Array.from(counts.entries()).map(([name, count]) => (count > 1 ? `${name} \u00d7${count}` : name));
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

    const offlineBannerEl = document.getElementById("offline-banner");
    const syncCadence = {
        fgWorkingListMs: Number(appEl.dataset.fgWorkingListMs || 10000),
        fgActiveListMs: Number(appEl.dataset.fgActiveListMs || 20000),
        fgIdleListMs: Number(appEl.dataset.fgIdleListMs || 35000),
        bgWorkingListMs: Number(appEl.dataset.bgWorkingListMs || 30000),
        bgIdleListMs: Number(appEl.dataset.bgIdleListMs || 120000),
        resumeDedupeMs: Number(appEl.dataset.resumeDedupeMs || 1200)
    };
    const syncState = {
        inFlightSessions: null,
        lastListSyncAt: 0
    };

    function isBrowserOffline() {
        return navigator.onLine === false;
    }

    function updateOfflineUi(offline) {
        if (offlineBannerEl) {
            offlineBannerEl.hidden = !offline;
        }
        if (els.netBadge) {
            els.netBadge.classList.toggle("is-offline", offline);
            els.netBadge.title = offline ? L.offline : L.netTooltip;
        }
    }

    function computeAdaptiveListIntervalMs() {
        if (appEl.dataset.configured !== "true" || isBrowserOffline()) {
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

    function scheduleNextListSync() {
        clearTimeout(state.listTimer);
        const offline = isBrowserOffline();
        updateOfflineUi(offline);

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

    async function loadSessions(silent = false) {
        if (appEl.dataset.configured !== "true") {
            syncAttentionBadges();
            els.sessionList.innerHTML = `<div class="lh-empty-hint">${escapeHtml(L.noSessions)}</div>`;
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
                state.sessions = (res.sessions || []).map(raw => {
                    const normalized = normalizeSession(raw);
                    if (!Array.isArray(normalized.availableModels) && prevModelsBySession.has(normalized.id)) {
                        normalized.availableModels = prevModelsBySession.get(normalized.id);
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
                        state.activeSession = updatedActive;
                        syncChatHeaderControls(updatedActive);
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

    async function selectSession(sessionId, pushHistory = true, options = {}) {
        if (!sessionId) {
            return;
        }

        closeAllPopovers();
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

        document.body.dataset.mobileView = "chat";
        updateUrlHash(sessionId, pushHistory);

        els.chatEmptyState.hidden = true;
        els.chatActiveView.hidden = false;
        if (cached && shouldMarkRead && cached.hasUnread) {
            setSessionReadState(sessionId, "read", true);
        }

        renderSessionList();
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
        if (!sid || document.hidden || isBrowserOffline() || state.loadingChat) {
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
        if (!state.activeSessionId || document.hidden || isBrowserOffline()) {
            appEl.dataset.chatPollPaused = "true";
            return;
        }

        appEl.dataset.chatPollPaused = "false";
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

        state.engagedSessionId = sid;
        const activeRow = state.sessions.find(s => s.id === sid);
        if (activeRow?.hasUnread) {
            setSessionReadState(sid, "read", true);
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

    function syncSpawnModelSuggestions() {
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

    async function openSpawnDialog() {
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

    function syncThemeColorMeta(theme) {
        const themeMeta = document.getElementById("meta-theme-color");
        if (themeMeta) {
            themeMeta.setAttribute("content", theme === "dark" ? "#111827" : "#ffffff");
        }
    }

    async function toggleTheme() {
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

    function setSearchQuery(nextVal) {
        state.filterQuery = nextVal;
        if (els.sessionSearch && els.sessionSearch.value !== nextVal) {
            els.sessionSearch.value = nextVal;
        }
        if (els.btnClearSearch) {
            els.btnClearSearch.hidden = !nextVal;
        }
        renderSessionList();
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

    // Event bindings
    els.btnBack?.addEventListener("click", () => {
        closeAllPopovers();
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
    els.spawnBackend?.addEventListener("change", syncSpawnModelSuggestions);
    els.spawnForm?.addEventListener("submit", submitSpawnSession);
    els.btnThemeToggle?.addEventListener("click", toggleTheme);

    function resumeForegroundSync(forceImmediate = false) {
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

    document.addEventListener("visibilitychange", () => {
        if (document.hidden) {
            clearTimeout(state.pollTimer);
            appEl.dataset.chatPollPaused = "true";
            scheduleNextListSync();
        } else {
            resumeForegroundSync(false);
        }
    });

    window.addEventListener("pageshow", e => {
        if (e.persisted) {
            resumeForegroundSync(true);
        }
    });

    window.addEventListener("focus", () => {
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
    syncThemeColorMeta(document.documentElement.dataset.theme || "dark");
    syncArchivedToggleButton();
    scheduleNextPoll();
    loadSessions(false);
})();
