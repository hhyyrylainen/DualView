using DualView.Client.Models;

namespace DualView.Client.Components.Collections;

public static class ItemOrder
{
    /// <summary>
    ///   Updates items while keeping the order the user has given them
    /// </summary>
    /// <param name="current">Items in the order made by the user</param>
    /// <param name="updated">The current items on the server in their original order</param>
    /// <returns>
    ///   Exactly the updated items. Ones that aren't in the current items are placed after the item they are after on
    ///   the server.
    /// </returns>
    public static List<MediaItem> Merge(IReadOnlyList<MediaItem> current, IReadOnlyList<MediaItem> updated)
    {
        var updatedById = updated.ToDictionary(i => i.Id);
        var result = current.Where(i => updatedById.ContainsKey(i.Id)).Select(i => updatedById[i.Id]).ToList();
        var existingIds = result.Select(i => i.Id).ToHashSet();

        for (var index = 0; index < updated.Count; ++index)
        {
            if (existingIds.Contains(updated[index].Id))
                continue;

            var insertIndex = index == 0 ? 0 : result.IndexOf(updated[index - 1]) + 1;
            result.Insert(insertIndex, updated[index]);
        }

        return result;
    }

    public static bool HasSameOrder(IEnumerable<MediaItem> first, IEnumerable<MediaItem> second)
    {
        return first.Select(i => i.Id).SequenceEqual(second.Select(i => i.Id));
    }
}
