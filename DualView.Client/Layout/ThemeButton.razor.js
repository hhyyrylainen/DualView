// The theme needs to work before any page scripts are loaded, so the implementation is in app.js

export function getChoice() {
    return window.dualViewTheme.getChoice();
}

export function setChoice(choice) {
    window.dualViewTheme.setChoice(choice);
}
