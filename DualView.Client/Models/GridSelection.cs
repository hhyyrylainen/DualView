using DualView.Shared.Utils;

namespace DualView.Client.Models;

public enum RangeSelectionMode
{
    /// <summary>
    ///   See <see cref="SelectionRangeUtils.GetBackwardsRange"/>
    /// </summary>
    Backwards,

    /// <summary>
    ///   See <see cref="SelectionRangeUtils.GetBidirectionalRange"/>
    /// </summary>
    Bidirectional,
}

/// <summary>
///   Selected items of a grid. Owned by the page that has the grid, and can be shared with the media viewer.
/// </summary>
public sealed class GridSelection
{
    private readonly HashSet<long> selectedIds = new();

    /// <summary>
    ///   Triggered after any change to the selection
    /// </summary>
    public event Action? OnChanged;

    public IReadOnlySet<long> SelectedIds => selectedIds;

    public int Count => selectedIds.Count;

    public bool IsSelected(long id)
    {
        return selectedIds.Contains(id);
    }

    /// <summary>
    ///   Gets the selected items in the order they are shown in. The selection itself has no order.
    /// </summary>
    public List<long> GetInOrder(IEnumerable<MediaItem> items)
    {
        return items.Where(i => selectedIds.Contains(i.Id)).Select(i => i.Id).ToList();
    }

    public void Set(long id, bool selected)
    {
        if (selected ? selectedIds.Add(id) : selectedIds.Remove(id))
            OnChanged?.Invoke();
    }

    public void Toggle(long id)
    {
        Set(id, !IsSelected(id));
    }

    /// <summary>
    ///   Selects exactly the given items
    /// </summary>
    public void Replace(IEnumerable<long> ids)
    {
        var newIds = ids.ToHashSet();

        if (selectedIds.SetEquals(newIds))
            return;

        selectedIds.Clear();
        selectedIds.UnionWith(newIds);
        OnChanged?.Invoke();
    }

    public void SelectAll(IEnumerable<MediaItem> items)
    {
        Replace(selectedIds.Concat(items.Select(i => i.Id)).ToList());
    }

    public void Clear()
    {
        Replace([]);
    }

    /// <summary>
    ///   Unselects items that no longer exist. Call this after items are loaded again.
    /// </summary>
    public void RemoveMissing(IEnumerable<MediaItem> items)
    {
        Replace(items.Select(i => i.Id).Where(selectedIds.Contains).ToList());
    }

    /// <summary>
    ///   Handles clicking an item: toggles it, and with Shift held down also selects the items between it and an already
    ///   selected one
    /// </summary>
    public void Click(IReadOnlyList<MediaItem> items, int index, bool shift, RangeSelectionMode mode)
    {
        var id = items[index].Id;

        if (!shift || IsSelected(id))
        {
            Toggle(id);
            return;
        }

        bool IsIndexSelected(int i) => selectedIds.Contains(items[i].Id);

        var (first, last) = mode == RangeSelectionMode.Backwards
            ? SelectionRangeUtils.GetBackwardsRange(items.Count, index, IsIndexSelected)
            : SelectionRangeUtils.GetBidirectionalRange(items.Count, index, IsIndexSelected);

        SelectAll(items.Skip(first).Take(last - first + 1).ToList());
    }
}
