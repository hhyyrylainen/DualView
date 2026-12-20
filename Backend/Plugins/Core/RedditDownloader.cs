using System.Text.Json;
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
        @"https:\/\/www\.reddit\.com\/r\/(\w+)\/(?:(?!comments)\w+\/(?:\?.+)?)?$", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex ContentPageRegex { get; } = new(
        @"https:\/\/www\.reddit\.com\/r\/(\w+)\/comments\/(\w+)\/.+\/.*", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <summary>
    ///   Matches the endpoint the subreddit feed uses to dynamically load more posts when scrolling
    /// </summary>
    private Regex MorePostsRegex { get; } = new(
        @"https:\/\/www\.reddit\.com\/svc\/shreddit\/community-more-posts\/\w+\/\?.+", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex RedditHostedImageRegex { get; } = new(
        @"https:\/\/i\.redd\.it\/[\w\-\/]+\.\w+", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private Regex SmallPreviewRegex { get; } = new(
        @".*preview\.redd\.it\/.*", RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <summary>
    ///   Minimum random delay before loading more posts. This is quite long to both appear more like a real user
    ///   and to give the user time to stop the scan once they have seen enough.
    /// </summary>
    private static readonly TimeSpan MinMorePostsDelay = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan MaxMorePostsDelay = TimeSpan.FromSeconds(10);

    private readonly ILogger logger;

    public RedditDownloader(IServiceProvider serviceProvider)
    {
        logger = serviceProvider.GetRequiredService<ILogger<RedditDownloader>>();
    }

    public string Name => "Reddit";

    public string Version => "0.2.0";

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

            if (SubredditPageRegex.IsMatch(htmlUrl) || MorePostsRegex.IsMatch(htmlUrl))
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
                var isMorePostsPage = MorePostsRegex.IsMatch(request.HtmlUrl);

                // When loading more posts, the browser uses the subreddit page as the referrer, so keep using that
                var feedPageUrl = isMorePostsPage && !string.IsNullOrEmpty(request.Referrer)
                    ? request.Referrer
                    : request.HtmlUrl;

                foreach (var contentLink in GetRedditContentLinkElements(document, GetSubredditName(request.HtmlUrl),
                             !isMorePostsPage))
                {
                    var canonical = ConvertToCanonicalUrl(contentLink.Href);

                    // Skip duplicate links as reddit likes to have 2 links to the same thing
                    if (result.Subpages.Any(s => s.CanonicalUrl == canonical))
                        continue;

                    result.Subpages.Add(new RemoteDownloadRequest
                    {
                        Referrer = feedPageUrl,
                        PageUrl = contentLink.Href,
                        CanonicalUrl = canonical,
                        ImpersonationHeaders = request.ImpersonationHeaders.CloneShallow(),
                        TargetImportSection = request.TargetImportSection,
                        Cookies = request.Cookies.CloneShallow(),
                        Enriched = true,

                        // TODO: thumbnail support?
                        // Thumbnail = GetThumbnailForContentPage(contentLink),
                    });
                }

                var contentPages = result.Subpages.Count;

                foreach (var morePostsUrl in GetMorePostsUrls(document, request.HtmlUrl))
                {
                    if (result.Subpages.Any(s => s.PageUrl == morePostsUrl))
                        continue;

                    result.Subpages.Add(new RemoteDownloadRequest
                    {
                        Referrer = feedPageUrl,
                        PageUrl = morePostsUrl,
                        CanonicalUrl = ConvertToCanonicalUrl(morePostsUrl),
                        ImpersonationHeaders = request.ImpersonationHeaders.CloneShallow(),
                        TargetImportSection = request.TargetImportSection,
                        Cookies = request.Cookies.CloneShallow(),
                        Enriched = true,
                    });
                }

                // Delay loading more posts like a user scrolling would, and to give time to stop the scan
                if (result.Subpages.Count > contentPages)
                {
                    result.AdditionalWaitTime = MinMorePostsDelay +
                                                (MaxMorePostsDelay - MinMorePostsDelay) * Random.Shared.NextDouble();
                }

                logger.LogInformation(
                    "Processed subreddit page and found {Count} content page links and {Count2} subpages",
                    contentPages, result.Subpages.Count - contentPages);

                return result;
            }

            case UrlInformation.ContentPage:
            {
                var result = new PageScanResult();

                // Images hosted on reddit
                foreach (var match in RedditHostedImageRegex.Matches(content))
                {
                    var download = match.ToString();

                    if (string.IsNullOrEmpty(download))
                        continue;

                    var canonical = ConvertToCanonicalUrl(download);
                    if (result.Content.Any(c => c.CanonicalUrl == canonical))
                        continue;

                    result.Content.Add(CreateContentRequest(request, download, canonical, null));
                }

                // Videos hosted on reddit
                foreach (var videoUrl in GetRedditVideoUrls(document, request.HtmlUrl))
                {
                    var canonical = StripQuery(videoUrl);
                    if (result.Content.Any(c => c.CanonicalUrl == canonical))
                        continue;

                    result.Content.Add(CreateContentRequest(request, videoUrl, canonical, MediaType.Mp4));
                }

                if (result.Content.Count < 1)
                {
                    // Redgifs videos can't be downloaded, so fail without retrying to let a gallery scan continue
                    if (content.Contains("redgifs.com/watch/", StringComparison.OrdinalIgnoreCase))
                        throw new UnsupportedPageContentException("Reddit videos can't be downloaded");

                    // TODO: "normal" links not hosted by reddit
                    throw new InvalidOperationException("No image or video links found");
                }

                return result;
            }

            case UrlInformation.ContentLink:
                throw new InvalidOperationException("Cannot scan a content link");
            default:
                throw new InvalidOperationException("Unknown page type to scan");
        }
    }

    private static string StripQuery(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;

        return uri.GetLeftPart(UriPartial.Path);
    }

    private RemoteDownloadRequest CreateContentRequest(RemoteDownloadRequest pageRequest, string url,
        string canonical, MediaType? mediaType)
    {
        return new RemoteDownloadRequest
        {
            ImageUrl = url,
            Referrer = pageRequest.HtmlUrl,
            PageUrl = pageRequest.HtmlUrl,
            CanonicalUrl = canonical,
            MediaType = mediaType,
            ImpersonationHeaders = pageRequest.ImpersonationHeaders.CloneShallow(),
            TargetImportSection = pageRequest.TargetImportSection,
            Cookies = pageRequest.Cookies.CloneShallow(),
            Enriched = true,
        };
    }

    /// <summary>
    ///   Finds the best quality MP4 of reddit hosted videos (v.redd.it) for the post on a content page. Reddit
    ///   provides "packaged" MP4 files (that include audio) in a JSON attribute on the video player element.
    /// </summary>
    /// <param name="document">The post page</param>
    /// <param name="pageUrl">Url of the post page, used to find the post ID</param>
    /// <returns>Video URLs that can be directly downloaded</returns>
    private List<string> GetRedditVideoUrls(IDocument document, string pageUrl)
    {
        var result = new List<string>();

        var players = document.QuerySelectorAll("shreddit-player[packaged-media-json]").ToList();

        // Only take the videos of this post (and not, for example, other posts shown on the page)
        var match = ContentPageRegex.Match(pageUrl);
        if (match.Success)
        {
            var postId = "t3_" + match.Groups[2].Value;
            var postPlayers = players.Where(p => p.GetAttribute("post-id") == postId).ToList();

            if (postPlayers.Count > 0)
                players = postPlayers;
        }

        foreach (var player in players)
        {
            var json = player.GetAttribute("packaged-media-json");
            if (string.IsNullOrWhiteSpace(json))
                continue;

            try
            {
                using var parsed = JsonDocument.Parse(json);

                if (!parsed.RootElement.TryGetProperty("playbackMp4s", out var playback) ||
                    !playback.TryGetProperty("permutations", out var permutations) ||
                    permutations.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string? bestUrl = null;
                long bestPixels = -1;

                foreach (var permutation in permutations.EnumerateArray())
                {
                    if (!permutation.TryGetProperty("source", out var source) ||
                        !source.TryGetProperty("url", out var urlElement))
                    {
                        continue;
                    }

                    var url = urlElement.GetString();
                    if (string.IsNullOrEmpty(url))
                        continue;

                    long pixels = 0;
                    if (source.TryGetProperty("dimensions", out var dimensions) &&
                        dimensions.TryGetProperty("width", out var width) &&
                        dimensions.TryGetProperty("height", out var height))
                    {
                        pixels = width.GetInt64() * height.GetInt64();
                    }

                    if (pixels > bestPixels)
                    {
                        bestPixels = pixels;
                        bestUrl = url;
                    }
                }

                if (bestUrl != null && !result.Contains(bestUrl))
                    result.Add(bestUrl);
            }
            catch (JsonException e)
            {
                logger.LogWarning(e, "Failed to parse reddit video player media info on {Url}", pageUrl);
            }
        }

        return result;
    }

    /// <summary>
    ///   Gets the subreddit name from a subreddit page or a more posts URL
    /// </summary>
    /// <returns>The subreddit name or null if unknown</returns>
    private string? GetSubredditName(string url)
    {
        var match = SubredditPageRegex.Match(url);
        if (match.Success)
            return match.Groups[1].Value;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        var name = System.Web.HttpUtility.ParseQueryString(uri.Query)["name"];
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>
    ///   Finds the links to posts in a subreddit feed
    /// </summary>
    /// <param name="document">Page to look in</param>
    /// <param name="subredditName">
    ///   If not null, only links to posts in this subreddit are accepted. This skips duplicate fetches of
    ///   crossposts's original posts, as the crosspost itself also contains the content.
    /// </param>
    /// <param name="requireLinks">If true, throws when nothing is found</param>
    /// <returns>The found links</returns>
    private List<IHtmlAnchorElement> GetRedditContentLinkElements(IDocument document, string? subredditName,
        bool requireLinks)
    {
        var result = new List<IHtmlAnchorElement>();

        foreach (var tagLink in document.QuerySelectorAll<IHtmlAnchorElement>("a"))
        {
            if (string.IsNullOrEmpty(tagLink.Href))
                continue;

            var match = ContentPageRegex.Match(tagLink.Href);
            if (!match.Success)
                continue;

            if (subredditName != null &&
                !string.Equals(match.Groups[1].Value, subredditName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // We want to skip pinned items.
            // If any parent element has the class "community-highlight-carousel" then it is one.
            if (tagLink.Ancestors<IElement>().Any(a => a.ClassList.Contains("community-highlight-carousel")))
                continue;

            result.Add(tagLink);
        }

        if (requireLinks && result.Count < 1)
            throw new InvalidOperationException("No content page links found");

        return result;
    }

    /// <summary>
    ///   Finds the "faceplate-partial" elements the feed uses to load more posts when the user scrolls to the end.
    /// </summary>
    /// <param name="document">Page to look in</param>
    /// <param name="pageUrl">Url of the page to resolve relative URLs against</param>
    /// <returns>Absolute URLs to load more posts from</returns>
    private List<string> GetMorePostsUrls(IDocument document, string pageUrl)
    {
        var result = new List<string>();
        var baseUri = new Uri(pageUrl);

        foreach (var partial in document.QuerySelectorAll("faceplate-partial[src]"))
        {
            var source = partial.GetAttribute("src");
            if (string.IsNullOrWhiteSpace(source))
                continue;

            if (!Uri.TryCreate(baseUri, source, out var resolved))
                continue;

            var url = resolved.AbsoluteUri;
            if (MorePostsRegex.IsMatch(url))
                result.Add(url);
        }

        return result;
    }
}
