export function open(dialog, component) {
    const previousFocus = document.activeElement;

    // Closing is done by the component removing the element. Other elements inside also have cancel events.
    dialog.addEventListener("cancel", event => {
        if (event.target !== dialog)
            return;

        event.preventDefault();
        component.invokeMethodAsync("Cancel");
    });

    // Browsers don't allow blocking closing multiple times in a row
    dialog.addEventListener("close", event => {
        if (event.target === dialog && dialog.isConnected) {
            dialog.showModal();
            component.invokeMethodAsync("Cancel");
        }
    });

    // Removing an element doesn't return the focus like normally closing a dialog does
    new MutationObserver((_, observer) => {
        if (dialog.isConnected)
            return;

        observer.disconnect();
        if (previousFocus?.isConnected && (!document.activeElement || document.activeElement === document.body))
            previousFocus.focus();
    }).observe(dialog.parentElement, {childList: true});

    dialog.showModal();
}
