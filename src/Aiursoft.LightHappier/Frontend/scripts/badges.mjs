import { appEl, L, state } from "./context.mjs";
import { escapeHtml, formatRelativeTime } from "./api.mjs";

const baseDocumentTitle = (document.title || "LightHappier").trim() || "LightHappier";
const shortBrandTitle = /^Aiursoft\s+/i.test(baseDocumentTitle) && baseDocumentTitle.length > 14
    ? baseDocumentTitle.replace(/^Aiursoft\s+/i, "").trim()
    : baseDocumentTitle;

const faviconLinkEl = document.getElementById("app-favicon") || document.querySelector('link[rel~="icon"]');
const defaultFaviconHref = faviconLinkEl?.getAttribute("href") || "/favicon.svg";
let lastFaviconTone = "quiet";
let lastAppliedAppBadge = -1;

export function renderAgentIconSvg(backend) {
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

export function renderAttentionIndicatorHtml(s) {
    const att = s.attentionState || "quiet";
    const lastTs = s.meaningfulActivityAt || Math.max(s.updatedAt || 0, s.activeAt || 0, s.createdAt || 0);

    switch (att) {
        case "working": {
            const isPulse = state.workingIndicatorStyle === "pulse";
            const workingStyle = isPulse ? "pulse" : "spinner";
            const cls = `lh-dot-working${isPulse ? " is-pulse" : ""}${s.hasUnread ? " has-unread" : ""}`;
            return `<span class="${cls}" data-dot="working" data-working-style="${workingStyle}" title="${escapeHtml(L.thinking)}"></span>`;
        }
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

export function renderHeaderIndicatorHtml(s) {
    const att = s.attentionState || "quiet";
    if (att === "working" || s.thinking) {
        const pulseCls = state.workingIndicatorStyle === "pulse" ? " is-pulse" : "";
        return `<span class="lh-dot-working${pulseCls}"></span>`;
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

export function formatSessionStatusLabel(session) {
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

export function resolveCoreDocumentTitle() {
    const activeId = state.activeSessionId;
    if (!activeId) {
        return baseDocumentTitle;
    }
    const activeObj = state.sessions.find(s => s.id === activeId) ||
        (state.activeSession?.id === activeId ? state.activeSession : null);
    const sessionTitle = String(activeObj?.title || activeId || "").trim();
    return sessionTitle ? `${sessionTitle} \u2014 ${shortBrandTitle}` : baseDocumentTitle;
}

function buildBadgedFaviconDataUri(dotColor) {
    const svg =
        `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">` +
        `<rect x="4" y="4" width="52" height="52" rx="14" fill="#0f172a" stroke="#334155" stroke-width="2.5"/>` +
        `<path d="M33.5 13L18 33h11.5L26.5 47 42 27H30.5L33.5 13z" fill="#60a5fa"/>` +
        `<circle cx="50" cy="50" r="12.5" fill="${dotColor}" stroke="#090d16" stroke-width="3.5"/>` +
        `</svg>`;
    return `data:image/svg+xml,${encodeURIComponent(svg)}`;
}

export function syncStatusFavicon(tone) {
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

export function syncAttentionBadges() {
    if (!appEl) {
        return;
    }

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
