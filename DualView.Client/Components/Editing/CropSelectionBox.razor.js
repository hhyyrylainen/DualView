/**
 * Moves a corner of the box with the mouse. Rendering the component on each movement would be slow.
 */
export function followMouse(box, startX, startY) {
    // The second corner may have been clicked before this script was loaded
    if (!box) {
        return {
            start() {
            },
            dispose() {
            },
        };
    }

    const abort = new AbortController();
    const svg = box.ownerSVGElement;

    function onMove(event) {
        const area = svg.getBoundingClientRect();
        const {width, height} = svg.viewBox.baseVal;

        if (!area.width || !area.height)
            return;

        const x = toPixels(event.clientX - area.left, area.width, width);
        const y = toPixels(event.clientY - area.top, area.height, height);

        for (const rect of box.children) {
            rect.setAttribute("x", Math.min(startX, x));
            rect.setAttribute("y", Math.min(startY, y));
            rect.setAttribute("width", Math.abs(x - startX));
            rect.setAttribute("height", Math.abs(y - startY));
        }
    }

    return {
        start() {
            const view = svg.closest(".media-view");
            view.addEventListener("pointermove", onMove, {signal: abort.signal});

            // The image moves under the mouse when zooming
            view.addEventListener("wheel", onMove, {signal: abort.signal, passive: true});
        },

        dispose() {
            abort.abort();
        },
    };
}

function toPixels(position, shownSize, size) {
    return Math.round(Math.min(Math.max(position / shownSize, 0), 1) * size);
}
