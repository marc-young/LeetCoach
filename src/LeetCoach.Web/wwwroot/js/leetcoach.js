// LeetCoach's small browser helpers, called from Blazor.
window.leetcoach = {
    // Per-browser preferences. Storage can be unavailable (private windows, blocked site data), so never throw.
    getPreference: function (key) {
        try { return window.localStorage.getItem("leetcoach." + key); } catch { return null; }
    },
    setPreference: function (key, value) {
        try { window.localStorage.setItem("leetcoach." + key, value); } catch { /* not persisted */ }
    },
    removePreference: function (key) {
        try { window.localStorage.removeItem("leetcoach." + key); } catch { /* nothing stored */ }
    },

    // Called by ProblemWorkspace each time it renders a new workspace (@key recreates it per Problem).
    updateDividers: function () {
        document.querySelectorAll(".pane-divider").forEach(updateDividerValues);
    },

    // Monaco's editor.main.js finishes loading asynchronously; BlazorMonaco fails if an editor is created first.
    waitForMonaco: function (timeoutMs) {
        return new Promise(function (resolve) {
            const started = Date.now();
            (function check() {
                if (window.monaco && window.monaco.editor && typeof window.monaco.editor.create === "function") {
                    resolve(true);
                } else if (Date.now() - started > timeoutMs) {
                    resolve(false);
                } else {
                    setTimeout(check, 50);
                }
            })();
        });
    }
};

// The Problem workspace's resizable panes (spec §6.2). Each size is a percentage of the space its two panes share, kept as
// a CSS custom property on <html>: Blazor never renders that element, so a re-render can't overwrite it, and the workspace
// for the next Problem picks it up without any call. app.css clamps it to the pane minimums, so a size saved on a wider
// window still fits a narrower one. The listeners are on the document because the workspace and its dividers are
// recreated for each Problem.
const paneDividers = {
    statement: { property: "--lc-statement-width", key: "workspace.statementWidth", vertical: true, minBefore: 320, minAfter: 420 },
    editor: { property: "--lc-editor-height", key: "workspace.editorHeight", vertical: false, minBefore: 240, minAfter: 180 }
};

// The divider sits between its two panes, so they're its siblings. Their rendered sizes include the CSS clamps.
function measureDivider(divider) {
    const config = paneDividers[divider.dataset.divider];
    const before = divider.previousElementSibling.getBoundingClientRect();
    const after = divider.nextElementSibling.getBoundingClientRect();
    const size = config.vertical ? before.width : before.height;
    const frameBefore = paneFrame(divider.previousElementSibling, config.vertical);
    return {
        config: config,
        start: config.vertical ? before.left : before.top,
        size: size,
        total: size + (config.vertical ? after.width : after.height),
        // Grid and flex share out only the space inside the panes' borders (the editor has some), so the saved
        // percentage is of that space.
        frameBefore: frameBefore,
        frame: frameBefore + paneFrame(divider.nextElementSibling, config.vertical),
        thickness: config.vertical ? divider.offsetWidth : divider.offsetHeight
    };
}

function paneFrame(pane, vertical) {
    return vertical ? pane.offsetWidth - pane.clientWidth : pane.offsetHeight - pane.clientHeight;
}

function updateDividerValues(divider) {
    if (divider.offsetWidth === 0) {
        return; // Hidden: narrow screens stack the panes.
    }
    const m = measureDivider(divider);
    divider.setAttribute("aria-valuenow", Math.round(m.size / m.total * 100));
    divider.setAttribute("aria-valuemin", Math.round(m.config.minBefore / m.total * 100));
    divider.setAttribute("aria-valuemax", Math.round(100 - m.config.minAfter / m.total * 100));
}

function applyDividerSize(config, percent) {
    if (percent === null) {
        document.documentElement.style.removeProperty(config.property);
    } else {
        document.documentElement.style.setProperty(config.property, String(percent));
    }
}

// Moves the divider so the first pane is `size` pixels, within the minimums, and returns the new percentage.
function resizeDivider(divider, m, size) {
    const clamped = Math.max(m.config.minBefore, Math.min(size, m.total - m.config.minAfter));
    const percent = Math.round((clamped - m.frameBefore) / (m.total - m.frame) * 10000) / 100;
    applyDividerSize(m.config, percent);
    updateDividerValues(divider);
    return percent;
}

// Apply the saved sizes as soon as the script runs, before Blazor starts, so the workspace doesn't jump from the default.
Object.keys(paneDividers).forEach(function (name) {
    const config = paneDividers[name];
    const stored = window.leetcoach.getPreference(config.key);
    const percent = stored === null ? NaN : Number(stored);
    if (stored !== null && stored.trim() !== "" && percent > 0 && percent < 100) {
        applyDividerSize(config, percent);
    }
});

let paneDrag = null;

document.addEventListener("pointerdown", function (e) {
    const divider = e.target instanceof Element ? e.target.closest(".pane-divider") : null;
    if (!divider || e.button !== 0) {
        return;
    }
    // Capture keeps the moves coming to the divider when the pointer crosses Monaco, which handles pointer events itself.
    // preventDefault stops the drag from selecting text.
    e.preventDefault();
    divider.setPointerCapture(e.pointerId);
    divider.classList.add("dragging");
    paneDrag = { divider: divider, percent: null };
});

document.addEventListener("pointermove", function (e) {
    if (!paneDrag) {
        return;
    }
    const m = measureDivider(paneDrag.divider);
    const pointer = m.config.vertical ? e.clientX : e.clientY;
    paneDrag.percent = resizeDivider(paneDrag.divider, m, pointer - m.start - m.thickness / 2);
});

function endPaneDrag() {
    if (!paneDrag) {
        return;
    }
    const config = paneDividers[paneDrag.divider.dataset.divider];
    if (paneDrag.percent !== null) {
        window.leetcoach.setPreference(config.key, String(paneDrag.percent));
    }
    paneDrag.divider.classList.remove("dragging");
    paneDrag = null;
}

document.addEventListener("pointerup", endPaneDrag);
document.addEventListener("pointercancel", endPaneDrag);

document.addEventListener("dblclick", function (e) {
    const divider = e.target instanceof Element ? e.target.closest(".pane-divider") : null;
    if (!divider) {
        return;
    }
    const config = paneDividers[divider.dataset.divider];
    applyDividerSize(config, null);
    window.leetcoach.removePreference(config.key);
    updateDividerValues(divider);
});

document.addEventListener("keydown", function (e) {
    const divider = e.target instanceof Element ? e.target.closest(".pane-divider") : null;
    if (!divider) {
        return;
    }
    const vertical = paneDividers[divider.dataset.divider].vertical;
    const step = { ArrowLeft: -16, ArrowRight: 16, ArrowUp: -16, ArrowDown: 16 }[e.key];
    if (step === undefined || vertical !== (e.key === "ArrowLeft" || e.key === "ArrowRight")) {
        return;
    }
    e.preventDefault(); // Don't scroll the page.
    const m = measureDivider(divider);
    window.leetcoach.setPreference(m.config.key, String(resizeDivider(divider, m, m.size + step)));
});

// The percentage stays the same, but the minimums are a different share of a resized window.
window.addEventListener("resize", window.leetcoach.updateDividers);
