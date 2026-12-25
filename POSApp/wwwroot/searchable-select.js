// Progressive-enhancement searchable combobox for Static SSR <select data-searchable-select>.
// Matches ReceivingEditor's supplier picker UI and keyboard navigation.

const CLOSE_ICON_SVG = `<svg xmlns="http://www.w3.org/2000/svg" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" class="shrink-0 size-3.5"><path d="M6 6l12 12 M6 18 18 6" /></svg>`;

let activeState = null;

function positionListbox(anchorEl, listboxEl) {
    if (!anchorEl || !listboxEl) return;
    const rect = anchorEl.getBoundingClientRect();
    const minWidth = Math.max(rect.width, 220);
    const maxWidth = Math.min(window.innerWidth - 16, Math.max(minWidth, 380));
    let left = rect.left;
    if (left + maxWidth > window.innerWidth - 8) {
        left = Math.max(8, window.innerWidth - maxWidth - 8);
    }

    const spaceBelow = window.innerHeight - rect.bottom - 8;
    const spaceAbove = rect.top - 8;
    const desiredHeight = 240;

    listboxEl.style.left = `${left}px`;
    listboxEl.style.width = `${Math.min(maxWidth, rect.width >= 220 ? rect.width : minWidth)}px`;
    listboxEl.style.minWidth = `${Math.min(minWidth, window.innerWidth - 16)}px`;

    if (spaceBelow < Math.min(desiredHeight, 160) && spaceAbove > spaceBelow) {
        listboxEl.style.top = "auto";
        listboxEl.style.bottom = `${window.innerHeight - rect.top + 4}px`;
        listboxEl.style.maxHeight = `${Math.min(desiredHeight, Math.max(120, spaceAbove - 8))}px`;
    } else {
        listboxEl.style.bottom = "auto";
        listboxEl.style.top = `${rect.bottom + 4}px`;
        listboxEl.style.maxHeight = `${Math.min(desiredHeight, Math.max(120, spaceBelow - 8))}px`;
    }
}

window.positionSearchableListbox = function (anchorId, listboxId) {
    const anchor = document.getElementById(anchorId);
    const listbox = document.getElementById(listboxId);
    positionListbox(anchor, listbox);
};

function isEmptyOption(opt) {
    return !opt || opt.value === "" || opt.value === "0";
}

function splitOptionLabel(text) {
    const clean = (text || "").trim();
    let depth = 0;
    for (let i = 0; i < clean.length - 2; i++) {
        const ch = clean[i];
        if (ch === "(") depth++;
        else if (ch === ")" && depth > 0) depth--;
        else if (depth === 0 && clean.startsWith(" · ", i)) {
            return {
                label: clean.slice(0, i).trim(),
                subtext: clean.slice(i + 3).trim()
            };
        }
    }
    return { label: clean, subtext: "" };
}

function getOptions(select) {
    const all = Array.from(select.options);
    const emptyOpt = all.find(isEmptyOption) || null;
    const items = all.filter(o => !isEmptyOption(o)).map(o => {
        const parsed = splitOptionLabel(o.textContent);
        return {
            value: o.value,
            rawText: (o.textContent || "").trim(),
            label: parsed.label,
            subtext: parsed.subtext,
            disabled: o.disabled
        };
    });
    return { emptyOpt, items };
}

function closeActive() {
    if (!activeState) return;
    const state = activeState;
    activeState = null;
    if (state.debounceTimer) {
        clearTimeout(state.debounceTimer);
        state.debounceTimer = null;
    }
    if (state.abortController) {
        try { state.abortController.abort(); } catch (_) {}
        state.abortController = null;
    }
    if (state.listbox && state.listbox.parentNode) {
        state.listbox.parentNode.removeChild(state.listbox);
    }
    state.listbox = null;
    state.highlightIndex = -1;
    state.searchTerm = "";
    renderControl(state.select, state.wrapper);
}

function selectValue(select, wrapper, value, row) {
    if (select.dataset.searchUrl && value && !Array.from(select.options).some(o => o.value === String(value))) {
        const displayLabel = row
            ? (row.subtext ? `${row.label} · ${row.subtext}` : (row.detail ? `${row.label} (${row.detail})` : row.label))
            : String(value);
        const opt = new Option(displayLabel, String(value), false, true);
        select.appendChild(opt);
    }
    const changed = select.value !== String(value);
    select.value = String(value);
    closeActive();
    renderControl(select, wrapper);
    if (changed) {
        select.dispatchEvent(new Event("change", { bubbles: true }));
    }
}

function fetchRemote(state, immediate) {
    const searchUrl = state.select.dataset.searchUrl;
    if (!searchUrl) return;
    if (state.debounceTimer) {
        clearTimeout(state.debounceTimer);
        state.debounceTimer = null;
    }
    if (state.abortController) {
        try { state.abortController.abort(); } catch (_) {}
        state.abortController = null;
    }
    const term = state.searchTerm.trim();
    state.loading = true;
    state.highlightIndex = -1;
    renderListbox(state);

    const run = async () => {
        if (activeState !== state) return;
        const controller = new AbortController();
        state.abortController = controller;
        try {
            const sep = searchUrl.includes("?") ? "&" : "?";
            const url = `${searchUrl}${sep}search=${encodeURIComponent(term)}&limit=25`;
            const response = await fetch(url, { credentials: "same-origin", signal: controller.signal });
            if (!response.ok || activeState !== state || controller.signal.aborted) {
                return;
            }
            const data = await response.json();
            if (activeState !== state || controller.signal.aborted) return;
            const showBalance = state.select.dataset.showBalance === "true";
            const currency = state.select.dataset.currency || "BDT";
            state.remoteItems = Array.isArray(data) ? data.map(c => {
                const balance = Number(c.balance ?? 0);
                return {
                    value: String(c.id),
                    rawText: `${c.name || ""} ${c.phone || ""}`.trim(),
                    label: c.name || `#${c.id}`,
                    detail: c.phone || "",
                    subtext: showBalance ? `${currency} ${balance.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}` : "",
                    disabled: false
                };
            }) : [];
            state.highlightIndex = state.remoteItems.length > 0 ? 0 : -1;
        } catch (err) {
            if (err && err.name === "AbortError") return;
            if (activeState === state) {
                state.remoteItems = [];
                state.highlightIndex = -1;
            }
        } finally {
            if (activeState === state && state.abortController === controller) {
                state.loading = false;
                state.abortController = null;
                renderListbox(state);
            }
        }
    };

    if (immediate) {
        run();
    } else {
        state.debounceTimer = setTimeout(run, 180);
    }
}

function renderListbox(state) {
    const { select, wrapper, listbox } = state;
    const isRemote = Boolean(select.dataset.searchUrl);
    const { emptyOpt, items } = getOptions(select);
    const term = state.searchTerm.trim().toLowerCase();
    const emptyLabel = select.dataset.searchEmpty || "No matching suppliers.";

    if (isRemote && state.loading) {
        state.rows = [];
        listbox.innerHTML = `<div class="p-3 text-xs text-slate-500">Searching…</div>`;
        positionListbox(wrapper, listbox);
        return;
    }

    let capped;
    if (isRemote) {
        capped = state.remoteItems || [];
    } else {
        let matches = items;
        if (term) {
            matches = items.filter(it =>
                it.rawText.toLowerCase().includes(term)
                || it.value.toLowerCase() === term
            );
        }
        capped = matches.slice(0, 60);
    }

    const rows = [];
    if (!term && emptyOpt) {
        rows.push({
            value: emptyOpt.value,
            label: (emptyOpt.textContent || "All").trim(),
            detail: "",
            subtext: "",
            isEmpty: true,
            disabled: emptyOpt.disabled
        });
    }
    for (const item of capped) {
        rows.push({ ...item, isEmpty: false });
    }

    state.rows = rows;
    if (rows.length === 0) {
        state.highlightIndex = -1;
        listbox.innerHTML = `<div class="p-3 text-xs text-slate-500"><p>${escapeHtml(emptyLabel)}</p></div>`;
        positionListbox(wrapper, listbox);
        return;
    }

    if (state.highlightIndex < 0 || state.highlightIndex >= rows.length) {
        state.highlightIndex = 0;
    }

    listbox.innerHTML = rows.map((row, i) => {
        const highlighted = i === state.highlightIndex;
        const selected = row.value === select.value;
        const bgClass = highlighted
            ? "bg-blue-50 text-blue-950"
            : selected
                ? "bg-slate-50 font-medium"
                : "hover:bg-slate-50";
        const labelClass = row.isEmpty ? "text-slate-600" : "font-medium text-slate-900";
        return `<button type="button"
                role="option"
                aria-selected="${selected ? "true" : "false"}"
                data-ss-index="${i}"
                data-search-selected="${highlighted ? "true" : "false"}"
                ${row.disabled ? "disabled" : ""}
                class="flex w-full items-center justify-between gap-2 border-b border-slate-100 px-3 py-2 text-left text-sm transition-colors last:border-b-0 ${bgClass}">
            <span class="min-w-0 flex-1">
                <span class="block truncate ${labelClass}">${escapeHtml(row.label)}</span>
                ${row.detail ? `<span class="block truncate font-mono text-[11px] text-slate-400">${escapeHtml(row.detail)}</span>` : ""}
            </span>
            ${row.subtext ? `<span class="shrink-0 text-[11px] text-slate-500 tabular-nums">${escapeHtml(row.subtext)}</span>` : ""}
        </button>`;
    }).join("");

    positionListbox(wrapper, listbox);
}

function escapeHtml(value) {
    return String(value)
        .replace(/&/g, "&amp;")
        .replace(/</g, "&lt;")
        .replace(/>/g, "&gt;")
        .replace(/"/g, "&quot;")
        .replace(/'/g, "&#39;");
}

function openDropdown(select, wrapper, focusInput) {
    if (select.disabled) return;
    if (activeState && activeState.select === select) {
        if (focusInput && activeState.input) activeState.input.focus();
        return;
    }
    closeActive();

    const host = select.closest("dialog") || document.body;
    const listbox = document.createElement("div");
    listbox.className = "fixed z-50 max-h-60 overflow-y-auto rounded-xl border border-slate-200 bg-white shadow-lg";
    listbox.setAttribute("role", "listbox");
    listbox.style.minWidth = "220px";

    const state = {
        select,
        wrapper,
        listbox,
        input: null,
        searchTerm: "",
        highlightIndex: 0,
        rows: [],
        remoteItems: [],
        loading: false,
        abortController: null,
        debounceTimer: null
    };
    activeState = state;

    renderControl(select, wrapper);
    host.appendChild(listbox);
    if (select.dataset.searchUrl) {
        fetchRemote(state, true);
    } else {
        renderListbox(state);
    }

    listbox.addEventListener("mousedown", (e) => {
        e.preventDefault();
    });
    listbox.addEventListener("click", (e) => {
        const btn = e.target.closest("[data-ss-index]");
        if (!btn || btn.disabled) return;
        const idx = Number(btn.dataset.ssIndex);
        const row = state.rows[idx];
        if (row) {
            selectValue(select, wrapper, row.value, row);
        }
    });

    if (focusInput && state.input) {
        state.input.focus();
    }
}

function renderControl(select, wrapper) {
    const isOpen = activeState && activeState.select === select;
    const { emptyOpt } = getOptions(select);
    const selectedOpt = select.options[select.selectedIndex] || null;
    const hasRealSelection = selectedOpt && !isEmptyOption(selectedOpt);
    const placeholder = select.dataset.searchPlaceholder || "Search supplier…";
    const clearLabel = select.dataset.clearLabel || "Clear selected supplier";

    if (hasRealSelection && !isOpen) {
        const parsed = splitOptionLabel(selectedOpt.textContent);
        const canClear = Boolean(emptyOpt) && !select.disabled;
        wrapper.innerHTML = `<div class="field flex min-w-0 w-full items-center justify-between gap-2 py-2! ${select.disabled ? "bg-slate-50 opacity-75" : ""}">
            <button type="button" data-ss-trigger
                    class="min-w-0 flex-1 truncate text-left font-medium text-slate-900 disabled:cursor-not-allowed"
                    ${select.disabled ? "disabled" : ""}>${escapeHtml(parsed.label)}</button>
            ${canClear ? `<button type="button" data-ss-clear class="shrink-0 rounded p-0.5 text-slate-400 hover:bg-slate-100 hover:text-slate-700" aria-label="${escapeHtml(clearLabel)}">${CLOSE_ICON_SVG}</button>` : ""}
        </div>`;

        const trigger = wrapper.querySelector("[data-ss-trigger]");
        trigger?.addEventListener("click", () => openDropdown(select, wrapper, true));
        const clearBtn = wrapper.querySelector("[data-ss-clear]");
        clearBtn?.addEventListener("click", () => {
            if (!emptyOpt) return;
            selectValue(select, wrapper, emptyOpt.value);
            openDropdown(select, wrapper, true);
        });
        return;
    }

    const inputPlaceholder = hasRealSelection
        ? splitOptionLabel(selectedOpt.textContent).label
        : (emptyOpt ? (emptyOpt.textContent || placeholder).trim() : placeholder);

    wrapper.innerHTML = `<input type="text"
        class="field"
        autocomplete="off"
        data-auto-search="false"
        role="combobox"
        aria-expanded="${isOpen ? "true" : "false"}"
        placeholder="${escapeHtml(isOpen ? placeholder : inputPlaceholder)}"
        ${select.disabled ? "disabled" : ""} />`;

    const input = wrapper.querySelector("input");
    if (!input) return;

    if (isOpen && activeState) {
        activeState.input = input;
        input.value = activeState.searchTerm;
    }

    input.addEventListener("focus", () => {
        if (!activeState || activeState.select !== select) {
            openDropdown(select, wrapper, false);
        }
    });

    input.addEventListener("input", () => {
        if (!activeState || activeState.select !== select) {
            openDropdown(select, wrapper, false);
        }
        if (activeState && activeState.select === select) {
            activeState.searchTerm = input.value;
            activeState.highlightIndex = 0;
            if (select.dataset.searchUrl) {
                fetchRemote(activeState, false);
            } else {
                renderListbox(activeState);
            }
        }
    });

    input.addEventListener("keydown", (e) => {
        if (!activeState || activeState.select !== select) {
            if (e.key === "ArrowDown") {
                e.preventDefault();
                openDropdown(select, wrapper, false);
            }
            return;
        }
        const rows = activeState.rows || [];
        if (e.key === "ArrowDown") {
            e.preventDefault();
            if (rows.length > 0) {
                activeState.highlightIndex = Math.min(activeState.highlightIndex + 1, rows.length - 1);
                renderListbox(activeState);
                activeState.listbox.querySelector(`[data-ss-index="${activeState.highlightIndex}"]`)?.scrollIntoView({ block: "nearest" });
            }
        } else if (e.key === "ArrowUp") {
            e.preventDefault();
            if (rows.length > 0) {
                activeState.highlightIndex = Math.max(activeState.highlightIndex - 1, 0);
                renderListbox(activeState);
                activeState.listbox.querySelector(`[data-ss-index="${activeState.highlightIndex}"]`)?.scrollIntoView({ block: "nearest" });
            }
        } else if (e.key === "Escape") {
            e.preventDefault();
            closeActive();
        } else if (e.key === "Enter") {
            if (rows.length > 0) {
                e.preventDefault();
                const idx = activeState.highlightIndex >= 0 && activeState.highlightIndex < rows.length
                    ? activeState.highlightIndex
                    : 0;
                const row = rows[idx];
                if (row && !row.disabled) {
                    selectValue(select, wrapper, row.value, row);
                }
            }
        }
    });
}

function enhanceSelect(select) {
    if (!(select instanceof HTMLSelectElement)) return;
    if (select.dataset.ssEnhanced === "true") {
        // Keep UI synced if Blazor updated selected value without replacing the element
        const wrapper = select.nextElementSibling;
        if (wrapper?.classList.contains("ss-wrapper") && (!activeState || activeState.select !== select)) {
            renderControl(select, wrapper);
        }
        return;
    }

    select.dataset.ssEnhanced = "true";
    select.classList.add("sr-only", "pointer-events-none");
    select.setAttribute("tabindex", "-1");
    select.setAttribute("aria-hidden", "true");

    const wrapper = document.createElement("div");
    wrapper.className = "ss-wrapper relative w-full min-w-0";
    select.insertAdjacentElement("afterend", wrapper);

    renderControl(select, wrapper);

    select.addEventListener("invalid", () => {
        openDropdown(select, wrapper, true);
    });

    select.addEventListener("change", () => {
        if (!activeState || activeState.select !== select) {
            renderControl(select, wrapper);
        }
    });
}

function cleanupOrphans() {
    if (activeState && !document.body.contains(activeState.select)) {
        closeActive();
    }
    document.querySelectorAll(".ss-wrapper").forEach(wrapper => {
        const prev = wrapper.previousElementSibling;
        if (!(prev instanceof HTMLSelectElement) || !prev.hasAttribute("data-searchable-select")) {
            wrapper.remove();
        }
    });
}

function enhanceAll() {
    cleanupOrphans();
    document.querySelectorAll("select[data-searchable-select]").forEach(enhanceSelect);
}

// Click outside closes active dropdown
document.addEventListener("mousedown", (e) => {
    if (!activeState) return;
    if (activeState.wrapper.contains(e.target) || activeState.listbox?.contains(e.target)) {
        return;
    }
    closeActive();
});

// Clicking <label for="..."> opens/focuses the combobox
document.addEventListener("click", (e) => {
    const label = e.target.closest?.("label[for]");
    if (!label) return;
    const target = document.getElementById(label.htmlFor);
    if (target instanceof HTMLSelectElement && target.hasAttribute("data-searchable-select")) {
        e.preventDefault();
        const wrapper = target.nextElementSibling;
        if (wrapper?.classList.contains("ss-wrapper")) {
            openDropdown(target, wrapper, true);
        }
    }
});

// Prevent Enter/Arrow navigation inside Blazor SearchableSelect comboboxes from submitting forms or moving cursor
document.addEventListener("keydown", (e) => {
    const target = e.target;
    if (target instanceof HTMLInputElement && target.dataset.searchableCombobox === "true") {
        if (e.key === "Enter" || e.key === "ArrowDown" || e.key === "ArrowUp") {
            e.preventDefault();
        }
    }
}, true);

// Reposition or close on scroll/resize
window.addEventListener("resize", () => {
    if (activeState) {
        positionListbox(activeState.wrapper, activeState.listbox);
    }
});

document.addEventListener("scroll", (e) => {
    if (!activeState) return;
    if (activeState.listbox && activeState.listbox.contains(e.target)) return;
    positionListbox(activeState.wrapper, activeState.listbox);
}, true);

let observerScheduled = false;
function scheduleEnhance() {
    if (observerScheduled) return;
    observerScheduled = true;
    requestAnimationFrame(() => {
        observerScheduled = false;
        enhanceAll();
    });
}

if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", enhanceAll);
} else {
    enhanceAll();
}

const observer = new MutationObserver(scheduleEnhance);
if (document.body) {
    observer.observe(document.body, { childList: true, subtree: true });
} else {
    document.addEventListener("DOMContentLoaded", () => {
        observer.observe(document.body, { childList: true, subtree: true });
    });
}

export function initialize(blazor) {
    enhanceAll();
    if (blazor && typeof blazor.addEventListener === "function") {
        blazor.addEventListener("enhancedload", () => {
            closeActive();
            enhanceAll();
        });
    }
}
