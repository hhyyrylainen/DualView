using System.Text.RegularExpressions;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Backend.Models;
using DualView.Shared.Models;
using DualView.Shared.Models.Enums;
using DualView.Shared.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Plugins.Core;

/// <summary>
///   Handles downloading from Reddit (either a subreddit, or a single post).
/// </summary>
public class RedditDownloader : IRemoteDownloadPlugin
{
    private Regex SubredditPageRegex { get; } = new(
        @"https:\/\/www\.reddit\.com\/r\/(\w+)\/(?!comments)\w+\/$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex ContentPageRegex { get; } = new(
        @"https:\/\/www\.reddit\.com\/r\/(\w+)\/comments\/(\w+)\/.+\/.*", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex RedditHostedImageRegex { get; } = new(
        @"https:\/\/i\.redd\.it\/.+\.\w+", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex SmallPreviewRegex { get; } = new(
        @".*preview\.redd\.it\/.*", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private readonly ILogger logger;

    public RedditDownloader(IServiceProvider serviceProvider)
    {
        logger = serviceProvider.GetRequiredService<ILogger<RedditDownloader>>();
    }

    public string Name => "Reddit";

    public string Version => "0.1.0";

    public Task OnStart(IPluginRegistry registry)
    {
        return Task.CompletedTask;
    }

    public Task OnStop()
    {
        return Task.CompletedTask;
    }

    public Task<UrlInformation> InspectWebsiteRequest(RemoteDownloadRequest request,
        IRemoteDownloadProvider downloadProvider,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(request.ImageUrl))
        {
            // Full size image hosted directly on reddit
            if (RedditHostedImageRegex.IsMatch(request.ImageUrl))
                return Task.FromResult(UrlInformation.ContentLink);

            // Detect small size images
            // TODO: do we want to allow these through in some cases?
            if (SmallPreviewRegex.IsMatch(request.ImageUrl))
                return Task.FromResult(UrlInformation.Unknown);

            var imageUrl = new Uri(request.ImageUrl);

            // If ends with a content extension, it is a content thing (reddit can link to anything)
            var extension = Path.GetExtension(imageUrl.LocalPath);
            if (!string.IsNullOrEmpty(extension))
            {
                try
                {
                    _ = MediaTypeExtensions.TypeFromExtension(extension);
                    return Task.FromResult(UrlInformation.ContentLink);
                }
                catch (Exception)
                {
                    // Not an extension
                }
            }
        }

        var htmlUrl = request.HtmlUrl;
        if (!string.IsNullOrEmpty(htmlUrl))
        {
            if (ContentPageRegex.IsMatch(htmlUrl))
                return Task.FromResult(UrlInformation.ContentPage);

            if (SubredditPageRegex.IsMatch(htmlUrl))
                return Task.FromResult(UrlInformation.GalleryPage);
        }

        return Task.FromResult(UrlInformation.Unknown);
    }

    public string ConvertToCanonicalUrl(string url)
    {
        // TODO: removing utm and other unnecessary parameters
        return url;
    }

    public Task<RemoteDownloadRequest?> EnrichDownloadAsync(RemoteDownloadRequest request,
        IRemoteDownloadProvider downloadProvider,
        CancellationToken cancellationToken)
    {
        // Reddit has no tags
        return Task.FromResult<RemoteDownloadRequest?>(null);
    }

    public async Task<PageScanResult> ScanPageAsync(RemoteDownloadRequest request,
        IRemoteDownloadProvider downloadProvider,
        CancellationToken cancellationToken)
    {
        // Determine if it is a content page or something else
        var type = await InspectWebsiteRequest(request, downloadProvider, cancellationToken);

        var content = await downloadProvider.DownloadHtmlAsync(request, cancellationToken);

        var context = BrowsingContext.New(Configuration.Default);
        var document =
            await context.OpenAsync(r => r.Content(content).Address(request.HtmlUrl), cancel: cancellationToken);

        switch (type)
        {
            case UrlInformation.GalleryPage or UrlInformation.Gallery:
            {
                var result = new PageScanResult();
                int contentPages = 0;

                foreach (var contentLink in GetRedditContentLinkElements(document))
                {
                    var canonical = ConvertToCanonicalUrl(contentLink.Href);

                    // Skip duplicate links as reddit likes to have 2 links to the same thing
                    if (result.Subpages.Any(s => s.CanonicalUrl == canonical))
                        continue;

                    result.Subpages.Add(new RemoteDownloadRequest
                    {
                        Referrer = request.HtmlUrl,
                        PageUrl = contentLink.Href,
                        CanonicalUrl = canonical,
                        ImpersonationHeaders = request.ImpersonationHeaders.CloneShallow(),
                        TargetImportSection = request.TargetImportSection,
                        Cookies = request.Cookies.CloneShallow(),
                        Enriched = true,

                        // TODO: thumbnail support?
                        // Thumbnail = GetThumbnailForContentPage(contentLink),
                    });

                    ++contentPages;
                }

                logger.LogInformation(
                    "Processed subreddit page and found {Count} content page links and {Count2} subpages",
                    contentPages, result.Subpages.Count - contentPages);

                return result;
            }

            case UrlInformation.ContentPage:
            {
                // Try to find the image on it

                var matches = RedditHostedImageRegex.Matches(content);
                var result = new PageScanResult();

                if (matches.Count > 0)
                {
                    foreach (var match in matches)
                    {
                        var download = match.ToString();

                        if (string.IsNullOrEmpty(download))
                            continue;

                        result.Content.Add(new RemoteDownloadRequest
                        {
                            ImageUrl = download,
                            Referrer = request.HtmlUrl,
                            PageUrl = request.HtmlUrl,
                            CanonicalUrl = ConvertToCanonicalUrl(download),
                            ImpersonationHeaders = request.ImpersonationHeaders.CloneShallow(),
                            TargetImportSection = request.TargetImportSection,
                            Cookies = request.Cookies.CloneShallow(),
                            Enriched = true,
                        });
                    }
                }

                // TODO: "normal" links not hosted by reddit
                if (result.Content.Count < 1)
                    throw new InvalidOperationException("No image links found");

                return result;
            }

            case UrlInformation.ContentLink:
                throw new InvalidOperationException("Cannot scan a content link");
            default:
                throw new InvalidOperationException("Unknown page type to scan");
        }
    }

    private List<IHtmlAnchorElement> GetRedditContentLinkElements(IDocument document)
    {
        var result = new List<IHtmlAnchorElement>();

        foreach (var tagLink in document.QuerySelectorAll<IHtmlAnchorElement>("a"))
        {
            if (string.IsNullOrEmpty(tagLink.Href))
                continue;

            if (ContentPageRegex.IsMatch(tagLink.Href))
            {
                // We want to skip pinned items.
                // If any parent element has the class "community-highlight-carousel" then it is one.
                if (tagLink.Ancestors<IElement>().Any(a => a.ClassList.Contains("community-highlight-carousel")))
                    continue;

                result.Add(tagLink);
            }
        }

        if (result.Count < 1)
            throw new InvalidOperationException("No content page links found");

        return result;
    }
}
