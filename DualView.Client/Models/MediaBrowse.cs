using DualView.Shared.Services;

namespace DualView.Client.Models;

/// <summary>
///   Allows the viewer to move to other items
/// </summary>
public interface IMediaBrowse
{
    /// <summary>
    ///   Selection that can be changed while viewing, null if selecting isn't possible
    /// </summary>
    public GridSelection? Selection => null;

    /// <summary>
    ///   Gets the number of items, and the index of an item if it is still included
    /// </summary>
    public Task<(int Count, int? Index)> GetBrowseInfoAsync(long? mediaId);

    public Task<MediaItem?> GetMediaAsync(int index);
}

/// <summary>
///   Browses the images of a collection on the server
/// </summary>
public sealed class CollectionBrowse(long collectionId, IClientDatabaseService database) : IMediaBrowse
{
    public long CollectionId => collectionId;

    public async Task<(int Count, int? Index)> GetBrowseInfoAsync(long? mediaId)
    {
        var info = await database.GetCollectionBrowseInfoAsync(collectionId, mediaId);
        return (info.Count, info.Index);
    }

    public async Task<MediaItem?> GetMediaAsync(int index)
    {
        var media = await database.GetCollectionMediaAtIndexAsync(collectionId, index);
        return media == null ? null : MediaItem.From(media);
    }
}

/// <summary>
///   Browses items that are already loaded on the page
/// </summary>
/// <param name="getItems">Gets the current items. This is a function as the items may change while viewing.</param>
/// <param name="selection">Selection of the items if they can be selected</param>
public sealed class ListBrowse(Func<IReadOnlyList<MediaItem>> getItems, GridSelection? selection = null)
    : IMediaBrowse
{
    public GridSelection? Selection => selection;

    public Task<(int Count, int? Index)> GetBrowseInfoAsync(long? mediaId)
    {
        var items = getItems();

        for (var i = 0; i < items.Count; ++i)
        {
            if (items[i].Id == mediaId)
                return Task.FromResult<(int, int?)>((items.Count, i));
        }

        return Task.FromResult<(int, int?)>((items.Count, null));
    }

    public Task<MediaItem?> GetMediaAsync(int index)
    {
        var items = getItems();
        return Task.FromResult(index >= 0 && index < items.Count ? items[index] : null);
    }
}
