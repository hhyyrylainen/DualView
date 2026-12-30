/**
 * Keeps the chosen files, as the files of an input are lost when more are chosen. Blazor's own InputFile has the same
 * problem, and it doesn't support dropping files on the page.
 */
export function createFileList(input, component) {
    const files = new Map();
    const abort = new AbortController();
    const {signal} = abort;
    let nextId = 1;

    function add(newFiles) {
        const added = [...newFiles].map(file => {
            const id = nextId++;
            const url = URL.createObjectURL(file);
            files.set(id, {file, url});
            return {id, name: file.name, size: file.size, lastModified: file.lastModified, url};
        });

        if (added.length > 0)
            component.invokeMethodAsync("OnFilesChosen", added);
    }

    function release(id) {
        const entry = files.get(id);
        if (!entry)
            return;

        URL.revokeObjectURL(entry.url);
        files.delete(id);
    }

    input.addEventListener("change", () => {
        add(input.files);

        // Allows choosing the same files again
        input.value = "";
    }, {signal});

    // The whole window is used, as missing a smaller area would make the browser open the file and lose the list
    window.addEventListener("dragover", event => {
        if (!event.dataTransfer?.types.includes("Files"))
            return;

        event.preventDefault();
        event.dataTransfer.dropEffect = isDialogOpen() ? "none" : "copy";
    }, {signal});

    window.addEventListener("drop", event => {
        if (!event.dataTransfer?.types.includes("Files"))
            return;

        event.preventDefault();

        if (!isDialogOpen())
            add(event.dataTransfer.files);
    }, {signal});

    return {
        getFile(id) {
            const entry = files.get(id);
            if (!entry)
                throw new Error("The file is no longer in the list");

            return entry.file;
        },

        release(ids) {
            ids.forEach(release);
        },

        dispose() {
            abort.abort();
            [...files.keys()].forEach(release);
        },
    };
}

function isDialogOpen() {
    return document.querySelector("dialog[open]") != null;
}
