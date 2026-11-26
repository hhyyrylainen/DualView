using Backend.Services;
using DualView.Shared.Services;

namespace DualView.Server.Services;

public sealed class ViewTracker : IViewTracker
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(1);
    private const int CollectionFlushIntervalInRuns = 3;

    private readonly IServiceScopeFactory scopeFactory;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<ViewTracker> logger;
    private readonly Lock pendingLock = new();
    private readonly SemaphoreSlim flushLock = new(1, 1);

    private Dictionary<long, DateTime> pendingMediaViews = new();
    private Dictionary<long, DateTime> pendingCollectionViews = new();
    private int runsSinceCollectionFlush;

    public ViewTracker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<ViewTracker> logger,
        IBackgroundJobs backgroundJobs)
    {
        this.scopeFactory = scopeFactory;
        this.timeProvider = timeProvider;
        this.logger = logger;

        backgroundJobs.Schedule(FlushScheduledViewsAsync, FlushInterval, FlushInterval);
    }

    public void TrackMediaView(long mediaId)
    {
        var viewedAt = timeProvider.GetUtcNow().UtcDateTime;
        lock (pendingLock)
            KeepLatestView(pendingMediaViews, mediaId, viewedAt);
    }

    public void TrackCollectionView(long collectionId)
    {
        var viewedAt = timeProvider.GetUtcNow().UtcDateTime;
        lock (pendingLock)
            KeepLatestView(pendingCollectionViews, collectionId, viewedAt);
    }

    internal Task FlushPendingViewsAsync(CancellationToken cancellationToken)
    {
        return FlushAsync(true, cancellationToken);
    }

    private Task FlushScheduledViewsAsync(CancellationToken cancellationToken)
    {
        var flushCollections = ++runsSinceCollectionFlush == CollectionFlushIntervalInRuns;
        if (flushCollections)
            runsSinceCollectionFlush = 0;

        return FlushAsync(flushCollections, cancellationToken);
    }

    private async Task FlushAsync(bool flushCollections, CancellationToken cancellationToken)
    {
        await flushLock.WaitAsync(cancellationToken);
        try
        {
            await SavePendingViewsAsync(flushCollections, cancellationToken);
        }
        finally
        {
            flushLock.Release();
        }
    }

    private async Task SavePendingViewsAsync(bool flushCollections, CancellationToken cancellationToken)
    {
        Dictionary<long, DateTime> mediaViews;
        Dictionary<long, DateTime> collectionViews = new();
        lock (pendingLock)
        {
            mediaViews = pendingMediaViews;
            pendingMediaViews = new();
            if (flushCollections)
            {
                collectionViews = pendingCollectionViews;
                pendingCollectionViews = new();
            }
        }

        if (mediaViews.Count == 0 && collectionViews.Count == 0)
            return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var databaseService = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
            await databaseService.SaveViewTimestampsAsync(mediaViews, collectionViews, cancellationToken);
        }
        catch (Exception e)
        {
            lock (pendingLock)
            {
                foreach (var (id, viewedAt) in mediaViews)
                    KeepLatestView(pendingMediaViews, id, viewedAt);

                foreach (var (id, viewedAt) in collectionViews)
                    KeepLatestView(pendingCollectionViews, id, viewedAt);
            }

            if (e is OperationCanceledException && cancellationToken.IsCancellationRequested)
                throw;

            logger.LogWarning(e, "Failed to save view timestamps");
        }
    }

    private static void KeepLatestView(Dictionary<long, DateTime> views, long id, DateTime viewedAt)
    {
        if (!views.TryGetValue(id, out var previousView) || viewedAt > previousView)
            views[id] = viewedAt;
    }
}
