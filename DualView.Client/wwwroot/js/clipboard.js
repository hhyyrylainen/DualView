export async function copyText(text) {
    // The proper API is only available when using HTTPS or localhost
    if (navigator.clipboard) {
        await navigator.clipboard.writeText(text);
        return;
    }

    // Everything outside an open modal dialog is inert, so the element needs to be inside of it
    const parent = [...document.querySelectorAll("dialog:modal")].at(-1) ?? document.body;
    const previousFocus = document.activeElement;
    const input = document.createElement("textarea");
    input.value = text;
    input.style.position = "fixed";
    input.style.opacity = "0";
    parent.append(input);
    input.select();
    const copied = document.execCommand("copy");
    input.remove();
    previousFocus?.focus();

    if (!copied)
        throw new Error("The browser didn't allow copying");
}

/**
 * @returns The text or null if not allowed
 */
export async function readText() {
    try {
        return await navigator.clipboard.readText();
    } catch {
        return null;
    }
}
