using Backend.Services;

namespace DualView.Server.Services;

public sealed class ViewTracker : BackgroundService, IViewTracker
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMinutes(1);
    private const int CollectionFlushIntervalInTicks = 3;

    private readonly IServiceScopeFactory scopeFactory;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<ViewTracker> logger;
    private readonly Lock pendingLock = new();

    private Dictionary<long, DateTime> pendingMediaViews = new();
    private Dictionary<long, DateTime> pendingCollectionViews = new();

    public ViewTracker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<ViewTracker> logger)
    {
        this.scopeFactory = scopeFactory;
        this.timeProvider = timeProvider;
        this.logger = logger;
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

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (!cancellationToken.IsCancellationRequested)
            await FlushAsync(true, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FlushInterval, timeProvider);
        var ticksSinceCollectionFlush = 0;

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var flushCollections = ++ticksSinceCollectionFlush == CollectionFlushIntervalInTicks;
            if (flushCollections)
                ticksSinceCollectionFlush = 0;

            await FlushAsync(flushCollections, stoppingToken);
        }
    }

    private async Task FlushAsync(bool flushCollections, CancellationToken cancellationToken)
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
