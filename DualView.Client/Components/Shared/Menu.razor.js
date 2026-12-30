const MARGIN = 4;
const ITEM_SELECTOR = "[role^=menuitem]:not(:disabled)";

/**
 * No mouse button should be down when this is called, as releasing it could count as a click outside of the menu
 */
export function showAt(menu, x, y) {
    show(menu, x, y, y);
}

export function showBelow(menu, anchor) {
    if (menu.matches(":popover-open")) {
        menu.hidePopover();
        return;
    }

    const area = anchor.getBoundingClientRect();
    show(menu, area.left, area.bottom, area.top);
}

export function hide(menu) {
    if (menu.matches(":popover-open"))
        menu.hidePopover();
}

function show(menu, x, bottom, top) {
    if (!menu.dataset.hasKeys) {
        menu.dataset.hasKeys = "true";
        menu.addEventListener("keydown", event => onKeyDown(menu, event));
    }

    if (!menu.matches(":popover-open"))
        menu.showPopover();

    const {width, height} = menu.getBoundingClientRect();

    // Goes above if there isn't enough space below
    const fitsBelow = bottom + height + MARGIN <= window.innerHeight;
    const y = fitsBelow ? bottom : Math.max(MARGIN, Math.min(top - height, window.innerHeight - height - MARGIN));

    menu.style.left = `${Math.max(MARGIN, Math.min(x, window.innerWidth - width - MARGIN))}px`;
    menu.style.top = `${y}px`;
    menu.querySelector(ITEM_SELECTOR)?.focus({preventScroll: true});
}

function onKeyDown(menu, event) {
    const items = [...menu.querySelectorAll(ITEM_SELECTOR)];
    const index = items.indexOf(document.activeElement);
    let next;

    switch (event.key) {
        case "ArrowDown":
            next = (index + 1) % items.length;
            break;
        case "ArrowUp":
            next = (index - 1 + items.length) % items.length;
            break;
        case "Home":
            next = 0;
            break;
        case "End":
            next = items.length - 1;
            break;
        case "Tab":
            menu.hidePopover();
            return;
        default:
            return;
    }

    event.preventDefault();
    event.stopPropagation();
    items[next]?.focus();
}
