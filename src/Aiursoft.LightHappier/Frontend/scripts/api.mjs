import { csrfToken, els, L, offlineBannerEl, state } from "./context.mjs";

const encoder = new TextEncoder();

export function formatTransferredBytes(bytes) {
    if (bytes < 1024 * 1024) {
        return `${(bytes / 1024).toFixed(1)} KB`;
    }
    return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function formatFileSize(bytes) {
    const val = Number(bytes || 0);
    if (val <= 0) {
        return "";
    }
    if (val < 1024) {
        return `${val} B`;
    }
    if (val < 1024 * 1024) {
        return `${(val / 1024).toFixed(val < 10 * 1024 ? 1 : 0)} KB`;
    }
    return `${(val / (1024 * 1024)).toFixed(2)} MB`;
}

export function addTransferredByteCount(byteCount) {
    const count = Number(byteCount || 0);
    if (count <= 0) {
        return;
    }
    state.totalBytes += count;
    if (els.netBadge) {
        els.netBadge.textContent = formatTransferredBytes(state.totalBytes);
    }
}

export function addTransferredBytes(rawText) {
    if (!rawText) {
        return;
    }
    addTransferredByteCount(encoder.encode(rawText).length);
}

export function showError(msg) {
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

export function isAuthRedirectResponse(resp, rawText = "", rejectHtml = true) {
    if (!resp) {
        return false;
    }
    if (resp.status === 401) {
        return true;
    }
    if (resp.redirected && /\/account\/login/i.test(resp.url || "")) {
        return true;
    }
    if (rejectHtml) {
        const contentType = (resp.headers?.get("content-type") || "").toLowerCase();
        if (contentType.includes("text/html") && (!rawText || /^\s*</.test(rawText))) {
            return true;
        }
    }
    return false;
}

export async function apiFetch(path, options = {}) {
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

    if (isAuthRedirectResponse(resp, raw, true)) {
        const err = new Error(L.sessionExpired);
        err.status = 401;
        err.code = "session_expired";
        throw err;
    }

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
        const err = new Error(errMsg);
        err.status = resp.status;
        err.code = data?.code || "";
        throw err;
    }

    return data;
}

export function escapeHtml(str) {
    return String(str ?? "")
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

export async function copyTextToClipboard(text) {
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

export function flashCopyFeedback(btnEl) {
    if (!btnEl) {
        return;
    }
    const labelEl = btnEl.querySelector(".lh-copy-label") || btnEl;
    if (btnEl.__copyResetTimer) {
        clearTimeout(btnEl.__copyResetTimer);
    }
    labelEl.textContent = L.copied;
    btnEl.classList.add("is-copied");
    btnEl.__copyResetTimer = setTimeout(() => {
        labelEl.textContent = L.copy;
        btnEl.classList.remove("is-copied");
        btnEl.__copyResetTimer = null;
    }, 1400);
}

export function formatRelativeTime(epochMs) {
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

export function formatClockTime(epochMs) {
    if (!epochMs) {
        return "";
    }
    try {
        return new Date(epochMs).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
    } catch {
        return "";
    }
}

export function compactPath(rawPath) {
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

export function makeLocalId() {
    if (window.crypto && typeof window.crypto.randomUUID === "function") {
        return window.crypto.randomUUID();
    }
    return `lh-${Date.now()}-${Math.random().toString(16).slice(2, 10)}`;
}

export function readHashSessionId() {
    const hash = window.location.hash || "";
    const m = hash.match(/session=([^&]+)/);
    return m ? decodeURIComponent(m[1]) : null;
}

export function updateUrlHash(sessionId, push = true) {
    const target = sessionId ? `#session=${encodeURIComponent(sessionId)}` : window.location.pathname;
    if (push) {
        window.history.pushState({ sessionId }, "", target);
    } else {
        window.history.replaceState({ sessionId }, "", target);
    }
}

export function isBrowserOffline() {
    return navigator.onLine === false;
}

export function updateOfflineUi(offline) {
    if (offlineBannerEl) {
        offlineBannerEl.hidden = !offline;
    }
    if (els.netBadge) {
        els.netBadge.classList.toggle("is-offline", offline);
        els.netBadge.title = offline ? L.offline : L.netTooltip;
    }
}
