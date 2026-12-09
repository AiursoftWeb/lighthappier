import { els, hooks, L, state } from "./context.mjs";
import { apiFetch, showError } from "./api.mjs";
import { setSessionReadState, updateActiveSessionHeader } from "./session-list.mjs";

function buildQuestionDraftKey(requestId, questionKey) {
    return `${requestId}::${questionKey}`;
}

function getOrCreateQuestionDraft(requestId, questionKey) {
    const draftKey = buildQuestionDraftKey(requestId, questionKey);
    let draft = state.questionDrafts.get(draftKey);
    if (!draft) {
        draft = {
            selected: new Set(),
            freeform: ""
        };
        state.questionDrafts.set(draftKey, draft);
    }
    return draft;
}

function deleteDraftsForRequest(requestId) {
    const prefix = `${requestId}::`;
    for (const key of Array.from(state.questionDrafts.keys())) {
        if (key.startsWith(prefix)) {
            state.questionDrafts.delete(key);
        }
    }
}

function pruneStaleQuestionDrafts(requests) {
    const activeIds = new Set(requests.map(r => r.id));
    for (const key of Array.from(state.questionDrafts.keys())) {
        const sepIdx = key.indexOf("::");
        const reqId = sepIdx >= 0 ? key.slice(0, sepIdx) : key;
        if (!activeIds.has(reqId)) {
            state.questionDrafts.delete(key);
        }
    }
}

function computePendingRequestsFingerprint(requests) {
    if (!Array.isArray(requests) || requests.length === 0) {
        return "";
    }
    return JSON.stringify(
        requests.map(r => ({
            id: r.id,
            occ: r.occurrenceId || "",
            kind: r.kind || "permission",
            type: r.cardType || "permission",
            tool: r.tool || "",
            sum: r.summary || "",
            det: r.detail || "",
            sess: Boolean(r.allowSessionApproval),
            busy: state.respondingRequestIds.has(r.id),
            qs: Array.isArray(r.questions)
                ? r.questions.map(q => ({
                    k: q.key,
                    h: q.header || "",
                    q: q.question || "",
                    m: Boolean(q.multiSelect),
                    f: Boolean(q.allowsFreeform),
                    fp: q.freeformPlaceholder || "",
                    o: Array.isArray(q.options)
                        ? q.options.map(o => [o.label, o.value, o.description || ""])
                        : []
                }))
                : null
        }))
    );
}

export function clearPendingRequestsDock() {
    state.pendingRequests = [];
    state.pendingFingerprint = "";
    state.respondingRequestIds.clear();
    state.questionDrafts.clear();
    if (els.pendingRequestsDock) {
        els.pendingRequestsDock.hidden = true;
        els.pendingRequestsDock.replaceChildren();
    }
}

export function syncPendingRequests(rawRequests, forceRender = false) {
    const normalized = Array.isArray(rawRequests)
        ? rawRequests.filter(r => r && typeof r.id === "string" && r.id.length > 0)
        : [];

    pruneStaleQuestionDrafts(normalized);
    const nextFp = computePendingRequestsFingerprint(normalized);
    state.pendingRequests = normalized;

    if (!forceRender && nextFp === state.pendingFingerprint) {
        if (els.pendingRequestsDock) {
            els.pendingRequestsDock.hidden = normalized.length === 0;
        }
        return;
    }

    state.pendingFingerprint = nextFp;
    renderPendingRequestsDock();
}

function syncSingleQuestionOptionDom(blockEl, question, draft) {
    const optionButtons = blockEl.querySelectorAll(".lh-q-option");
    for (const btn of optionButtons) {
        const optVal = btn.dataset.optionValue || "";
        const selected = draft.selected.has(optVal);
        btn.classList.toggle("is-selected", selected);
        btn.setAttribute("aria-pressed", selected ? "true" : "false");
    }

    const freeformInput = blockEl.querySelector(".lh-q-freeform-input");
    if (freeformInput && freeformInput.value !== draft.freeform) {
        freeformInput.value = draft.freeform;
    }
    if (freeformInput && !question.multiSelect) {
        freeformInput.classList.toggle("is-active", draft.freeform.trim().length > 0);
    }
}

function collectStructuredQuestionAnswers(req, cardEl) {
    const questions = Array.isArray(req.questions) ? req.questions : [];
    const answers = {};

    for (const q of questions) {
        const draft = getOrCreateQuestionDraft(req.id, q.key);
        const values = [];

        if (q.multiSelect) {
            for (const val of draft.selected) {
                if (val && !values.includes(val)) {
                    values.push(val);
                }
            }
            const custom = draft.freeform.trim();
            if (custom && !values.includes(custom)) {
                values.push(custom);
            }
        } else {
            const custom = draft.freeform.trim();
            if (custom) {
                values.push(custom);
            } else {
                for (const val of draft.selected) {
                    if (val) {
                        values.push(val);
                        break;
                    }
                }
            }
        }

        if (values.length === 0) {
            showError(L.selectAnswerHint);
            const targetBlock = Array.from(cardEl.querySelectorAll(".lh-q-block"))
                .find(el => el.dataset.questionKey === q.key);
            const focusTarget = targetBlock?.querySelector(".lh-q-option, .lh-q-freeform-input");
            focusTarget?.focus();
            return null;
        }

        answers[q.key] = values;
    }

    return answers;
}

async function submitPendingRequestDecision(req, decision, extraPayload = {}) {
    const sid = state.activeSessionId;
    if (!sid || !req?.id || state.respondingRequestIds.has(req.id)) {
        return;
    }

    state.engagedSessionId = sid;
    const activeRow = state.sessions.find(s => s.id === sid);
    if (activeRow?.hasUnread) {
        setSessionReadState(sid, "read", true);
    }

    state.respondingRequestIds.add(req.id);
    state.pendingFingerprint = computePendingRequestsFingerprint(state.pendingRequests);
    showError("");
    renderPendingRequestsDock();

    try {
        const res = await apiFetch(
            `/api/happier/sessions/${encodeURIComponent(sid)}/requests/${encodeURIComponent(req.id)}/respond`,
            {
                method: "POST",
                body: JSON.stringify({
                    decision,
                    occurrenceId: req.occurrenceId || null,
                    ...extraPayload
                })
            }
        );

        deleteDraftsForRequest(req.id);
        state.respondingRequestIds.delete(req.id);

        if (state.activeSessionId !== sid) {
            return;
        }

        if (res?.session) {
            updateActiveSessionHeader(res.session);
        }
        syncPendingRequests(res?.pendingRequests || [], true);
        hooks.pollDeltaSoon?.(350);
        hooks.refreshSessionsSoon?.(600);
    } catch (err) {
        state.respondingRequestIds.delete(req.id);
        showError(err.message);

        if (state.activeSessionId !== sid) {
            return;
        }

        if (err.status === 409) {
            deleteDraftsForRequest(req.id);
            hooks.refreshActiveSessionWindow?.();
            return;
        }

        state.pendingFingerprint = computePendingRequestsFingerprint(state.pendingRequests);
        renderPendingRequestsDock();
    }
}

function buildQuestionCardBody(req, cardEl, isBusy) {
    const questions = Array.isArray(req.questions) ? req.questions : [];
    const questionsWrap = document.createElement("div");
    questionsWrap.className = "lh-q-list";

    const trySubmitAnswers = () => {
        const answers = collectStructuredQuestionAnswers(req, cardEl);
        if (answers) {
            submitPendingRequestDecision(req, "answer", { answers });
        }
    };

    for (const q of questions) {
        const draft = getOrCreateQuestionDraft(req.id, q.key);
        const block = document.createElement("div");
        block.className = "lh-q-block";
        block.dataset.questionKey = q.key;

        if (q.header) {
            const headerEl = document.createElement("div");
            headerEl.className = "lh-q-header";
            headerEl.textContent = q.header;
            block.appendChild(headerEl);
        }

        const promptEl = document.createElement("div");
        promptEl.className = "lh-q-prompt";
        promptEl.textContent = q.question || "";
        block.appendChild(promptEl);

        if (Array.isArray(q.options) && q.options.length > 0) {
            const optsEl = document.createElement("div");
            optsEl.className = "lh-q-options";
            optsEl.setAttribute("role", q.multiSelect ? "group" : "radiogroup");

            for (const opt of q.options) {
                const optBtn = document.createElement("button");
                optBtn.type = "button";
                const isSelected = draft.selected.has(opt.value);
                optBtn.className = `lh-q-option${isSelected ? " is-selected" : ""}`;
                optBtn.dataset.optionValue = opt.value;
                optBtn.disabled = isBusy;
                optBtn.setAttribute("aria-pressed", isSelected ? "true" : "false");

                const indicator = document.createElement("span");
                indicator.className = `lh-q-indicator ${q.multiSelect ? "is-check" : "is-radio"}`;
                indicator.setAttribute("aria-hidden", "true");
                optBtn.appendChild(indicator);

                const bodyWrap = document.createElement("span");
                bodyWrap.className = "lh-q-opt-body";

                const labelEl = document.createElement("span");
                labelEl.className = "lh-q-opt-label";
                labelEl.textContent = opt.label || opt.value;
                bodyWrap.appendChild(labelEl);

                if (opt.description) {
                    const descEl = document.createElement("span");
                    descEl.className = "lh-q-opt-desc";
                    descEl.textContent = opt.description;
                    bodyWrap.appendChild(descEl);
                }

                optBtn.appendChild(bodyWrap);

                optBtn.addEventListener("click", () => {
                    if (state.respondingRequestIds.has(req.id)) {
                        return;
                    }
                    showError("");
                    if (q.multiSelect) {
                        if (draft.selected.has(opt.value)) {
                            draft.selected.delete(opt.value);
                        } else {
                            draft.selected.add(opt.value);
                        }
                    } else {
                        draft.selected.clear();
                        draft.selected.add(opt.value);
                        draft.freeform = "";
                    }
                    syncSingleQuestionOptionDom(block, q, draft);
                });

                optsEl.appendChild(optBtn);
            }

            block.appendChild(optsEl);
        }

        if (q.allowsFreeform) {
            const freeformWrap = document.createElement("div");
            freeformWrap.className = "lh-q-freeform";

            const input = document.createElement("input");
            input.type = "text";
            input.className = `lh-input lh-q-freeform-input${!q.multiSelect && draft.freeform.trim() ? " is-active" : ""}`;
            input.placeholder = q.freeformPlaceholder || L.otherPlaceholder;
            input.maxLength = 8192;
            input.value = draft.freeform;
            input.disabled = isBusy;

            input.addEventListener("input", () => {
                showError("");
                draft.freeform = input.value;
                if (!q.multiSelect && input.value.trim().length > 0) {
                    draft.selected.clear();
                }
                syncSingleQuestionOptionDom(block, q, draft);
            });

            input.addEventListener("keydown", e => {
                if (e.key === "Enter" && !e.isComposing) {
                    e.preventDefault();
                    trySubmitAnswers();
                }
            });

            freeformWrap.appendChild(input);
            block.appendChild(freeformWrap);
        }

        questionsWrap.appendChild(block);
    }

    cardEl.appendChild(questionsWrap);

    const actions = document.createElement("div");
    actions.className = "lh-req-actions";

    const submitBtn = document.createElement("button");
    submitBtn.type = "button";
    submitBtn.className = "btn btn-sm btn-primary lh-req-btn-submit";
    submitBtn.dataset.reqAction = "answer";
    submitBtn.disabled = isBusy;
    submitBtn.textContent = isBusy ? L.submitting : L.submitAnswer;
    submitBtn.addEventListener("click", trySubmitAnswers);
    actions.appendChild(submitBtn);

    const dismissBtn = document.createElement("button");
    dismissBtn.type = "button";
    dismissBtn.className = "btn btn-sm btn-ghost lh-req-btn-dismiss";
    dismissBtn.dataset.reqAction = "deny";
    dismissBtn.disabled = isBusy;
    dismissBtn.textContent = L.dismiss;
    dismissBtn.addEventListener("click", () => submitPendingRequestDecision(req, "deny"));
    actions.appendChild(dismissBtn);

    cardEl.appendChild(actions);
}

function buildPermissionCardBody(req, cardEl, isBusy) {
    if (req.summary) {
        const summaryEl = document.createElement("div");
        summaryEl.className = "lh-req-summary";
        summaryEl.textContent = req.summary;
        cardEl.appendChild(summaryEl);
    }

    if (req.detail && req.detail !== req.summary) {
        const detailEl = document.createElement("pre");
        detailEl.className = "lh-req-detail";
        detailEl.textContent = req.detail;
        cardEl.appendChild(detailEl);
    }

    const actions = document.createElement("div");
    actions.className = "lh-req-actions";

    const approveBtn = document.createElement("button");
    approveBtn.type = "button";
    approveBtn.className = "btn btn-sm btn-primary lh-req-btn-approve";
    approveBtn.dataset.reqAction = "allow";
    approveBtn.disabled = isBusy;
    approveBtn.textContent = isBusy ? L.submitting : L.approve;
    approveBtn.addEventListener("click", () => submitPendingRequestDecision(req, "allow"));
    actions.appendChild(approveBtn);

    if (req.allowSessionApproval) {
        const allowSessionBtn = document.createElement("button");
        allowSessionBtn.type = "button";
        allowSessionBtn.className = "btn btn-sm btn-secondary lh-req-btn-allow-session";
        allowSessionBtn.dataset.reqAction = "allow_session";
        allowSessionBtn.disabled = isBusy;
        allowSessionBtn.textContent = L.allowSession;
        allowSessionBtn.addEventListener("click", () => submitPendingRequestDecision(req, "allow_session"));
        actions.appendChild(allowSessionBtn);
    }

    const denyBtn = document.createElement("button");
    denyBtn.type = "button";
    denyBtn.className = "btn btn-sm lh-req-btn-deny";
    denyBtn.dataset.reqAction = "deny";
    denyBtn.disabled = isBusy;
    denyBtn.textContent = L.deny;
    denyBtn.addEventListener("click", () => submitPendingRequestDecision(req, "deny"));
    actions.appendChild(denyBtn);

    cardEl.appendChild(actions);
}

export function renderPendingRequestsDock() {
    const dock = els.pendingRequestsDock;
    if (!dock) {
        return;
    }

    const requests = state.pendingRequests;
    if (!Array.isArray(requests) || requests.length === 0) {
        dock.hidden = true;
        dock.replaceChildren();
        return;
    }

    const inner = document.createElement("div");
    inner.className = "lh-pending-inner";

    for (const req of requests) {
        const isBusy = state.respondingRequestIds.has(req.id);
        const isQuestion = req.cardType === "question" && Array.isArray(req.questions) && req.questions.length > 0;
        const isUserAction = req.kind === "user_action";

        const card = document.createElement("article");
        card.className = `lh-req-card ${isQuestion ? "is-question" : isUserAction ? "is-action" : "is-perm"}${isBusy ? " is-busy" : ""}`;
        card.dataset.requestId = req.id;
        card.dataset.cardType = isQuestion ? "question" : "permission";
        card.dataset.requestKind = req.kind || "permission";

        const header = document.createElement("div");
        header.className = "lh-req-header";

        const badge = document.createElement("span");
        badge.className = `lh-req-badge ${isQuestion ? "is-question" : isUserAction ? "is-action" : "is-perm"}`;

        const dot = document.createElement("span");
        dot.className = "lh-req-badge-dot";
        dot.setAttribute("aria-hidden", "true");
        badge.appendChild(dot);

        const titleSpan = document.createElement("span");
        titleSpan.textContent = isQuestion
            ? L.questionTitle
            : isUserAction
                ? L.actionTitle
                : L.permTitle;
        badge.appendChild(titleSpan);
        header.appendChild(badge);

        if (!isQuestion && req.tool) {
            const toolCode = document.createElement("code");
            toolCode.className = "lh-req-tool";
            toolCode.textContent = req.tool;
            header.appendChild(toolCode);
        }

        card.appendChild(header);

        if (isQuestion) {
            buildQuestionCardBody(req, card, isBusy);
        } else {
            buildPermissionCardBody(req, card, isBusy);
        }

        inner.appendChild(card);
    }

    dock.replaceChildren(inner);
    dock.hidden = false;
}
