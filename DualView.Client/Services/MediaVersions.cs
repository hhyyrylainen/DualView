using DualView.Client.Models;
using DualView.Shared.Services;

namespace DualView.Client.Services;

/// <summary>
///   Browsers don't load an image again when its address stays the same. This gives a version number to add to the
///   addresses, which changes when the media is updated on the server.
/// </summary>
public sealed class MediaVersions : IDisposable
{
    private const int CoverUpdateDelayMilliseconds = 1000;

    private readonly ISignalRService signalR;
    private readonly Dictionary<string, int> versions = new();

    /// <summary>
    ///   Updates may have been missed while disconnected so then everything gets a new version
    /// </summary>
    private int generalVersion;

    /// <summary>
    ///   Changes when the cover image of any collection may look different, as it isn't known which media are covers
    /// </summary>
    private int coverVersion;

    private bool coverUpdateScheduled;
    private bool disposed;

    public MediaVersions(ISignalRService signalR)
    {
        this.signalR = signalR;
        signalR.OnMediaUpdated += OnMediaUpdated;
        signalR.OnCollectionContentsUpdated += OnCollectionChanged;

        // The order of items may have changed
        signalR.OnCollectionUpdated += OnCollectionChanged;
        signalR.OnConnectionRestored += OnConnectionRestored;
    }

    public event Action? OnChanged;

    public string? GetThumbnailUrl(MediaItem item)
    {
        return AddVersion(item, item.ThumbnailUrl);
    }

    public string? GetContentUrl(MediaItem item)
    {
        return AddVersion(item, item.ContentUrl);
    }

    public void Dispose()
    {
        disposed = true;
        signalR.OnMediaUpdated -= OnMediaUpdated;
        signalR.OnCollectionContentsUpdated -= OnCollectionChanged;
        signalR.OnCollectionUpdated -= OnCollectionChanged;
        signalR.OnConnectionRestored -= OnConnectionRestored;
    }

    private static string GetKey(MediaItemType type, long id)
    {
        return $"{type}-{id}";
    }

    private string? AddVersion(MediaItem item, string? url)
    {
        // Scans and local files never change
        if (url == null || item.Type is not (MediaItemType.Media or MediaItemType.Collection))
            return url;

        var version = generalVersion + versions.GetValueOrDefault(item.Key);

        if (item.Type == MediaItemType.Collection)
            version += coverVersion;

        return version == 0 ? url : $"{url}?v={version}";
    }

    private void OnMediaUpdated(long id)
    {
        IncreaseVersion(MediaItemType.Media, id);
        _ = UpdateCoversAsync();
    }

    /// <summary>
    ///   Waits for a moment, as an action for multiple media sends an update for each of them
    /// </summary>
    private async Task UpdateCoversAsync()
    {
        if (coverUpdateScheduled)
            return;

        coverUpdateScheduled = true;
        await Task.Delay(CoverUpdateDelayMilliseconds);
        coverUpdateScheduled = false;

        if (disposed)
            return;

        ++coverVersion;
        OnChanged?.Invoke();
    }

    private void OnCollectionChanged(long id)
    {
        IncreaseVersion(MediaItemType.Collection, id);
    }

    private void IncreaseVersion(MediaItemType type, long id)
    {
        var key = GetKey(type, id);
        versions[key] = versions.GetValueOrDefault(key) + 1;
        OnChanged?.Invoke();
    }

    private void OnConnectionRestored()
    {
        ++generalVersion;
        OnChanged?.Invoke();
    }
}
