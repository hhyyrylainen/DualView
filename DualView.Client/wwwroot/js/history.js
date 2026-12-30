/**
 * Goes back if the address still has the given end
 */
export function goBackFrom(end) {
    if (location.hash === end)
        history.back();
}

/**
 * Removes the end of the address that means an open overlay when going forward to it, as the overlay can't be opened
 * again. Blazor doesn't tell .NET code about this kind of navigation.
 */
export function cleanAddress(end) {
    window.addEventListener("popstate", () => {
        if (location.hash === end && !document.querySelector("dialog[open] .viewer"))
            history.replaceState(history.state, "", location.href.slice(0, -end.length));
    });
}
