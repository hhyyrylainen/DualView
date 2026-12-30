// Things that need to work before Blazor has started or that Blazor can't do

(() => {
    // Theme. This is in the page header without defer so that the right theme is used from the first paint. When the
    // user has made a choice, the server has already set the theme based on the cookie.
    const root = document.documentElement;
    const systemDark = window.matchMedia("(prefers-color-scheme: dark)");

    function getChoice() {
        return document.cookie.match(/(?:^|;\s*)theme=(light|dark)/)?.[1] ?? "auto";
    }

    function applyTheme() {
        const choice = getChoice();
        root.dataset.bsTheme = choice === "auto" ? systemDark.matches ? "dark" : "light" : choice;
    }

    applyTheme();
    systemDark.addEventListener("change", applyTheme);

    // The choice may have been changed in another tab
    document.addEventListener("visibilitychange", applyTheme);

    window.dualViewTheme = {
        getChoice,
        setChoice(choice) {
            const value = choice === "auto" ? "theme=; max-age=0" : `theme=${choice}; max-age=${400 * 24 * 60 * 60}`;
            document.cookie = `${value}; path=/; SameSite=Lax`;
            applyTheme();
        },
    };

    // AutocompleteInput. Blazor can't block default actions based on which key was pressed.
    document.addEventListener("keydown", event => {
        const input = event.target;

        if (!(input instanceof HTMLInputElement) || input.getAttribute("aria-autocomplete") !== "list" ||
            input.getAttribute("aria-expanded") !== "true") {
            return;
        }

        const highlighted = input.hasAttribute("aria-activedescendant");

        if (["ArrowUp", "ArrowDown", "Escape"].includes(event.key) || (event.key === "Enter" && highlighted))
            event.preventDefault();
    });
})();
