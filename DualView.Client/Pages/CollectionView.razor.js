function findGrid(area) {
    return area.querySelector(".media-grid");
}

export function getScroll(area) {
    return findGrid(area)?.scrollTop ?? 0;
}

/**
 * Sets the scroll position after the grid has first reset it due to showing a new page
 */
export function setScroll(area, position) {
    requestAnimationFrame(() => {
        const grid = findGrid(area);
        if (grid)
            grid.scrollTop = position;
    });
}
