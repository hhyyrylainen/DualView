namespace DualView.Shared.Utils;

/// <summary>
///   Calculates which items a click with Shift held down selects
/// </summary>
public static class SelectionRangeUtils
{
    /// <summary>
    ///   Finds the range to select by only looking backwards from the clicked item. If nothing before the clicked item
    ///   is selected, the range starts from the first item. Used by collections and uploads.
    /// </summary>
    /// <param name="count">Total number of items</param>
    /// <param name="clickedIndex">Index of the clicked item</param>
    /// <param name="isSelected">Returns true if the item at the index is selected</param>
    /// <returns>First and last index of the range to select (inclusive)</returns>
    public static (int First, int Last) GetBackwardsRange(int count, int clickedIndex, Func<int, bool> isSelected)
    {
        CheckIndex(count, clickedIndex);
        return (FindSelectedBefore(clickedIndex, isSelected) + 1, clickedIndex);
    }

    /// <summary>
    ///   Finds the range to select by looking backwards from the clicked item, and if nothing is selected there, then
    ///   forwards. If nothing else is selected at all, the range starts from the first item. Used by import sections
    ///   and scans.
    /// </summary>
    /// <inheritdoc cref="GetBackwardsRange"/>
    public static (int First, int Last) GetBidirectionalRange(int count, int clickedIndex, Func<int, bool> isSelected)
    {
        CheckIndex(count, clickedIndex);
        var previous = FindSelectedBefore(clickedIndex, isSelected);

        if (previous >= 0)
            return (previous + 1, clickedIndex);

        for (var index = clickedIndex + 1; index < count; ++index)
        {
            if (isSelected(index))
                return (clickedIndex, index);
        }

        return (0, clickedIndex);
    }

    private static int FindSelectedBefore(int startIndex, Func<int, bool> isSelected)
    {
        var index = startIndex - 1;
        while (index >= 0 && !isSelected(index))
            --index;

        return index;
    }

    private static void CheckIndex(int count, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, count);
    }
}
