using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;

namespace DualView.Client.Models;

public enum MediaItemType
{
    Folder,
    Collection,
    Media,

    /// <summary>
    ///   Found by the scanner, not imported yet
    /// </summary>
    ScannedMedia,

    /// <summary>
    ///   A file the user has chosen in the browser
    /// </summary>
    LocalFile,
}

/// <summary>
///   Something that can be shown in a grid or the viewer. Immutable, so create a new one when something changes.
/// </summary>
/// <param name="Type">Type of the item. IDs are only unique within a type.</param>
/// <param name="Id">ID on the server. For local files this is any number that is unique on the page.</param>
/// <param name="Name">Name to show</param>
/// <param name="MediaType">Format of the file, null if not known (or this is a folder or a collection)</param>
/// <param name="ThumbnailUrl">Address of the thumbnail, null for folders</param>
/// <param name="ContentUrl">Address of the full size version, null if this isn't a single image or a video</param>
/// <param name="TagsText">Tags of scanned media. For normal media tags need to be loaded separately.</param>
public sealed record MediaItem(MediaItemType Type, long Id, string Name, MediaType? MediaType = null,
    string? ThumbnailUrl = null, string? ContentUrl = null, string? TagsText = null)
{
    /// <summary>
    ///   Unique between all types, used in the page
    /// </summary>
    public string Key => $"{Type}-{Id}";

    public bool IsVideo => MediaType is { } type && !type.IsImage();

    public static MediaItem From(ConfiguredMediaInfo info)
    {
        if (info.IsFolder)
            return new MediaItem(MediaItemType.Folder, info.Id, info.Name);

        if (info.IsCollection)
        {
            return new MediaItem(MediaItemType.Collection, info.Id, info.Name,
                ThumbnailUrl: $"api/v1/Collection/{info.Id}/thumbnail");
        }

        return FromMedia(info.Id, info.Name, info.MediaType);
    }

    public static MediaItem From(MediaFolderInfo folder)
    {
        return new MediaItem(MediaItemType.Folder, folder.Id, folder.Name);
    }

    public static MediaItem From(CollectionDTO collection)
    {
        return new MediaItem(MediaItemType.Collection, collection.Id, collection.Name,
            ThumbnailUrl: $"api/v1/Collection/{collection.Id}/thumbnail");
    }

    public static MediaItem From(MediaFileDTO media)
    {
        return FromMedia(media.Id, media.OriginalFileName, media.MediaType);
    }

    public static MediaItem FromScan(long scannedCollectionId, ScannedMediaDTO media)
    {
        var baseUrl = $"api/v1/ScannedCollection/{scannedCollectionId}";
        return new MediaItem(MediaItemType.ScannedMedia, media.Id, media.Name,
            media.MediaType ?? GuessType(media.DownloadUrl), $"{baseUrl}/thumbnail/{media.Id}",
            $"{baseUrl}/content/{media.Id}", string.Join(", ", media.Tags));
    }

    /// <param name="id">Unique ID on the page</param>
    /// <param name="name">Name of the file</param>
    /// <param name="type">Format of the file</param>
    /// <param name="objectUrl">Address created with URL.createObjectURL in JavaScript</param>
    public static MediaItem FromLocalFile(long id, string name, MediaType type, string objectUrl)
    {
        return new MediaItem(MediaItemType.LocalFile, id, name, type, objectUrl, objectUrl);
    }

    private static MediaItem FromMedia(long id, string name, MediaType type)
    {
        return new MediaItem(MediaItemType.Media, id, name, type, $"api/v1/MediaContent/{id}/thumbnail",
            $"api/v1/MediaContent/{id}/content");
    }

    private static MediaType? GuessType(string url)
    {
        // Addresses often have extra parameters after the file name
        var path = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath : url;

        try
        {
            return MediaTypeExtensions.TypeFromExtension(Path.GetExtension(path).ToLowerInvariant());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
