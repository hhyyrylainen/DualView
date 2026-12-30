using System.Collections.ObjectModel;

namespace DualView.Shared.Utils;

/// <summary>
///   Calculations for changing the order of items in lists the user can reorder
/// </summary>
public static class ListOrderUtils
{
    /// <summary>
    ///   Moves items to a new position. The moved items keep their relative order.
    /// </summary>
    /// <param name="items">Items in their current order</param>
    /// <param name="isMoved">Returns true for the items to move</param>
    /// <param name="targetIndex">Index in the current order that the moved items are inserted in front of</param>
    /// <returns>The items in their new order</returns>
    public static List<T> MoveItems<T>(IReadOnlyList<T> items, Func<T, bool> isMoved, int targetIndex)
    {
        targetIndex = Math.Clamp(targetIndex, 0, items.Count);

        var moved = new List<T>();
        var result = new List<T>(items.Count);
        var insertIndex = 0;

        for (var index = 0; index < items.Count; ++index)
        {
            if (index == targetIndex)
                insertIndex = result.Count;

            if (isMoved(items[index]))
            {
                moved.Add(items[index]);
            }
            else
            {
                result.Add(items[index]);
            }
        }

        if (targetIndex == items.Count)
            insertIndex = result.Count;

        result.InsertRange(insertIndex, moved);
        return result;
    }

    /// <summary>
    ///   Reverses all items, or if some are selected only the selected ones within the places the selected items have
    /// </summary>
    /// <returns>The items in their new order</returns>
    public static List<T> ReverseItems<T>(IReadOnlyList<T> items, Func<T, bool> isSelected)
    {
        var result = items.ToList();
        var selectedIndices = new List<int>();

        for (var index = 0; index < items.Count; ++index)
        {
            if (isSelected(items[index]))
                selectedIndices.Add(index);
        }

        if (selectedIndices.Count == 0)
        {
            result.Reverse();
            return result;
        }

        for (var index = 0; index < selectedIndices.Count; ++index)
            result[selectedIndices[index]] = items[selectedIndices[selectedIndices.Count - 1 - index]];

        return result;
    }

    /// <summary>
    ///   Changes an observable collection to have the wanted order with only move operations
    /// </summary>
    /// <param name="collection">Collection to modify</param>
    /// <param name="desiredOrder">
    ///   The items in the wanted order. Ones that aren't in the collection anymore are skipped, and items of the
    ///   collection that are missing from this end up last.
    /// </param>
    public static void ApplyOrder<T>(ObservableCollection<T> collection, IReadOnlyList<T> desiredOrder)
    {
        var nextIndex = 0;

        foreach (var item in desiredOrder)
        {
            var currentIndex = collection.IndexOf(item);
            if (currentIndex < 0)
                continue;

            if (currentIndex != nextIndex)
                collection.Move(currentIndex, nextIndex);

            ++nextIndex;
        }
    }
}
