using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DualView.GUI.Models;

internal static class BulkObservableCollectionEvents
{
    public static readonly PropertyChangedEventArgs CountPropertyChanged = new(nameof(ObservableCollection<>.Count));
    public static readonly PropertyChangedEventArgs IndexerPropertyChanged = new("Item[]");
    public static readonly NotifyCollectionChangedEventArgs ResetCollectionChanged =
        new(NotifyCollectionChangedAction.Reset);
}

/// <summary>
///   ObservableCollection supporting single-notification batch mutations (add, replace, remove)
///   to avoid per-item layout thrashing on large collections.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items is IReadOnlyList<T> list)
        {
            if (list.Count == 0)
                return;

            if (list.Count == 1)
            {
                Add(list[0]);
                return;
            }

            CheckReentrancy();
            for (var i = 0; i < list.Count; ++i)
                Items.Add(list[i]);

            RaiseResetNotifications();
            return;
        }

        CheckReentrancy();
        var addedAny = false;
        foreach (var item in items)
        {
            Items.Add(item);
            addedAny = true;
        }

        if (addedAny)
            RaiseResetNotifications();
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);

        RaiseResetNotifications();
    }

    public int RemoveAll(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);

        if (Items.Count == 0)
            return 0;

        CheckReentrancy();
        int removed;
        if (Items is List<T> backingList)
        {
            removed = backingList.RemoveAll(match);
        }
        else
        {
            removed = 0;
            for (var i = Items.Count - 1; i >= 0; --i)
            {
                if (match(Items[i]))
                {
                    Items.RemoveAt(i);
                    ++removed;
                }
            }
        }

        if (removed > 0)
            RaiseResetNotifications();

        return removed;
    }

    private void RaiseResetNotifications()
    {
        OnPropertyChanged(BulkObservableCollectionEvents.CountPropertyChanged);
        OnPropertyChanged(BulkObservableCollectionEvents.IndexerPropertyChanged);
        OnCollectionChanged(BulkObservableCollectionEvents.ResetCollectionChanged);
    }
}
