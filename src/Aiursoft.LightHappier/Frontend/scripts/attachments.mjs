import {
    csrfToken,
    els,
    FILE_ICON_SVG,
    hooks,
    IMAGE_ICON_SVG,
    L,
    MAX_ATTACHMENT_BYTES,
    MAX_ATTACHMENTS_PER_MSG,
    state,
    SUPPORTED_IMAGE_MIMES,
    UNAVAILABLE_MEDIA_ICON_SVG
} from "./context.mjs";
import {
    addTransferredByteCount,
    addTransferredBytes,
    escapeHtml,
    formatFileSize,
    makeLocalId,
    showError
} from "./api.mjs";

export function resolveSupportedImageMime(file) {
    const rawType = String(file?.type || "").trim().toLowerCase();
    if (SUPPORTED_IMAGE_MIMES.has(rawType)) {
        return rawType;
    }
    const name = String(file?.name || "").trim().toLowerCase();
    if (name.endsWith(".png")) {
        return "image/png";
    }
    if (name.endsWith(".jpg") || name.endsWith(".jpeg")) {
        return "image/jpeg";
    }
    if (name.endsWith(".webp")) {
        return "image/webp";
    }
    if (name.endsWith(".gif")) {
        return "image/gif";
    }
    return "";
}

function extensionForMime(mimeType) {
    switch (mimeType) {
        case "image/jpeg":
            return ".jpg";
        case "image/webp":
            return ".webp";
        case "image/gif":
            return ".gif";
        default:
            return ".png";
    }
}

export function getStagedAttachments(sessionId) {
    if (!sessionId) {
        return [];
    }
    let list = state.stagedBySession.get(sessionId);
    if (!list) {
        list = [];
        state.stagedBySession.set(sessionId, list);
    }
    return list;
}

export function openImagePreviewDialog(blobUrl, att) {
    if (!els.imagePreviewDialog || !els.previewDialogImg || !blobUrl) {
        return;
    }
    const fileName = att?.name || "image.png";
    if (els.previewDialogTitle) {
        els.previewDialogTitle.textContent = fileName;
    }
    if (els.previewDialogSize) {
        const metaParts = [];
        if (att?.width > 0 && att?.height > 0) {
            metaParts.push(`${att.width}\u00d7${att.height}`);
        }
        if (att?.sizeBytes > 0) {
            metaParts.push(formatFileSize(att.sizeBytes));
        }
        els.previewDialogSize.textContent = metaParts.join(" \u00b7 ");
    }
    els.previewDialogImg.src = blobUrl;
    els.previewDialogImg.alt = att?.description || fileName;
    if (els.previewDownloadLink) {
        els.previewDownloadLink.href = blobUrl;
        els.previewDownloadLink.download = fileName;
    }
    if (!els.imagePreviewDialog.open) {
        els.imagePreviewDialog.showModal();
    }
}

export function removeStagedAttachment(sessionId, itemId) {
    const list = state.stagedBySession.get(sessionId);
    if (!list) {
        return;
    }
    const idx = list.findIndex(x => x.id === itemId);
    if (idx >= 0) {
        const [removed] = list.splice(idx, 1);
        if (removed?.previewUrl) {
            URL.revokeObjectURL(removed.previewUrl);
        }
    }
    if (sessionId === state.activeSessionId) {
        renderStagedAttachments();
    }
}

export function renderStagedAttachments() {
    if (!els.composerAttachments) {
        return;
    }
    const sid = state.activeSessionId;
    const list = sid ? (state.stagedBySession.get(sid) || []) : [];

    if (els.btnAttachImage) {
        els.btnAttachImage.classList.toggle("has-staged", list.length > 0);
    }
    if (els.attachCountBadge) {
        els.attachCountBadge.hidden = list.length === 0;
        els.attachCountBadge.textContent = String(list.length);
    }

    if (list.length === 0) {
        els.composerAttachments.hidden = true;
        els.composerAttachments.replaceChildren();
        return;
    }

    const frag = document.createDocumentFragment();
    for (const item of list) {
        const card = document.createElement("div");
        card.className = "lh-staged-item";
        card.dataset.stagedId = item.id;

        const img = document.createElement("img");
        img.className = "lh-staged-thumb";
        img.src = item.previewUrl;
        img.alt = item.name;
        img.addEventListener("click", () => {
            openImagePreviewDialog(item.previewUrl, {
                name: item.name,
                sizeBytes: item.sizeBytes,
                mimeType: item.mimeType
            });
        });

        const meta = document.createElement("div");
        meta.className = "lh-staged-meta";
        meta.innerHTML = `
            <span class="lh-staged-name" title="${escapeHtml(item.name)}">${escapeHtml(item.name)}</span>
            <span class="lh-staged-size">${escapeHtml(formatFileSize(item.sizeBytes))}</span>
        `;

        const removeBtn = document.createElement("button");
        removeBtn.type = "button";
        removeBtn.className = "lh-staged-remove";
        removeBtn.title = L.removeImage;
        removeBtn.setAttribute("aria-label", L.removeImage);
        removeBtn.textContent = "\u2715";
        removeBtn.addEventListener("click", () => {
            removeStagedAttachment(sid, item.id);
        });

        card.appendChild(img);
        card.appendChild(meta);
        card.appendChild(removeBtn);
        frag.appendChild(card);
    }

    els.composerAttachments.replaceChildren(frag);
    els.composerAttachments.hidden = false;
}

export function stageImageFiles(rawFiles, sourceKind = "picker") {
    const sid = state.activeSessionId;
    if (!sid || !rawFiles || rawFiles.length === 0) {
        return false;
    }

    const staged = getStagedAttachments(sid);
    let addedAny = false;
    showError("");

    const effectiveMaxBytes = state.maxAttachmentBytes || MAX_ATTACHMENT_BYTES;
    for (const file of Array.from(rawFiles)) {
        if (!file) {
            continue;
        }
        const mimeType = resolveSupportedImageMime(file);
        if (!mimeType) {
            showError(L.unsupportedImage);
            continue;
        }
        if (file.size <= 0 || file.size > effectiveMaxBytes) {
            const limitLabel = formatFileSize(effectiveMaxBytes);
            showError(`${L.imageTooLarge} (${limitLabel}).`);
            continue;
        }
        if (staged.length >= MAX_ATTACHMENTS_PER_MSG) {
            showError(L.tooManyImages);
            break;
        }

        let displayName = String(file.name || "").trim();
        if (!displayName || (sourceKind === "paste" && /^image\.[a-z0-9]+$/i.test(displayName))) {
            state.pasteSeq += 1;
            displayName = `screenshot-${state.pasteSeq}${extensionForMime(mimeType)}`;
        }

        staged.push({
            id: makeLocalId(),
            file,
            name: displayName,
            sizeBytes: file.size,
            mimeType,
            previewUrl: URL.createObjectURL(file)
        });
        addedAny = true;
    }

    if (addedAny) {
        renderStagedAttachments();
        els.composerInput?.focus();
    }
    return addedAny;
}

export function handleClipboardPaste(e) {
    if (!state.activeSessionId || els.chatActiveView?.hidden) {
        return;
    }
    const items = Array.from(e.clipboardData?.items || []);
    const imageFiles = [];
    for (const item of items) {
        if (item.kind === "file") {
            const f = item.getAsFile();
            if (f && resolveSupportedImageMime(f)) {
                imageFiles.push(f);
            }
        }
    }
    if (imageFiles.length > 0) {
        e.preventDefault();
        stageImageFiles(imageFiles, "paste");
    }
}

export async function fetchAttachmentBlobUrl(sessionId, att) {
    const path = String(att?.path || "").trim();
    if (!sessionId || !path) {
        throw new Error("Missing attachment path.");
    }
    const cacheKey = `${sessionId}:${path}`;
    const existing = state.localAttachmentBlobUrls.get(cacheKey);
    if (existing) {
        return existing;
    }
    if (state.inFlightAttachmentLoads.has(cacheKey)) {
        return state.inFlightAttachmentLoads.get(cacheKey);
    }

    const loadPromise = (async () => {
        const url = `/api/happier/sessions/${encodeURIComponent(sessionId)}/attachments?path=${encodeURIComponent(path)}`;
        const resp = await fetch(url, { credentials: "same-origin" });
        if (!resp.ok) {
            const rawErr = await resp.text();
            addTransferredBytes(rawErr);
            let parsedErr = null;
            try {
                parsedErr = JSON.parse(rawErr);
            } catch {
                parsedErr = null;
            }
            throw new Error(parsedErr?.error || `HTTP ${resp.status}`);
        }

        const blob = await resp.blob();
        addTransferredByteCount(blob.size);
        const blobUrl = URL.createObjectURL(blob);
        state.localAttachmentBlobUrls.set(cacheKey, blobUrl);
        return blobUrl;
    })();

    state.inFlightAttachmentLoads.set(cacheKey, loadPromise);
    try {
        return await loadPromise;
    } finally {
        state.inFlightAttachmentLoads.delete(cacheKey);
    }
}

export async function triggerAttachmentDownload(sessionId, att) {
    const path = String(att?.path || "").trim();
    if (!sessionId || !path) {
        throw new Error("Missing attachment path.");
    }
    const url = `/api/happier/sessions/${encodeURIComponent(sessionId)}/attachments?path=${encodeURIComponent(path)}`;
    const resp = await fetch(url, { credentials: "same-origin" });
    if (!resp.ok) {
        const rawErr = await resp.text();
        addTransferredBytes(rawErr);
        let parsedErr = null;
        try {
            parsedErr = JSON.parse(rawErr);
        } catch {
            parsedErr = null;
        }
        throw new Error(parsedErr?.error || `HTTP ${resp.status}`);
    }

    const blob = await resp.blob();
    addTransferredByteCount(blob.size);
    const objectUrl = URL.createObjectURL(blob);
    try {
        const link = document.createElement("a");
        link.href = objectUrl;
        link.download = att?.name || "attachment";
        link.style.display = "none";
        document.body.appendChild(link);
        link.click();
        link.remove();
    } finally {
        setTimeout(() => URL.revokeObjectURL(objectUrl), 1500);
    }
}

function formatCategoryBadge(category) {
    if (category === "generated") {
        return L.mediaGeneratedBadge;
    }
    if (category === "tool-artifact") {
        return L.mediaArtifactBadge;
    }
    return "";
}

export function buildMessageAttachmentsNode(attachments, unavailableMedia = []) {
    const wrap = document.createElement("div");
    wrap.className = "msg-attachments";
    const sid = state.activeSessionId;

    for (const att of attachments || []) {
        const isImage = att.isImage !== false;
        const btn = document.createElement("button");
        btn.type = "button";
        btn.className = isImage ? "msg-attachment-pill" : "msg-attachment-pill is-file";
        btn.dataset.attachmentKind = isImage ? "image" : "file";
        if (att.path) {
            btn.dataset.attachmentPath = att.path;
        }
        if (att.category) {
            btn.dataset.mediaCategory = att.category;
        }
        if (att.description) {
            btn.title = att.description;
        }

        const cacheKey = isImage && sid && att.path ? `${sid}:${att.path}` : "";
        const cachedUrl = isImage
            ? (att.localBlobUrl || (cacheKey ? state.localAttachmentBlobUrls.get(cacheKey) : null))
            : null;
        const sizeLabel = formatFileSize(att.sizeBytes);
        const categoryBadge = formatCategoryBadge(att.category);

        if (isImage && cachedUrl) {
            const thumb = document.createElement("img");
            thumb.className = "msg-attachment-thumb";
            thumb.src = cachedUrl;
            thumb.alt = att.description || att.name || "image";
            btn.appendChild(thumb);
        } else {
            const iconSpan = document.createElement("span");
            iconSpan.className = isImage ? "msg-attachment-icon" : "msg-attachment-icon is-file";
            iconSpan.innerHTML = isImage ? IMAGE_ICON_SVG : FILE_ICON_SVG;
            btn.appendChild(iconSpan);
        }

        const info = document.createElement("span");
        info.className = "msg-attachment-info";
        const subParts = [];
        if (categoryBadge) {
            subParts.push(categoryBadge);
        }
        if (isImage && att.width > 0 && att.height > 0) {
            subParts.push(`${att.width}\u00d7${att.height}`);
        }
        if (sizeLabel) {
            subParts.push(sizeLabel);
        }
        if (isImage && !cachedUrl && att.path) {
            subParts.push(L.tapToPreview);
        } else if (!isImage && att.path) {
            subParts.push(L.tapToDownload);
        }

        info.innerHTML = `
            <span class="msg-attachment-name">${escapeHtml(att.name || (isImage ? "image" : "file"))}</span>
            ${subParts.length > 0 ? `<span class="msg-attachment-sub">${escapeHtml(subParts.join(" \u00b7 "))}</span>` : ""}
        `;
        btn.appendChild(info);

        btn.addEventListener("click", async () => {
            const currentSid = state.activeSessionId;
            if (!isImage) {
                if (!currentSid || !att.path) {
                    return;
                }
                btn.disabled = true;
                const subEl = info.querySelector(".msg-attachment-sub");
                const prevSub = subEl?.textContent || "";
                if (subEl) {
                    subEl.textContent = L.downloadingFile;
                }
                try {
                    showError("");
                    await triggerAttachmentDownload(currentSid, att);
                } catch (err) {
                    showError(err.message);
                } finally {
                    btn.disabled = false;
                    if (subEl) {
                        subEl.textContent = prevSub;
                    }
                }
                return;
            }

            const liveUrl = att.localBlobUrl ||
                (currentSid && att.path ? state.localAttachmentBlobUrls.get(`${currentSid}:${att.path}`) : null);
            if (liveUrl) {
                openImagePreviewDialog(liveUrl, att);
                return;
            }
            if (!currentSid || !att.path) {
                return;
            }

            btn.disabled = true;
            const subEl = info.querySelector(".msg-attachment-sub");
            const prevSub = subEl?.textContent || "";
            if (subEl) {
                subEl.textContent = L.loadingPreview;
            }

            try {
                showError("");
                const blobUrl = await fetchAttachmentBlobUrl(currentSid, att);
                if (hooks.renderMessages) {
                    hooks.renderMessages(false);
                }
                openImagePreviewDialog(blobUrl, att);
            } catch (err) {
                btn.disabled = false;
                if (subEl) {
                    subEl.textContent = prevSub;
                }
                showError(err.message);
            }
        });

        wrap.appendChild(btn);
    }

    for (const item of unavailableMedia || []) {
        const badge = document.createElement("div");
        badge.className = "msg-attachment-pill is-unavailable";
        badge.dataset.unavailableMediaId = item.id || "";
        badge.dataset.unavailableCode = item.code || "";

        const iconSpan = document.createElement("span");
        iconSpan.className = "msg-attachment-icon is-unavailable";
        iconSpan.innerHTML = UNAVAILABLE_MEDIA_ICON_SVG;
        badge.appendChild(iconSpan);

        const info = document.createElement("span");
        info.className = "msg-attachment-info";
        const subParts = [];
        const categoryBadge = formatCategoryBadge(item.category);
        if (categoryBadge) {
            subParts.push(categoryBadge);
        }
        if (item.code) {
            subParts.push(item.code);
        }
        info.innerHTML = `
            <span class="msg-attachment-name">${escapeHtml(L.mediaUnavailable)}</span>
            ${subParts.length > 0 ? `<span class="msg-attachment-sub">${escapeHtml(subParts.join(" \u00b7 "))}</span>` : ""}
        `;
        badge.appendChild(info);
        wrap.appendChild(badge);
    }

    return wrap;
}

export async function uploadSingleAttachment(sessionId, stagedItem, messageLocalId) {
    const form = new FormData();
    form.append("file", stagedItem.file, stagedItem.name);
    form.append("messageLocalId", messageLocalId);

    const headers = {};
    if (csrfToken) {
        headers.RequestVerificationToken = csrfToken;
    }

    addTransferredByteCount(stagedItem.sizeBytes);
    const resp = await fetch(`/api/happier/sessions/${encodeURIComponent(sessionId)}/attachments`, {
        method: "POST",
        credentials: "same-origin",
        headers,
        body: form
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

    if (!resp.ok || !data?.attachment) {
        throw new Error(data?.error || `HTTP ${resp.status}`);
    }

    if (data.attachment.path && stagedItem.previewUrl) {
        state.localAttachmentBlobUrls.set(`${sessionId}:${data.attachment.path}`, stagedItem.previewUrl);
    }

    return data.attachment;
}

function hasDraggedFiles(e) {
    const types = Array.from(e.dataTransfer?.types || []);
    return types.includes("Files");
}

export function bindAttachmentEvents() {
    els.btnAttachImage?.addEventListener("click", () => {
        if (!state.sending) {
            els.composerFileInput?.click();
        }
    });

    els.composerFileInput?.addEventListener("change", () => {
        if (els.composerFileInput.files?.length) {
            stageImageFiles(els.composerFileInput.files, "picker");
            els.composerFileInput.value = "";
        }
    });

    els.composerInput?.addEventListener("paste", handleClipboardPaste);
    document.addEventListener("paste", e => {
        if (e.defaultPrevented) {
            return;
        }
        const activeTag = document.activeElement?.tagName;
        if (activeTag === "INPUT" || (activeTag === "TEXTAREA" && document.activeElement !== els.composerInput)) {
            return;
        }
        handleClipboardPaste(e);
    });

    els.chatActiveView?.addEventListener("dragenter", e => {
        if (!hasDraggedFiles(e)) {
            return;
        }
        e.preventDefault();
        state.dragDepth += 1;
        els.composerForm?.classList.add("is-drag-over");
    });

    els.chatActiveView?.addEventListener("dragover", e => {
        if (!hasDraggedFiles(e)) {
            return;
        }
        e.preventDefault();
        if (e.dataTransfer) {
            e.dataTransfer.dropEffect = "copy";
        }
        els.composerForm?.classList.add("is-drag-over");
    });

    els.chatActiveView?.addEventListener("dragleave", e => {
        if (!hasDraggedFiles(e)) {
            return;
        }
        state.dragDepth = Math.max(0, state.dragDepth - 1);
        if (state.dragDepth === 0) {
            els.composerForm?.classList.remove("is-drag-over");
        }
    });

    els.chatActiveView?.addEventListener("drop", e => {
        if (!hasDraggedFiles(e)) {
            return;
        }
        e.preventDefault();
        state.dragDepth = 0;
        els.composerForm?.classList.remove("is-drag-over");
        if (e.dataTransfer?.files?.length) {
            stageImageFiles(e.dataTransfer.files, "drop");
        }
    });

    els.btnClosePreview?.addEventListener("click", () => els.imagePreviewDialog?.close());
    els.imagePreviewDialog?.addEventListener("click", e => {
        if (e.target === els.imagePreviewDialog) {
            els.imagePreviewDialog.close();
        }
    });
}
