export function createAttention(component) {
    const abort = new AbortController();
    let waiting = false;

    const isVisited = () => document.visibilityState === "visible" && document.hasFocus();

    const check = () => {
        if (!waiting || !isVisited())
            return;

        waiting = false;
        component.invokeMethodAsync("OnPageVisited");
    };

    document.addEventListener("visibilitychange", check, {signal: abort.signal});
    window.addEventListener("focus", check, {signal: abort.signal});

    return {
        /**
         * @returns True if the user is not looking at the page
         */
        request() {
            waiting = !isVisited();
            return waiting;
        },

        dispose() {
            abort.abort();
        },
    };
}
