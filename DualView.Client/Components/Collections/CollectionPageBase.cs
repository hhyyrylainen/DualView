using System.Text.Json;
using DualView.Client.Models;
using DualView.Shared.Models.DTO;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace DualView.Client.Components.Collections;

/// <summary>
///   Common parts of the pages that show the images of one collection in an order that the user can change
/// </summary>
public abstract class CollectionPageBase : LiveComponentBase
{
    private const int RefreshDelayMilliseconds = 200;
    private const int MaxDeletedCollections = 1000;

    /// <summary>
    ///   Includes images that aren't shown anymore, as those may be restored
    /// </summary>
    private readonly HashSet<long> knownMediaIds = new();

    private bool refreshScheduled;

    [Parameter]
    public long CollectionId { get; set; }

    /// <summary>
    ///   Incremented on each load to be able to ignore results that arrive after something newer was already requested
    /// </summary>
    protected int LoadVersion { get; set; }

    protected override void Subscribe()
    {
        SignalR.OnCollectionUpdated += OnCollectionChanged;
        SignalR.OnCollectionContentsUpdated += OnCollectionChanged;
        SignalR.OnMediaUpdated += OnMediaUpdated;
    }

    protected override void Unsubscribe()
    {
        SignalR.OnCollectionUpdated -= OnCollectionChanged;
        SignalR.OnCollectionContentsUpdated -= OnCollectionChanged;
        SignalR.OnMediaUpdated -= OnMediaUpdated;
    }

    /// <summary>
    ///   Gets a collection even if it is deleted, or null if it doesn't exist
    /// </summary>
    protected async Task<CollectionDTO?> FindCollectionAsync(long id)
    {
        try
        {
            if (await Database.GetCollectionAsync(id) is { } collection)
                return collection;
        }
        catch (JsonException)
        {
            // The server responds with an empty body when there is no such collection
        }

        return (await Database.GetDeletedCollectionsAsync(MaxDeletedCollections)).FirstOrDefault(c => c.Id == id);
    }

    /// <summary>
    ///   Needs to be called with all loaded items for updates to them to be noticed
    /// </summary>
    protected void ListenToUpdatesOf(IEnumerable<MediaItem> items)
    {
        knownMediaIds.UnionWith(items.Select(i => i.Id));
    }

    /// <summary>
    ///   Asks before leaving when there are unsaved changes. Opening and closing the viewer isn't leaving.
    /// </summary>
    /// <returns>False if the user wants to stay on this page</returns>
    protected async Task<bool> ConfirmLeavingAsync(LocationChangingContext context, bool hasUnsavedChanges)
    {
        if (!hasUnsavedChanges || GetAddressWithoutFragment(context.TargetLocation) ==
            GetAddressWithoutFragment(Navigation.Uri))
        {
            return true;
        }

        if (await ConfirmDiscardingOrderAsync())
            return true;

        context.PreventNavigation();
        return false;
    }

    protected async Task<bool> ConfirmDiscardingOrderAsync()
    {
        return await Dialogs.ShowConfirmation("Discard unsaved order?",
            "The new order of the images has not been saved. Discard it?", true) == true;
    }

    private string GetAddressWithoutFragment(string address)
    {
        return Navigation.ToAbsoluteUri(address).GetLeftPart(UriPartial.Query);
    }

    private void OnCollectionChanged(long id)
    {
        if (id == CollectionId)
            ScheduleRefresh();
    }

    private void OnMediaUpdated(long id)
    {
        if (knownMediaIds.Contains(id))
            ScheduleRefresh();
    }

    /// <summary>
    ///   Refreshes after a short delay, as an action for multiple images sends an update for each of them
    /// </summary>
    private void ScheduleRefresh()
    {
        if (refreshScheduled)
            return;

        refreshScheduled = true;
        RunInBackground("Failed to refresh", async () =>
        {
            await Task.Delay(RefreshDelayMilliseconds);
            refreshScheduled = false;

            if (!Disposed)
                await RefreshAsync();
        });
    }
}
