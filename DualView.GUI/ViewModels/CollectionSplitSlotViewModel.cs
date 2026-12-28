using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DualView.GUI.Models;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Extensions.Logging;

namespace DualView.GUI.ViewModels;

/// <summary>
///   One displayed image in a <see cref="CollectionSplitColumnViewModel"/>. Can preload the images that are likely to
///   be shown next.
/// </summary>
public class CollectionSplitSlotViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    ///   Preloading starts only after staying on an image for this long to not load everything when browsing fast
    /// </summary>
    private static readonly TimeSpan PreloadDelay = TimeSpan.FromMilliseconds(50);

    private readonly ILogger? logger;
    private readonly IServiceProvider? serviceProvider;
    private readonly IVisualMediaSource.LoadType wantedLoadType;

    /// <summary>
    ///   Loaded (or still loading) images by media ID that are ready to be shown. Doesn't include the shown image.
    /// </summary>
    private readonly Dictionary<long, LoadedMedia> preloaded = new();

    private LoadedMedia? shown;
    private CancellationTokenSource? preloadCancellation;

    public CollectionSplitSlotViewModel()
    {
        // Design time
        Viewer = new MediaViewerViewModel { ShowName = false };
    }

    public CollectionSplitSlotViewModel(bool thumbnail, ILogger logger, IWindowService windowService,
        IServiceProvider serviceProvider)
    {
        this.logger = logger;
        this.serviceProvider = serviceProvider;
        wantedLoadType = thumbnail ? IVisualMediaSource.LoadType.Thumbnail : IVisualMediaSource.LoadType.FullSize;
        Viewer = new MediaViewerViewModel(logger, windowService)
        {
            ShowName = false,
            ShowingThumbnail = thumbnail,
            AllowPanning = !thumbnail,
        };
    }

    public MediaViewerViewModel Viewer { get; }

    /// <summary>
    ///   Name of the collection the image has been moved to, if it is no longer in the column it is displayed in
    /// </summary>
    public string? MovedTo
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(IsMoved));
        }
    }

    public bool IsMoved => MovedTo != null;

    /// <summary>
    ///   Changes the shown image
    /// </summary>
    /// <param name="media">Image to show or null to show nothing</param>
    /// <param name="movedTo">Value for <see cref="MovedTo"/></param>
    /// <param name="neighbours">Images to preload. Other preloaded images are released.</param>
    public void Show(MediaFileDTO? media, string? movedTo = null, IReadOnlyList<MediaFileDTO>? neighbours = null)
    {
        MovedTo = movedTo;

        if (shown?.Media.Id == media?.Id)
            return;

        CancelPendingPreload();

        LoadedMedia? next = null;
        if (media != null && !preloaded.Remove(media.Id, out next))
            next = CreateSource(media);

        var previous = shown;
        shown = next;

        // Clear first so that the previous image can't be mistaken for the new one while that is still loading.
        // Already loaded images replace the previous one right away, so clearing would just cause flickering.
        var released = Task.CompletedTask;
        if (next?.Source.LoadStatus != wantedLoadType)
            released = Viewer.ReplaceMediaKeepingPrevious(null);

        if (next != null)
            released = Task.WhenAll(released, Viewer.ReplaceMediaKeepingPrevious(next.Source));

        // The previous image is often a neighbour of the new one, so it is kept for browsing back
        if (previous != null)
        {
            previous.InUse = Task.WhenAll(previous.InUse, released);
            preloaded[previous.Media.Id] = previous;
        }

        // Videos are not kept in memory as they can be very large
        var wanted = (neighbours ?? []).Where(m => m.MediaType.IsImage()).ToList();
        foreach (var unwanted in preloaded.Values.Where(p => wanted.All(m => m.Id != p.Media.Id)).ToList())
        {
            preloaded.Remove(unwanted.Media.Id);
            _ = DisposeWhenUnusedAsync(unwanted);
        }

        if (wanted.Count > 0)
        {
            preloadCancellation = new CancellationTokenSource();
            _ = PreloadAsync(wanted, preloadCancellation.Token);
        }
    }

    public void Dispose()
    {
        // This also releases all of the loaded images
        Show(null);
        Viewer.Dispose();
    }

    private void CancelPendingPreload()
    {
        preloadCancellation?.Cancel();
        preloadCancellation?.Dispose();
        preloadCancellation = null;
    }

    private LoadedMedia CreateSource(MediaFileDTO media)
    {
        return new LoadedMedia(media, new ServerMediaSource(new ConfiguredMediaInfo(media), serviceProvider!));
    }

    private async Task PreloadAsync(List<MediaFileDTO> wanted, CancellationToken token)
    {
        try
        {
            await Task.Delay(PreloadDelay, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Cancellation happens on the UI thread, which this is also on, but it can happen after the delay completed
        if (token.IsCancellationRequested)
            return;

        foreach (var media in wanted)
        {
            if (!preloaded.TryGetValue(media.Id, out var entry))
            {
                entry = CreateSource(media);
                preloaded[media.Id] = entry;
            }

            if (entry.Source.LoadStatus != wantedLoadType)
                entry.InUse = Task.WhenAll(entry.InUse, Task.Run(() => LoadAsync(entry.Source)));
        }
    }

    private async Task LoadAsync(ServerMediaSource source)
    {
        try
        {
            if (wantedLoadType == IVisualMediaSource.LoadType.Thumbnail)
            {
                await source.RequestLoadThumbnail();
            }
            else
            {
                await source.RequestLoadFull();
            }
        }
        catch (Exception e)
        {
            // The viewer tries to load this again if this is shown
            logger?.LogWarning(e, "Failed to preload media {MediaId}", source.ServerId);
        }
    }

    private async Task DisposeWhenUnusedAsync(LoadedMedia media)
    {
        try
        {
            // Disposing can block, so it is kept off the UI thread
            await media.InUse.ConfigureAwait(false);
            await Task.Run(media.Source.Dispose).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to dispose media that is no longer shown");
        }
    }

    private sealed class LoadedMedia(MediaFileDTO media, ServerMediaSource source)
    {
        public MediaFileDTO Media { get; } = media;
        public ServerMediaSource Source { get; } = source;

        /// <summary>
        ///   Completes when nothing is loading the source anymore and it is safe to dispose. Never fails.
        /// </summary>
        public Task InUse { get; set; } = Task.CompletedTask;
    }
}
