using System.Net;
using System.Threading.Channels;
using AsyncKeyedLock;
using Backend.Models;
using Backend.Plugins;
using DualView.Shared.Models;
using DualView.Shared.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Services;

/// <summary>
///   Coordinates remote scan enrichment and stores remote processing events.
/// </summary>
public sealed class RemoteScanService : IRemoteScanService, IRemoteDownloadProvider
{
    private const int MaximumStoredEvents = 1000;
    private const int MaximumScanAttempts = 5;

    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly ILogger<RemoteScanService> logger;
    private readonly IPluginRegistry pluginRegistry;
    private readonly IAppEvents appEvents;

    private readonly SemaphoreSlim eventLock = new(1, 1);
    private readonly List<RemoteScanEvent> events = new();

    private readonly HttpClient httpClient;

    /// <summary>
    ///   Used to limit concurrent scans of the same domain.
    /// </summary>
    private readonly AsyncKeyedLocker<string> domainScanLocks = new();

    private readonly SemaphoreSlim browserPageScanLock = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<string>> pendingBrowserPageScans = new();
    private readonly Lock pendingBrowserPageScansLock = new();

    private readonly Channel<ScanWorkItem> scanQueue = Channel.CreateUnbounded<ScanWorkItem>();

    private readonly Task scanWorkerTask;
    private readonly CancellationTokenSource shutdownCancellationSource = new();

    public RemoteScanService(IServiceScopeFactory serviceScopeFactory, ILogger<RemoteScanService> logger,
        IPluginRegistry pluginRegistry, IAppEvents appEvents)
    {
        this.serviceScopeFactory = serviceScopeFactory;
        this.logger = logger;
        this.pluginRegistry = pluginRegistry;
        this.appEvents = appEvents;
        appEvents.BrowserPageScanResponseReceived += CompleteBrowserPageScan;

        var httpHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            KeepAlivePingDelay = TimeSpan.FromMinutes(2),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
            KeepAlivePingTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            UseCookies = false,
        };

        // TODO: determine if this should also disable SSL checking like downloads
        // httpHandler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;

        httpClient = new HttpClient(httpHandler)
        {
            Timeout = TimeSpan.FromMinutes(1),
        };

        scanWorkerTask = Task.Run(ProcessScanQueueAsync);
    }

    public async Task<RemoteDownloadRequest> EnrichDownloadAsync(RemoteDownloadRequest request,
        CancellationToken cancellationToken)
    {
        var plugins = pluginRegistry.GetRemoteDownloadPlugins();
        bool enriched = false;

        foreach (var remoteDownloadPlugin in plugins)
        {
            var pluginSupport = await remoteDownloadPlugin.InspectWebsiteRequest(request, this, cancellationToken);

            if (pluginSupport == UrlInformation.Unknown)
                continue;

            var updatedRequest = await remoteDownloadPlugin.EnrichDownloadAsync(request, this, cancellationToken);

            if (pluginSupport == UrlInformation.ContentLink)
            {
                // This is a direct image link!
                var temporary = updatedRequest ?? request;

                // Stop scan attempts
                temporary.LinkUrl = "";
                temporary.PageUrl = "";

                return temporary;
            }

            if (updatedRequest != null)
            {
                request = updatedRequest;
                enriched = true;
                break;
            }
        }

        if (enriched)
        {
            using var scope = serviceScopeFactory.CreateScope();
            await RecordEventInternalAsync(new RemoteScanEvent
            {
                EventType = "download-enrichment-done",
                ImageUrl = request.ImageUrl,

                // TODO: split remote scan events into "internal" and user-readable ones, and set a duration after which
                // they get cleared
            }, cancellationToken);
        }

        return request;
    }

    public void OnShutdown()
    {
        scanQueue.Writer.TryComplete();
        shutdownCancellationSource.Cancel();
        scanWorkerTask.GetAwaiter().GetResult();
        appEvents.BrowserPageScanResponseReceived -= CompleteBrowserPageScan;
    }

    public async Task<UrlInformation> InspectUrlAsync(RemoteDownloadRequest request,
        CancellationToken cancellationToken)
    {
        var plugins = pluginRegistry.GetRemoteDownloadPlugins();

        foreach (var plugin in plugins)
        {
            var result = await plugin.InspectWebsiteRequest(request, this, cancellationToken);
            if (result != UrlInformation.Unknown)
            {
                // First plugin that knows it returns its info
                return result;
            }
        }

        // No plugin knows this, but we can check if the URL ends with a media extension, and if so, we can assume
        // it to be a direct download
        var parsed = new Uri(string.IsNullOrEmpty(request.HtmlUrl) ? request.ImageUrl : request.HtmlUrl);
        var extension = Path.GetExtension(Uri.UnescapeDataString(parsed.Segments.LastOrDefault() ?? ""));

        logger.LogInformation("Checking URL extension: {Extension}", extension);

        if (!string.IsNullOrEmpty(extension) && extension.StartsWith("."))
        {
            try
            {
                _ = MediaTypeExtensions.TypeFromExtension(extension);
                return UrlInformation.ContentLink;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Unsupported content extension: {Extension}", extension);
            }
        }

        logger.LogInformation("URL we can do nothing about: {Url}", request.HtmlUrl);
        return UrlInformation.Unknown;
    }

    public async Task<PageScanResult> ScanContentPage(RemoteDownloadRequest pageRequest, bool highPriority,
        CancellationToken cancellation)
    {
        var workItem = new ScanWorkItem(pageRequest, cancellation);
        await scanQueue.Writer.WriteAsync(workItem, cancellation);
        return await workItem.Completion.Task.WaitAsync(cancellation);
    }

    public string GetDomainForRequestScan(RemoteDownloadRequest request)
    {
        var target = request.HtmlUrl;
        if (string.IsNullOrEmpty(target))
            target = request.ImageUrl;

        return GetDomainForRequestScan(target);
    }

    public string GetDomainForRequestScan(string url)
    {
        return new Uri(url).Host;
    }

    public async Task RecordEventAsync(RemoteScanEvent scanEvent, CancellationToken cancellationToken)
    {
        await RecordEventInternalAsync(scanEvent, cancellationToken);
    }

    public async Task<string> DownloadHtmlAsync(RemoteDownloadRequest request, CancellationToken cancellationToken)
    {
        if (request.BrowserScannedHtml != null)
        {
            logger.LogDebug("Browser-scanned HTML found, using it");
            return request.BrowserScannedHtml;
        }

        using var scanLock =
            await domainScanLocks.LockAsync(GetDomainForRequestScan(request.HtmlUrl), cancellationToken);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, request.HtmlUrl);

        // Set impersonation headers if provided
        if (request.ImpersonationHeaders is { Count: > 0 })
        {
            new BrowserImpersonationHeaders(request.ImpersonationHeaders).ConfigureHttpRequest(httpRequest, true);
        }
        else
        {
            // Set a default user agent
            httpRequest.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (X11; Linux x86_64; rv:154.0) Gecko/20100101 Firefox/153.0");
        }

        if (!string.IsNullOrWhiteSpace(request.Referrer) && Uri.TryCreate(request.Referrer, UriKind.Absolute,
                out var referrer))
        {
            httpRequest.Headers.Referrer = referrer;
        }

        // Host should be automatic
        // httpRequest.Headers.Host = new Uri(request.HtmlUrl).Host;

        if (request.Cookies.Count > 0)
        {
            var cookieHeader = string.Join("; ", request.Cookies.Select(cookie =>
                $"{cookie.Key}={cookie.Value}"));
            httpRequest.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        }

        // Read full content as HTML pages are assumed to be quite small
        using var response = await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseContentRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    // TODO: add filter parameter for user readable or all, and whether to clear user-readable events or not. These features will allow implementing a GUI.
    public async Task<IReadOnlyList<RemoteScanEvent>> GetEventsAsync(CancellationToken cancellationToken)
    {
        await eventLock.WaitAsync(cancellationToken);
        try
        {
            return events.ToList();
        }
        finally
        {
            eventLock.Release();
        }
    }

    public async Task<int> AcknowledgeEventsAsync(string? mainUrl, string? referrerUrl,
        CancellationToken cancellationToken)
    {
        var acknowledgedCount = 0;

        await eventLock.WaitAsync(cancellationToken);
        try
        {
            foreach (var scanEvent in events)
            {
                if (scanEvent.Acknowledged || scanEvent.ImageUrl != mainUrl || scanEvent.ReferrerUrl != referrerUrl)
                    continue;

                scanEvent.Acknowledged = true;
                ++acknowledgedCount;
            }
        }
        finally
        {
            eventLock.Release();
        }

        if (acknowledgedCount > 0)
        {
            using var scope = serviceScopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IEntityUpdateNotifier>()
                .NotifyRemoteScanEventsAcknowledged(mainUrl, referrerUrl);
        }

        return acknowledgedCount;
    }

    public async Task ClearEventsAsync(CancellationToken cancellationToken)
    {
        await eventLock.WaitAsync(cancellationToken);
        try
        {
            events.Clear();
        }
        finally
        {
            eventLock.Release();
        }
    }

    private async Task RecordEventInternalAsync(RemoteScanEvent scanEvent, CancellationToken cancellationToken)
    {
        await eventLock.WaitAsync(cancellationToken);
        try
        {
            events.Add(scanEvent);
            if (events.Count > MaximumStoredEvents)
                events.RemoveRange(0, events.Count - MaximumStoredEvents);
            logger.LogInformation("Remote scan event {EventType} for {ImageUrl}: {Detail}",
                scanEvent.EventType, scanEvent.ImageUrl, scanEvent.Detail);
        }
        finally
        {
            eventLock.Release();
        }

        using var scope = serviceScopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IEntityUpdateNotifier>()
            .NotifyRemoteScanEvent(scanEvent);
    }

    private async Task ProcessScanQueueAsync()
    {
        while (await scanQueue.Reader.WaitToReadAsync())
        {
            while (scanQueue.Reader.TryRead(out var workItem))
            {
                try
                {
                    var result = await ScanContentPageWithRetryAsync(workItem.PageRequest, workItem.Cancellation);
                    workItem.Completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    workItem.Completion.TrySetException(ex);
                }

                if (shutdownCancellationSource.IsCancellationRequested)
                {
                    while (scanQueue.Reader.TryRead(out var queuedWorkItem))
                        queuedWorkItem.Completion.TrySetCanceled();

                    return;
                }
            }
        }
    }

    private async Task<PageScanResult> ScanContentPageWithRetryAsync(RemoteDownloadRequest pageRequest,
        CancellationToken cancellation)
    {
        for (var attempt = 1; attempt <= MaximumScanAttempts; ++attempt)
        {
            try
            {
                var plugins = pluginRegistry.GetRemoteDownloadPlugins();
                foreach (var plugin in plugins)
                {
                    var result = await plugin.InspectWebsiteRequest(pageRequest, this, cancellation);
                    if ((result & (UrlInformation.Gallery | UrlInformation.GalleryPageContent)) != 0)
                    {
                        if (plugin.RequiresJavaScriptForScanning && pageRequest.BrowserScannedHtml == null)
                        {
                            logger.LogInformation("Requesting browser scanned HTML for {Url}", pageRequest.HtmlUrl);
                            pageRequest.BrowserScannedHtml = await RequestBrowserPageHtmlAsync(pageRequest,
                                cancellation);
                        }

                        var scanResult = await plugin.ScanPageAsync(pageRequest, this, cancellation);
                        if (scanResult.Subpages.Count == 0 && scanResult.Content.Count == 0)
                            throw new InvalidOperationException("Page scan returned no subpages or content");
                        return scanResult;
                    }
                }

                throw new InvalidOperationException("No plugin found that accepted the scan request");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (UnsupportedPageContentException ex)
            {
                // Retrying won't help with content that can't be downloaded
                await RecordEventAsync(new RemoteScanEvent
                {
                    EventType = "scan-failed",
                    ImageUrl = pageRequest.HtmlUrl,
                    ReferrerUrl = pageRequest.Referrer,
                    Detail = ex.Message,
                    Attempt = attempt,
                }, cancellation);
                throw;
            }
            // Use normal retry logic, in case a browser scan fails, but it might still be able to handle a later request
            /*catch (BrowserPageScanException ex)
            {
                await RecordEventAsync(new RemoteScanEvent
                {
                    EventType = "scan-failed",
                    ImageUrl = pageRequest.HtmlUrl,
                    ReferrerUrl = pageRequest.Referrer,
                    Detail = ex.Message,
                    Attempt = attempt,
                }, cancellation);
                throw;
            }*/
            catch (Exception ex)
            {
                // Retry browser scan entirely
                if(pageRequest.BrowserScannedHtml != null)
                    pageRequest.BrowserScannedHtml = null;

                await RecordEventAsync(new RemoteScanEvent
                {
                    EventType = attempt == MaximumScanAttempts ? "scan-failed" : "scan-retry",
                    ImageUrl = pageRequest.HtmlUrl,
                    ReferrerUrl = pageRequest.Referrer,
                    Detail = ex.Message,
                    Attempt = attempt,
                }, cancellation);

                if (attempt == MaximumScanAttempts)
                    throw;

                // The final attempt is deliberately delayed much longer to give rate-limited sites time to recover.
                await Task.Delay(
                    attempt == MaximumScanAttempts - 1 ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(3),
                    cancellation);
            }
        }

        throw new InvalidOperationException("Scan retry loop ended unexpectedly");
    }

    private async Task<string> RequestBrowserPageHtmlAsync(RemoteDownloadRequest pageRequest,
        CancellationToken cancellationToken)
    {
        await browserPageScanLock.WaitAsync(cancellationToken);
        var scanId = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (pendingBrowserPageScansLock)
        {
            pendingBrowserPageScans.Add(scanId, completion);
        }

        try
        {
            appEvents.NotifyBrowserPageScanRequested(new BrowserPageScanRequest(scanId, pageRequest.HtmlUrl));
            try
            {
                return await completion.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
            }
            catch (TimeoutException ex)
            {
                throw new BrowserPageScanException("No browser returned rendered page HTML within 45 seconds", ex);
            }
        }
        finally
        {
            lock (pendingBrowserPageScansLock)
            {
                pendingBrowserPageScans.Remove(scanId);
            }

            browserPageScanLock.Release();
        }
    }

    private void CompleteBrowserPageScan(BrowserPageScanResponse response)
    {
        TaskCompletionSource<string>? completion;
        lock (pendingBrowserPageScansLock)
        {
            pendingBrowserPageScans.TryGetValue(response.ScanId, out completion);
        }

        if (completion == null)
            return;

        if (!string.IsNullOrEmpty(response.Error))
        {
            completion.TrySetException(new BrowserPageScanException(response.Error));
            return;
        }

        if (response.Html == null)
        {
            completion.TrySetException(new BrowserPageScanException("The browser returned no page HTML"));
            return;
        }

        completion.TrySetResult(response.Html);
    }

    private sealed class BrowserPageScanException : Exception
    {
        public BrowserPageScanException(string message, Exception? innerException = null) : base(message,
            innerException)
        {
        }
    }

    private sealed class ScanWorkItem
    {
        public RemoteDownloadRequest PageRequest { get; }
        public CancellationToken Cancellation { get; }

        public TaskCompletionSource<PageScanResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ScanWorkItem(RemoteDownloadRequest pageRequest, CancellationToken cancellation)
        {
            PageRequest = pageRequest;
            Cancellation = cancellation;
        }
    }
}
