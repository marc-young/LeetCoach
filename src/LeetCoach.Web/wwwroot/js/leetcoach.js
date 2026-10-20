// LeetCoach's small browser helpers, called from Blazor.
window.leetcoach = {
    // Per-browser preferences. Storage can be unavailable (private windows, blocked site data), so never throw.
    getPreference: function (key) {
        try { return window.localStorage.getItem("leetcoach." + key); } catch { return null; }
    },
    setPreference: function (key, value) {
        try { window.localStorage.setItem("leetcoach." + key, value); } catch { /* not persisted */ }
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
