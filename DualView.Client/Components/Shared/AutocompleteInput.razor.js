const MARGIN = 4;

/**
 * Shows the list next to the input until the list is removed from the page
 */
export function show(list, input) {
    // Already closed again
    if (!list?.isConnected)
        return;

    list.showPopover();

    const abort = new AbortController();
    const options = {signal: abort.signal, capture: true, passive: true};

    const update = () => {
        if (!list.isConnected) {
            abort.abort();
            return;
        }

        const area = input.getBoundingClientRect();
        list.style.width = `${area.width}px`;
        list.style.left = `${area.left}px`;

        // Goes above only if there is more space there
        const height = list.offsetHeight;
        const above = area.bottom + height + MARGIN > window.innerHeight && area.top > window.innerHeight - area.bottom;
        list.style.top = `${above ? Math.max(MARGIN, area.top - height) : area.bottom}px`;
    };

    update();
    window.addEventListener("scroll", update, options);
    window.addEventListener("resize", update, options);
    new ResizeObserver((_, observer) => {
        update();

        if (!list.isConnected)
            observer.disconnect();
    }).observe(list);
}
