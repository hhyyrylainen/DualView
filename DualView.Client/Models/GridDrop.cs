namespace DualView.Client.Models;

/// <summary>
///   Items were dropped on a grid
/// </summary>
/// <param name="Items">The dragged items in the order they were in</param>
/// <param name="SourceTag">The tag of the grid the items were dragged from</param>
/// <param name="IsSameGrid">True when the items are moved within a grid</param>
/// <param name="Target">The item next to the drop location, null when dropped on an empty area</param>
/// <param name="InsertAfter">True if the items go after the target instead of before it</param>
/// <param name="Index">Index in the grid (before anything is moved) where the items should be inserted</param>
/// <param name="Copy">True if Ctrl was held down</param>
public sealed record GridDrop(IReadOnlyList<MediaItem> Items, object? SourceTag, bool IsSameGrid, MediaItem? Target,
    bool InsertAfter, int Index, bool Copy);
