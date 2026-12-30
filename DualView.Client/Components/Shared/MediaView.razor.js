const MIN_ZOOM = 0.05;
const MAX_ZOOM = 60;
const CLICK_DISTANCE = 6;

/**
 * Handles zooming and panning. The view is stored relative to how the image fits in the container, so that it stays
 * sensible when the container size changes.
 */
export function createView(container, component) {
    const abort = new AbortController();
    const {signal} = abort;

    // The position is the distance of the image center from the container center
    let zoom = 1;
    let offsetX = 0;
    let offsetY = 0;

    let width = 0;
    let height = 0;
    let reported = null;

    const pointers = new Map();
    let moved = false;
    let startX = 0;
    let startY = 0;

    const getContent = () => container.querySelector(".view-content");

    function getSize(content) {
        return content instanceof HTMLVideoElement ?
            [content.videoWidth, content.videoHeight] : [content.naturalWidth, content.naturalHeight];
    }

    function getScale() {
        return width && height ? Math.min(container.clientWidth / width, container.clientHeight / height) * zoom : 1;
    }

    function apply() {
        const stage = container.querySelector(".view-stage");
        if (!stage || !width || !height)
            return;

        const scale = getScale();
        const x = container.clientWidth / 2 + offsetX - width * scale / 2;
        const y = container.clientHeight / 2 + offsetY - height * scale / 2;
        stage.style.width = `${width}px`;
        stage.style.height = `${height}px`;
        stage.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;

        // For the overlay, as non-scaling-stroke doesn't take the scale of the stage into account
        stage.style.setProperty("--screen-pixel", `${1 / scale}px`);
        stage.dataset.ready = "";
    }

    function reset() {
        zoom = 1;
        offsetX = 0;
        offsetY = 0;
        apply();
    }

    /**
     * Keeps the point under the cursor in place while zooming
     */
    function zoomAt(clientX, clientY, factor) {
        const area = container.getBoundingClientRect();
        const newZoom = Math.min(Math.max(zoom * factor, MIN_ZOOM), MAX_ZOOM);
        const change = newZoom / zoom;
        const x = clientX - area.left - area.width / 2;
        const y = clientY - area.top - area.height / 2;

        offsetX += (1 - change) * (x - offsetX);
        offsetY += (1 - change) * (y - offsetY);
        zoom = newZoom;
        apply();
    }

    function onContentReady(content) {
        const address = content.getAttribute("src");
        const [newWidth, newHeight] = getSize(content);

        // Formats that are only partially supported may load without having a picture
        if (!newWidth || !newHeight) {
            onContentFailed(content);
            return;
        }

        width = newWidth;
        height = newHeight;
        apply();

        const report = `${address} ${width} ${height}`;
        if (reported === report)
            return;

        reported = report;
        component.invokeMethodAsync("OnContentLoaded", address, width, height);
    }

    function onContentFailed(content) {
        reported = null;
        component.invokeMethodAsync("OnContentFailed", content.getAttribute("src"));
    }

    // These events don't bubble but can be captured, which works also when the elements are replaced
    const isContent = event => event.target.classList?.contains("view-content");

    for (const name of ["load", "loadedmetadata"]) {
        container.addEventListener(name, event => {
            if (isContent(event))
                onContentReady(event.target);
        }, {signal, capture: true});
    }

    container.addEventListener("error", event => {
        if (isContent(event))
            onContentFailed(event.target);
    }, {signal, capture: true});

    container.addEventListener("wheel", event => {
        if (!width)
            return;

        event.preventDefault();

        // Same speeds as in the desktop app: slower with shift, faster with control. Browsers may change the direction
        // with shift to horizontal.
        const base = event.ctrlKey ? 1.35 : event.shiftKey ? 1.03 : 1.15;
        const delta = event.deltaY || event.deltaX;
        const unit = event.deltaMode === WheelEvent.DOM_DELTA_PIXEL ? 100 : 3;
        zoomAt(event.clientX, event.clientY, Math.pow(base, Math.max(-3, Math.min(3, -delta / unit))));
    }, {signal, passive: false});

    container.addEventListener("pointerdown", event => {
        // Video controls and links need to work normally
        if (!event.target.closest(".view-stage, .media-view") || event.target.closest("a, button") ||
            (event.button !== 0 && event.button !== 1) || !width) {
            return;
        }

        const isVideo = event.target instanceof HTMLVideoElement;
        if (isVideo && event.button === 0 && event.pointerType === "mouse" && event.target.controls)
            return;

        // Middle button would start automatic scrolling
        if (event.button === 1)
            event.preventDefault();

        if (pointers.size === 0) {
            moved = false;
            startX = event.clientX;
            startY = event.clientY;
        }

        pointers.set(event.pointerId, {x: event.clientX, y: event.clientY, button: event.button});

        if (!isVideo || event.button === 1)
            container.setPointerCapture(event.pointerId);
    }, {signal});

    container.addEventListener("mousedown", event => {
        if (event.button === 1)
            event.preventDefault();
    }, {signal});

    container.addEventListener("auxclick", event => {
        if (event.button === 1)
            event.preventDefault();
    }, {signal});

    container.addEventListener("pointermove", event => {
        moveCrosshair(event);

        const pointer = pointers.get(event.pointerId);
        if (!pointer)
            return;

        if (Math.hypot(event.clientX - startX, event.clientY - startY) > CLICK_DISTANCE)
            moved = true;

        if (pointers.size === 1) {
            if (moved) {
                offsetX += event.clientX - pointer.x;
                offsetY += event.clientY - pointer.y;
                container.dataset.panning = "";
                apply();
            } else {
                return;
            }
        } else if (pointers.size === 2) {
            moved = true;
            const other = [...pointers.entries()].find(([id]) => id !== event.pointerId)[1];
            const oldDistance = Math.hypot(pointer.x - other.x, pointer.y - other.y);
            const newDistance = Math.hypot(event.clientX - other.x, event.clientY - other.y);

            // The center moves half as much as one of the fingers
            offsetX += (event.clientX - pointer.x) / 2;
            offsetY += (event.clientY - pointer.y) / 2;

            if (oldDistance > 0) {
                zoomAt((event.clientX + other.x) / 2, (event.clientY + other.y) / 2, newDistance / oldDistance);
            } else {
                apply();
            }
        }

        pointer.x = event.clientX;
        pointer.y = event.clientY;
    }, {signal});

    const onPointerEnd = event => {
        if (!pointers.delete(event.pointerId))
            return;

        if (pointers.size === 0)
            container.removeAttribute("data-panning");
    };

    container.addEventListener("pointerup", event => {
        const pointer = pointers.get(event.pointerId);
        onPointerEnd(event);

        if (pointer?.button === 0 && !moved && pointers.size === 0 && container.classList.contains("clickable"))
            reportClick(event);
    }, {signal});
    container.addEventListener("pointercancel", onPointerEnd, {signal});

    // Dragging ends in a click, which would for example pause a video
    container.addEventListener("click", event => {
        if (moved) {
            event.preventDefault();
            event.stopPropagation();
        }
    }, {signal, capture: true});

    container.addEventListener("dblclick", event => {
        // Images are not the target of the event as the container has captured the pointer
        if (width && !(event.target instanceof HTMLVideoElement) && !event.target.closest("a, button") &&
            !container.classList.contains("clickable")) {
            reset();
        }
    }, {signal});

    container.addEventListener("pointerleave", () => setCrosshairVisible(false), {signal});

    function reportClick(event) {
        const area = container.getBoundingClientRect();
        const scale = getScale();
        const x = (event.clientX - area.left - area.width / 2 - offsetX) / scale + width / 2;
        const y = (event.clientY - area.top - area.height / 2 - offsetY) / scale + height / 2;
        component.invokeMethodAsync("OnClicked", Math.round(Math.min(Math.max(x, 0), width)),
            Math.round(Math.min(Math.max(y, 0), height)));
    }

    function setCrosshairVisible(visible) {
        container.querySelectorAll(".crosshair").forEach(line => line.style.display = visible ? "block" : "none");
    }

    function moveCrosshair(event) {
        const horizontal = container.querySelector(".crosshair-horizontal");
        if (!horizontal)
            return;

        const area = container.getBoundingClientRect();
        horizontal.style.top = `${event.clientY - area.top}px`;
        container.querySelector(".crosshair-vertical").style.left = `${event.clientX - area.left}px`;
        setCrosshairVisible(true);
    }

    const resizeObserver = new ResizeObserver(apply);
    resizeObserver.observe(container);

    return {
        reset,

        /**
         * Handles content that was already loaded before the event listeners existed
         */
        update() {
            const content = getContent();
            if (!content)
                return;

            if (content instanceof HTMLVideoElement) {
                if (content.error) {
                    onContentFailed(content);
                } else if (content.readyState >= HTMLMediaElement.HAVE_METADATA) {
                    onContentReady(content);
                }
            } else if (content.complete && content.getAttribute("src")) {
                onContentReady(content);
            }
        },

        dispose() {
            abort.abort();
            resizeObserver.disconnect();

            // Stops downloading immediately
            const content = getContent();
            if (content instanceof HTMLVideoElement) {
                content.removeAttribute("src");
                content.load();
            }
        },
    };
}
