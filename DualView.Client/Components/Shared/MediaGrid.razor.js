// Start loading slightly before items are visible to make normal scrolling feel smooth. The native loading="lazy" is
// not used as browsers have a margin of thousands of pixels for it, which is most of a page of thumbnails, and it
// doesn't work for videos everywhere.
const PRELOAD_MARGIN = "300px";

const LAZY_SELECTOR = "[data-lazy-src]";
const ITEM_SELECTOR = ".media-item";

const DRAG_START_DISTANCE = 8;
const DROP_SEARCH_DISTANCE = 24;
const AUTO_SCROLL_AREA = 60;
const AUTO_SCROLL_SPEED = 18;

// Scroll positions by page address and grid, used to restore the position when navigating back
const scrollPositions = new Map();
// Address that was reached by navigating through the browser history
let historyAddress = null;

window.addEventListener("popstate", () => historyAddress = getAddress());

// .NET side of each grid by the element
const components = new WeakMap();

/**
 * Handles thumbnail loading, scroll position, and user input for a grid. Items added to the grid later are automatically
 * detected.
 */
export function createGrid(container, component) {
    components.set(container, component);

    const loader = createLoader(container);
    const abort = new AbortController();
    let shownAddress = null;
    let customOpen = false;

    addInputListeners(container, component, abort.signal, () => customOpen);

    container.addEventListener("scroll", () => {
        // While the next page is loading, the old items are still visible but the address has already changed
        if (shownAddress === getAddress())
            scrollPositions.set(getScrollKey(container), container.scrollTop);
    }, {passive: true, signal: abort.signal});

    return {
        onItemsShown(hasCustomOpen) {
            customOpen = hasCustomOpen;
            updateFocusableItem(container);

            // The same address means that the items were just refreshed. A grid in a hidden tab isn't what the address
            // is about, and it needs to be in the same position when it is shown again.
            const address = getAddress();
            if (shownAddress === address || (shownAddress !== null && container.getClientRects().length === 0))
                return;

            shownAddress = address;
            if (historyAddress !== address)
                historyAddress = null;

            container.scrollTop = historyAddress ? scrollPositions.get(getScrollKey(container)) ?? 0 : 0;
        },

        scrollTo(key) {
            findItem(container, key)?.scrollIntoView({block: "nearest"});
        },

        dispose() {
            loader.dispose();
            abort.abort();
            components.delete(container);
        },
    };
}

function getAddress() {
    return location.href.split("#")[0];
}

function getScrollKey(container) {
    return `${container.dataset.scrollKey ?? ""} ${getAddress()}`;
}

function getItem(element) {
    return element instanceof Element ? element.closest(ITEM_SELECTOR) : null;
}

function findItem(container, key) {
    return container.querySelector(`:scope > [data-key="${CSS.escape(key)}"]`);
}

// Thumbnail loading

function createLoader(container) {
    const visible = new WeakSet();

    // The margin of the root only works for the outermost scrolling area, and not all browsers have the other one
    const intersectionObserver = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (entry.isIntersecting) {
                visible.add(entry.target);
                startLoading(entry.target);
            } else {
                visible.delete(entry.target);
                cancelLoading(entry.target);
            }
        }
    }, {rootMargin: PRELOAD_MARGIN, scrollMargin: PRELOAD_MARGIN});

    const mutationObserver = new MutationObserver(mutations => {
        for (const mutation of mutations) {
            if (mutation.type === "attributes") {
                // The media has changed. Ones that aren't visible are loaded when they are the next time.
                const element = mutation.target;
                if (visible.has(element)) {
                    element.src = element.dataset.lazySrc;
                } else {
                    element.removeAttribute("src");
                }

                continue;
            }

            forEachLazyElement(mutation.removedNodes, element => {
                // Reordering items also removes and adds them
                if (element.isConnected)
                    return;

                intersectionObserver.unobserve(element);
                visible.delete(element);
                cancelLoading(element);
            });
            forEachLazyElement(mutation.addedNodes, element => intersectionObserver.observe(element));
        }
    });

    mutationObserver.observe(container, {
        childList: true, subtree: true, attributes: true, attributeFilter: ["data-lazy-src"],
    });
    forEachLazyElement(container.children, element => intersectionObserver.observe(element));

    return {
        dispose() {
            intersectionObserver.disconnect();
            mutationObserver.disconnect();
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

// Mouse and keyboard

function addInputListeners(container, component, signal, hasCustomOpen) {
    const isSelectable = () => container.classList.contains("selectable");
    const afterRelease = createReleaseWaiter(container, signal);

    container.addEventListener("click", event => {
        const item = getItem(event.target);

        // Contents after items may have their own actions
        if (!item || !event.target.closest(".media-link"))
            return;

        if (isSelectable()) {
            event.preventDefault();
            focusItem(container, item);
            component.invokeMethodAsync("OnItemClicked", item.dataset.key, event.shiftKey);
        } else if (hasCustomOpen() && !event.ctrlKey && !event.metaKey && !event.shiftKey) {
            event.preventDefault();
            component.invokeMethodAsync("OnItemOpened", item.dataset.key);
        }
    }, {signal});

    container.addEventListener("dblclick", event => {
        const item = getItem(event.target);

        if (item && isSelectable() && event.target.closest(".media-link"))
            component.invokeMethodAsync("OnItemOpened", item.dataset.key);
    }, {signal});

    container.addEventListener("contextmenu", event => {
        const item = getItem(event.target);

        // The browser's own menu can still be opened by holding down shift
        if (!item || event.shiftKey)
            return;

        event.preventDefault();

        // Opened with the keyboard
        let {clientX: x, clientY: y} = event;
        if (event.button !== 2 && x === 0 && y === 0) {
            const area = item.getBoundingClientRect();
            x = area.left + area.width / 2;
            y = area.top + area.height / 2;
        }

        const key = item.dataset.key;
        afterRelease(() => component.invokeMethodAsync("OnMenuRequested", key, x, y));
    }, {signal});

    container.addEventListener("keydown", event => onKeyDown(container, component, isSelectable(), event), {signal});
    container.addEventListener("pointerdown", event => startPossibleDrag(container, event), {signal});
}

/**
 * Creates a function that runs a callback once no mouse button or finger is held down. On some systems the contextmenu
 * event comes already when the button is pressed, and browsers can close a menu opened then when the button is released,
 * as that is a click outside of the menu.
 */
function createReleaseWaiter(container, signal) {
    let pressed = false;
    let waiting = null;

    const onReleased = () => {
        pressed = false;

        // The browser closes menus only after this event
        if (waiting)
            setTimeout(waiting);

        waiting = null;
    };

    // The release isn't reported when the browser's own menu opens, which is the case with shift
    container.addEventListener("pointerdown", event => pressed = !event.shiftKey, {capture: true, signal});
    window.addEventListener("pointerup", onReleased, {capture: true, signal});
    window.addEventListener("pointercancel", onReleased, {capture: true, signal});

    return callback => {
        if (pressed) {
            waiting = callback;
        } else {
            callback();
        }
    };
}

function onKeyDown(container, component, selectable, event) {
    const item = getItem(event.target);

    // In grids without selection the items are normal links
    if (!selectable || !item || event.target !== item || event.altKey)
        return;

    const items = [...container.querySelectorAll(`:scope > ${ITEM_SELECTOR}`)];
    const index = items.indexOf(item);
    const columns = getComputedStyle(container).gridTemplateColumns.split(" ").length;
    let next = null;

    switch (event.key) {
        case " ":
            component.invokeMethodAsync("OnItemClicked", item.dataset.key, event.shiftKey);
            break;
        case "Enter":
            component.invokeMethodAsync("OnItemOpened", item.dataset.key);
            break;
        case "a":
            if (!event.ctrlKey && !event.metaKey)
                return;

            component.invokeMethodAsync("OnSelectAll");
            break;
        case "ArrowLeft":
            next = index - 1;
            break;
        case "ArrowRight":
            next = index + 1;
            break;
        case "ArrowUp":
            next = index - columns;
            break;
        case "ArrowDown":
            next = index + columns;
            break;
        case "Home":
            next = 0;
            break;
        case "End":
            next = items.length - 1;
            break;
        default:
            return;
    }

    event.preventDefault();

    if (next != null && items[next])
        focusItem(container, items[next]);
}

/**
 * Only one item can be reached with tab, otherwise moving past a grid would take forever
 */
function updateFocusableItem(container, item = null) {
    if (!container.classList.contains("selectable"))
        return;

    const current = container.querySelector(":scope > [tabindex='0']");
    const wanted = item ?? current ?? container.querySelector(`:scope > ${ITEM_SELECTOR}`);

    if (current && current !== wanted)
        current.tabIndex = -1;

    if (wanted)
        wanted.tabIndex = 0;
}

function focusItem(container, item) {
    updateFocusableItem(container, item);
    item.focus({preventScroll: true});
    item.scrollIntoView({block: "nearest"});
}

// Dragging. This doesn't use the browser's drag and drop as that shows a forbidden cursor on everything else, and can't
// scroll while dragging in all browsers. Only the final drop is reported to .NET.

function startPossibleDrag(container, event) {
    const item = getItem(event.target);

    // With touch this same movement scrolls
    if (!item || event.button !== 0 || event.pointerType === "touch" || !container.dataset.dragGroup ||
        !event.target.closest(".media-link")) {
        return;
    }

    const startX = event.clientX;
    const startY = event.clientY;
    const abort = new AbortController();
    const options = {signal: abort.signal};
    let drag = null;

    const stop = () => {
        abort.abort();
        drag?.dispose();
    };

    document.addEventListener("pointermove", moveEvent => {
        // The button may have been released outside the window
        if (!(moveEvent.buttons & 1)) {
            stop();
            return;
        }

        if (!drag) {
            if (Math.abs(moveEvent.clientX - startX) < DRAG_START_DISTANCE &&
                Math.abs(moveEvent.clientY - startY) < DRAG_START_DISTANCE) {
                return;
            }

            drag = createDrag(container, item);
        }

        drag.move(moveEvent.clientX, moveEvent.clientY, moveEvent.ctrlKey);
    }, options);

    document.addEventListener("pointerup", upEvent => {
        if (drag) {
            blockNextClick();
            drag.drop(upEvent.ctrlKey);
        }

        stop();
    }, options);

    document.addEventListener("pointercancel", stop, options);
    window.addEventListener("blur", stop, options);
    document.addEventListener("keydown", keyEvent => {
        if (!drag)
            return;

        if (keyEvent.key === "Escape") {
            keyEvent.preventDefault();
            keyEvent.stopPropagation();
            blockNextClick();
            stop();
        } else if (keyEvent.key === "Control") {
            drag.setCopy(true);
        }
    }, {...options, capture: true});
    document.addEventListener("keyup", keyEvent => {
        if (keyEvent.key === "Control")
            drag?.setCopy(false);
    }, options);

    // Selecting text would start otherwise
    document.addEventListener("selectstart", selectEvent => selectEvent.preventDefault(), options);
}

/**
 * The browser sends a click after the button is released if it is still on the same item
 */
function blockNextClick() {
    const block = event => {
        event.preventDefault();
        event.stopPropagation();
    };

    document.addEventListener("click", block, {capture: true, once: true});

    const remove = () => setTimeout(() => document.removeEventListener("click", block, {capture: true}), 0);
    document.addEventListener("pointerup", remove, {once: true, capture: true});
    document.addEventListener("pointerdown", remove, {once: true, capture: true});

    // Normally this is called while handling the button being released, and the click comes right after it
    setTimeout(() => {
        if (!isButtonDown)
            remove();
    }, 0);
}

let isButtonDown = false;
document.addEventListener("pointerdown", () => isButtonDown = true, true);
document.addEventListener("pointerup", () => isButtonDown = false, true);
document.addEventListener("pointercancel", () => isButtonDown = false, true);

function createDrag(source, item) {
    const dragged = new Set(source.querySelectorAll(":scope > .media-item.selected"));
    dragged.add(item);
    dragged.forEach(element => element.dataset.dragging = "");

    const label = document.createElement("div");
    label.className = "drag-label";

    // Elements outside an open dialog are behind it
    (source.closest("dialog") ?? document.body).append(label);

    let x = 0;
    let y = 0;
    let copy = false;
    let target = null;
    let frame = requestAnimationFrame(scrollNearEdges);

    function clearTarget() {
        target?.item?.removeAttribute("data-drop");
        target?.grid.removeAttribute("data-drop-end");
        target = null;
    }

    function updateTarget() {
        const newTarget = findDropTarget(x, y, source, dragged);

        if (newTarget?.item !== target?.item || newTarget?.grid !== target?.grid || newTarget?.after !== target?.after) {
            clearTarget();
            target = newTarget;

            if (target?.item) {
                target.item.dataset.drop = target.after ? "after" : "before";
            } else if (target) {
                target.grid.dataset.dropEnd = "";
            }
        }

        updateLabel();
    }

    function updateLabel() {
        const count = dragged.size === 1 ? "1 item" : `${dragged.size} items`;
        label.textContent = `${copy && target && target.grid !== source ? "Copy" : "Move"} ${count}`;
        label.style.transform = `translate(${x + 14}px, ${y + 14}px)`;
    }

    function scrollNearEdges() {
        frame = requestAnimationFrame(scrollNearEdges);

        for (let element = document.elementFromPoint(x, y); element; element = element.parentElement) {
            if (element.scrollHeight <= element.clientHeight ||
                !["auto", "scroll"].includes(getComputedStyle(element).overflowY)) {
                continue;
            }

            const area = element.getBoundingClientRect();
            const before = element.scrollTop;

            if (y < area.top + AUTO_SCROLL_AREA) {
                element.scrollTop -= AUTO_SCROLL_SPEED;
            } else if (y > area.bottom - AUTO_SCROLL_AREA) {
                element.scrollTop += AUTO_SCROLL_SPEED;
            }

            if (element.scrollTop !== before) {
                updateTarget();
                break;
            }
        }
    }

    return {
        move(newX, newY, newCopy) {
            x = newX;
            y = newY;
            copy = newCopy;
            updateTarget();
        },

        setCopy(newCopy) {
            copy = newCopy;
            updateLabel();
        },

        drop(newCopy) {
            if (!target)
                return;

            components.get(target.grid)?.invokeMethodAsync("OnItemsDropped", source.id, item.dataset.key,
                target.item?.dataset.key ?? null, target.after, newCopy);
        },

        dispose() {
            cancelAnimationFrame(frame);
            clearTarget();
            label.remove();
            dragged.forEach(element => element.removeAttribute("data-dragging"));
        },
    };
}

function findDropTarget(x, y, source, dragged) {
    const element = document.elementFromPoint(x, y);
    const grid = element?.closest(".media-grid[data-drag-group]");

    if (!grid || grid.dataset.dragGroup !== source.dataset.dragGroup)
        return null;

    const item = getItem(element) ?? findNearestItem(grid, x, y);

    if (!item)
        return {grid, item: null, after: true};

    if (dragged.has(item))
        return null;

    const area = item.getBoundingClientRect();
    return {grid, item, after: x > area.left + area.width / 2};
}

/**
 * Makes the gaps between items work as targets. Without this they would mean the end of the grid.
 */
function findNearestItem(grid, x, y) {
    let nearest = null;
    let nearestDistance = DROP_SEARCH_DISTANCE;

    for (const item of grid.querySelectorAll(`:scope > ${ITEM_SELECTOR}`)) {
        const area = item.getBoundingClientRect();
        const distance = Math.hypot(Math.max(area.left - x, 0, x - area.right),
            Math.max(area.top - y, 0, y - area.bottom));

        if (distance < nearestDistance) {
            nearest = item;
            nearestDistance = distance;
        }
    }

    return nearest;
}
