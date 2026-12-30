export function createObjectUrl(content, type) {
    return URL.createObjectURL(new Blob([content], {type: type ?? ""}));
}

export function revokeObjectUrl(url) {
    URL.revokeObjectURL(url);
}
