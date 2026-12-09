// Mirrors the browser's connection to the server onto <html data-connection="...">, so the live
// dashboard badge can show "Reconnecting…" or "Offline". This has to happen in the browser: once
// the connection drops, the server can no longer change the page.
//
// Blazor raises "components-reconnect-state-changed" on its reconnect modal
// (Components/Layout/ReconnectModal.razor) with detail.state = show | hide | retrying | failed | rejected.
(function () {
    const modal = document.getElementById("components-reconnect-modal");
    if (!modal) {
        return;
    }

    const states = {
        show: "reconnecting",
        retrying: "reconnecting",
        hide: "connected",
        failed: "offline",
        rejected: "offline",
    };

    modal.addEventListener("components-reconnect-state-changed", (event) => {
        const state = states[event.detail && event.detail.state];
        if (state) {
            document.documentElement.dataset.connection = state;
        }
    });
})();
