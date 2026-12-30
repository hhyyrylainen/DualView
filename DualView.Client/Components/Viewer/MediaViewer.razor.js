const KEYS = ["ArrowLeft", "ArrowRight", " "];

/**
 * Keys work without needing to first click on the viewer, but not when something else would use them
 */
export function listenToKeys(container, component) {
    const abort = new AbortController();

    document.addEventListener("keydown", event => {
        if (!KEYS.includes(event.key) || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey)
            return;

        const topDialog = [...document.querySelectorAll("dialog:modal")].at(-1);
        if ((topDialog && !topDialog.contains(container)) || document.querySelector(":popover-open"))
            return;

        const isCheckbox = event.target.type === "checkbox";
        if (event.target.closest("input, textarea, select") && !(isCheckbox && event.key !== " "))
            return;

        // Space presses the focused button
        if (event.key === " " && event.target.closest("button, a"))
            return;

        // Videos would use these for seeking and pausing
        event.preventDefault();
        event.stopPropagation();
        component.invokeMethodAsync("OnKeyPressed", event.key);
    }, {capture: true, signal: abort.signal});

    return {
        start() {
        },

        dispose() {
            abort.abort();
        },
    };
}
