// Start loading slightly before items are visible to make normal scrolling feel smooth. The native loading="lazy" is
// not used as browsers have a margin of thousands of pixels for it, which is most of a page of thumbnails, and it
// doesn't work for videos everywhere.
const PRELOAD_MARGIN = "300px";

const LAZY_SELECTOR = "[data-lazy-src]";

// Scroll positions by page address, used to restore the position when navigating back
const scrollPositions = new Map();
let navigatedThroughHistory = false;

window.addEventListener("popstate", () => navigatedThroughHistory = true);

/**
 * Handles thumbnail loading and scroll position for a scrollable container. Items added to the container later are
 * automatically detected.
 */
export function createLoader(container) {
    const intersectionObserver = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (entry.isIntersecting) {
                startLoading(entry.target);
            } else {
                cancelLoading(entry.target);
            }
        }
    }, {root: container, rootMargin: PRELOAD_MARGIN});

    const mutationObserver = new MutationObserver(mutations => {
        for (const mutation of mutations) {
            forEachLazyElement(mutation.removedNodes, element => {
                intersectionObserver.unobserve(element);
                cancelLoading(element);
            });
            forEachLazyElement(mutation.addedNodes, element => intersectionObserver.observe(element));
        }
    });

    mutationObserver.observe(container, {childList: true, subtree: true});
    forEachLazyElement(container.children, element => intersectionObserver.observe(element));

    let shownAddress = null;

    const onScroll = () => {
        // While the next page is loading, the old items are still visible but the address has already changed
        if (shownAddress === location.href)
            scrollPositions.set(shownAddress, container.scrollTop);
    };

    container.addEventListener("scroll", onScroll, {passive: true});

    return {
        onItemsShown() {
            // The same address means that the items were just refreshed
            if (shownAddress === location.href)
                return;

            shownAddress = location.href;
            container.scrollTop = navigatedThroughHistory ? scrollPositions.get(shownAddress) ?? 0 : 0;
            navigatedThroughHistory = false;
        },

        dispose() {
            intersectionObserver.disconnect();
            mutationObserver.disconnect();
            container.removeEventListener("scroll", onScroll);
        },
    };
}

function forEachLazyElement(nodes, callback) {
    for (const node of nodes) {
        if (!(node instanceof Element))
            continue;

        if (node.matches(LAZY_SELECTOR))
            callback(node);

        node.querySelectorAll(LAZY_SELECTOR).forEach(callback);
    }
}

function isVideo(element) {
    return element instanceof HTMLVideoElement;
}

function startLoading(element) {
    if (element.hasAttribute("src"))
        return;

    // The muted attribute only has an effect for elements created by the HTML parser, and without being muted autoplay
    // is blocked
    if (isVideo(element))
        element.muted = true;

    element.src = element.dataset.lazySrc;
}

/**
 * Cancels unfinished loads so that quickly scrolling past items doesn't leave a long queue of requests to wait for
 */
function cancelLoading(element) {
    if (!element.hasAttribute("src"))
        return;

    const finished = isVideo(element) ? element.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA : element.complete;

    if (finished)
        return;

    element.removeAttribute("src");

    if (isVideo(element))
        element.load();
}
