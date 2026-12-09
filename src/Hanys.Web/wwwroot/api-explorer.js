// Sends the developer page's example requests from the visitor's browser, so what they see is
// exactly what the public API answers (including rate limits).
window.hanysApi = {
    maxBodyLength: 6000,

    send: async function (path) {
        const started = performance.now();
        try {
            const response = await fetch(path, { headers: { Accept: "application/json" }, cache: "no-store" });
            const text = await response.text();
            let body = text;
            try { body = JSON.stringify(JSON.parse(text), null, 2); } catch { /* not JSON: show as-is */ }
            const truncated = body.length > this.maxBodyLength;
            return {
                status: response.status,
                statusText: response.statusText,
                durationMs: Math.round(performance.now() - started),
                contentType: response.headers.get("content-type"),
                retryAfter: response.headers.get("retry-after"),
                body: truncated ? body.slice(0, this.maxBodyLength) : body,
                truncated: truncated
            };
        } catch {
            return {
                status: 0, statusText: "Network error", durationMs: Math.round(performance.now() - started),
                contentType: null, retryAfter: null, body: "", truncated: false
            };
        }
    },

    copy: async function (text) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            return false;
        }
    }
};
