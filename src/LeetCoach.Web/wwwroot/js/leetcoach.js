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
(function () {
    // The minimums repeat app.css's: the CSS enforces them, these clamp drags and keys and give the aria range.
    const paneDividers = {
        statement: {
            property: "--lc-statement-width", key: "workspace.statementWidth", vertical: true,
            before: ".statement-pane", after: ".code-pane", minBefore: 320, minAfter: 420
        },
        editor: {
            property: "--lc-editor-height", key: "workspace.editorHeight", vertical: false,
            before: ".editor-host", after: ".bottom-panel", minBefore: 240, minAfter: 180
        }
    };

    function dividerAt(target) {
        return target instanceof Element ? target.closest(".pane-divider") : null;
    }

    // The panes are found by class among the divider's siblings, not by position: the editor's divider comes before
    // the editor in the markup (for the Tab order) but is drawn after it. Their rendered sizes include the CSS clamps.
    function measureDivider(divider) {
        const config = paneDividers[divider.dataset.divider];
        const beforePane = divider.parentElement.querySelector(":scope > " + config.before);
        const afterPane = divider.parentElement.querySelector(":scope > " + config.after);
        const before = beforePane.getBoundingClientRect();
        const after = afterPane.getBoundingClientRect();
        const size = config.vertical ? before.width : before.height;
        const frameBefore = paneFrame(beforePane, config.vertical);
        return {
            config: config,
            start: config.vertical ? before.left : before.top,
            end: config.vertical ? before.right : before.bottom,
            size: size,
            total: size + (config.vertical ? after.width : after.height),
            // Grid and flex share out only the space inside the panes' borders (the editor has some), so the saved
            // percentage is of that space.
            frameBefore: frameBefore,
            frame: frameBefore + paneFrame(afterPane, config.vertical)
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

    // Called by ProblemWorkspace each time it renders a new workspace (@key recreates it per Problem).
    window.leetcoach.updateDividers = function () {
        document.querySelectorAll(".pane-divider").forEach(updateDividerValues);
    };

    // Apply the saved sizes as soon as the script runs, before Blazor starts, so the workspace doesn't jump from the
    // default. Anything that isn't a percentage strictly between 0 and 100 is ignored.
    Object.keys(paneDividers).forEach(function (name) {
        const config = paneDividers[name];
        const percent = Number(window.leetcoach.getPreference(config.key));
        if (percent > 0 && percent < 100) {
            applyDividerSize(config, percent);
        }
    });

    let drag = null;

    document.addEventListener("pointerdown", function (e) {
        const divider = dividerAt(e.target);
        if (!divider || e.button !== 0) {
            return;
        }
        // Capture keeps the moves coming to the divider when the pointer crosses Monaco, which handles pointer events
        // itself. preventDefault stops the drag from selecting text but also the focus a click gives, so focus it here
        // and the arrow keys work straight after a drag.
        e.preventDefault();
        divider.focus({ preventScroll: true });
        divider.setPointerCapture(e.pointerId);
        divider.classList.add("dragging");
        // Where on the divider it was grabbed, so the divider doesn't jump to centre itself on the pointer.
        const m = measureDivider(divider);
        drag = { divider: divider, offset: (m.config.vertical ? e.clientX : e.clientY) - m.end, percent: null };
    });

    document.addEventListener("pointermove", function (e) {
        if (!drag) {
            return;
        }
        const m = measureDivider(drag.divider);
        const pointer = m.config.vertical ? e.clientX : e.clientY;
        drag.percent = resizeDivider(drag.divider, m, pointer - drag.offset - m.start);
    });

    function endDrag() {
        if (!drag) {
            return;
        }
        const config = paneDividers[drag.divider.dataset.divider];
        if (drag.percent !== null) {
            window.leetcoach.setPreference(config.key, String(drag.percent));
        }
        drag.divider.classList.remove("dragging");
        drag = null;
    }

    document.addEventListener("pointerup", endDrag);
    document.addEventListener("pointercancel", endDrag);

    document.addEventListener("dblclick", function (e) {
        const divider = dividerAt(e.target);
        if (!divider) {
            return;
        }
        const config = paneDividers[divider.dataset.divider];
        applyDividerSize(config, null);
        window.leetcoach.removePreference(config.key);
        updateDividerValues(divider);
    });

    document.addEventListener("keydown", function (e) {
        const divider = dividerAt(e.target);
        // Leave Alt+arrows (back and forward) and other shortcuts to the browser.
        if (!divider || e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) {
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
})();
