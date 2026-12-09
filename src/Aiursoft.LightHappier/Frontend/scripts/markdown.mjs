import { L } from "./context.mjs";
import { escapeHtml } from "./api.mjs";

let cachedMarkdownRenderer = null;

export function normalizeFileUrl(href) {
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

export function getAiursoftMarkdownRenderer() {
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

export function formatInlineMarkdown(escapedLine) {
    let out = escapedLine.replace(/`([^`\n]+)`/g, "<code>$1</code>");
    out = out.replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>");
    out = out.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>');
    return out;
}

export function renderLiteMarkdown(rawText) {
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

export function decorateCodeBlocks(container) {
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

export function renderAgentMarkdownInto(bodyDiv, rawText) {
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

export function mergeToolLists(existingTools, incomingTools) {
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
