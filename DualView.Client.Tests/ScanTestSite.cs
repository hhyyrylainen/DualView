using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;

namespace DualView.Client.Tests;

/// <summary>
///   A website on this computer that the server can scan. Nothing is ever loaded from real websites.
/// </summary>
/// <remarks>
///   <para>
///     The only gallery plugin that is always available is the Reddit one. It accepts addresses that have a Reddit
///     address anywhere in them, so the paths here contain one, but the requests still come to this. It only finds
///     videos on other sites, so all of the media are short videos.
///   </para>
/// </remarks>
public sealed class ScanTestSite : IAsyncDisposable
{
    private readonly TestServer server;
    private readonly byte[] video;
    private readonly HttpListener listener;
    private readonly string baseUrl;
    private readonly ConcurrentDictionary<string, string> pages = new();
    private readonly ConcurrentDictionary<string, HeldPage> heldPages = new();
    private readonly List<ClientWebSocket> connections = [];

    private string? extensionKey;
    private int nextVideo;

    private ScanTestSite(TestServer server, byte[] video, HttpListener listener, string baseUrl)
    {
        this.server = server;
        this.video = video;
        this.listener = listener;
        this.baseUrl = baseUrl;
    }

    public static async Task<ScanTestSite> StartAsync(TestServer server)
    {
        var video = await TestImage.CreateVideoAsync();

        while (true)
        {
            var baseUrl = $"http://127.0.0.1:{FindFreePort()}/";
            var listener = new HttpListener { Prefixes = { baseUrl } };

            try
            {
                listener.Start();
            }
            catch (HttpListenerException)
            {
                // Something else took the port
                continue;
            }

            var site = new ScanTestSite(server, video, listener, baseUrl);
            _ = site.ListenAsync();
            return site;
        }
    }

    /// <summary>
    ///   Creates a gallery on this site, without scanning it yet
    /// </summary>
    /// <param name="name">Needs to be unique and without special characters</param>
    /// <param name="mediaCounts">Number of videos on each page of the gallery</param>
    public TestGallery CreateGallery(string name, params int[] mediaCounts)
    {
        var pageUrls = new List<string>();
        var mediaNumber = 0;

        for (var i = 1; i <= mediaCounts.Length; ++i)
        {
            var id = $"{name}{i}";
            var url = $"{baseUrl}https://www.reddit.com/r/{name}/comments/{id}/page/";
            pageUrls.Add(url);

            var html = new StringBuilder();
            for (var j = 0; j < mediaCounts[i - 1]; ++j)
            {
                var json = JsonSerializer.Serialize(new
                {
                    playbackMp4s = new
                    {
                        permutations = new[]
                        {
                            new { source = new { url = $"{baseUrl}media/{name}-{++mediaNumber}.webm" } },
                        },
                    },
                });
                html.Append($"<shreddit-player post-id=\"t3_{id}\" " +
                    $"packaged-media-json=\"{WebUtility.HtmlEncode(json)}\"></shreddit-player>");
            }

            AddPage(url, html.ToString());
        }

        var galleryUrl = $"{baseUrl}https://www.reddit.com/r/{name}/";
        AddPage(galleryUrl, string.Concat(pageUrls.Select(u => $"<a href=\"{u}\">Page</a>")));
        return new TestGallery(name, galleryUrl, pageUrls);
    }

    /// <summary>
    ///   Makes the server start scanning a gallery
    /// </summary>
    public Task StartScanAsync(TestGallery gallery)
    {
        return SendFromExtensionAsync(new { type = "sendPage", pageUrl = gallery.Url, title = gallery.Name });
    }

    /// <summary>
    ///   Scans a new gallery until everything has been found
    /// </summary>
    public async Task<ScannedCollectionDTO> ScanGalleryAsync(string name, params int[] mediaCounts)
    {
        await StartScanAsync(CreateGallery(name, mediaCounts));

        for (var i = 0; i < 300; ++i)
        {
            if (await FindScanAsync(name) is { CurrentlyScannedUrl: null } scan &&
                scan.Media.Count == mediaCounts.Sum())
            {
                return scan;
            }

            await Task.Delay(100);
        }

        throw new Exception($"Scanning didn't finish:\n{server.GetOutput()}");
    }

    public async Task<ScannedCollectionDTO?> FindScanAsync(string name)
    {
        return (await server.Database.GetScannedCollectionsAsync()).FirstOrDefault(c => c.Name == name);
    }

    /// <summary>
    ///   Makes requests to a page wait until the result of this is released
    /// </summary>
    public HeldPage HoldPage(string url)
    {
        var hold = new HeldPage();
        heldPages[url] = hold;
        return hold;
    }

    /// <summary>
    ///   Causes a "scan-failed" event
    /// </summary>
    /// <returns>Address of the page</returns>
    public async Task<string> CauseFailureAsync(string name, string? referrer = null)
    {
        var url = $"{baseUrl}https://www.reddit.com/r/failing/comments/{name}/page/";

        // Failures with this content are not tried again
        AddPage(url, "https://www.redgifs.com/watch/something");
        await SendFromExtensionAsync(new { type = "sendPage", pageUrl = url, referrer });
        return url;
    }

    /// <summary>
    ///   Makes the server download an image that doesn't exist
    /// </summary>
    public async Task<string> StartFailingDownloadAsync()
    {
        var url = $"{baseUrl}missing.png";
        await SendFromExtensionAsync(new { type = "sendImage", imageUrl = url });
        return url;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var hold in heldPages.Values)
            hold.Release();

        foreach (var connection in connections)
            connection.Dispose();

        listener.Close();
        await Task.CompletedTask;
    }

    private static int FindFreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private void AddPage(string url, string html)
    {
        pages[url] = $"<!DOCTYPE html><html><body>{html}</body></html>";
    }

    private async Task ListenAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (!listener.IsListening)
            {
                return;
            }

            _ = AnswerAsync(context);
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        var url = baseUrl + context.Request.RawUrl!.TrimStart('/');

        try
        {
            if (heldPages.TryGetValue(url, out var hold))
                await hold.HandleRequestAsync();

            byte[] content;
            if (pages.TryGetValue(url, out var html))
            {
                context.Response.ContentType = "text/html";
                content = Encoding.UTF8.GetBytes(html);
            }
            else if (url.EndsWith(".webm"))
            {
                context.Response.ContentType = "video/webm";
                content = CreateUniqueVideo();
            }
            else
            {
                context.Response.StatusCode = 404;
                content = [];
            }

            await context.Response.OutputStream.WriteAsync(content);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The server or the test stopped
        }
    }

    /// <summary>
    ///   Adds an unused element with different contents to the end, as the server detects identical files
    /// </summary>
    private byte[] CreateUniqueVideo()
    {
        var end = new byte[10];
        end[0] = 0xEC;
        end[1] = 0x88;
        BinaryPrimitives.WriteInt32BigEndian(end.AsSpan(2), Interlocked.Increment(ref nextVideo));
        return [..video, ..end];
    }

    /// <summary>
    ///   Does the same as the browser extension
    /// </summary>
    private async Task SendFromExtensionAsync(object message)
    {
        extensionKey ??= await server.API.RegenerateBrowserPluginAccessKey();

        // Closing the connection would cancel what was started, so these are kept open
        var socket = new ClientWebSocket();
        connections.Add(socket);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await socket.ConnectAsync(new Uri(server.BaseUrl.Replace("http://", "ws://") + "/api/v3/browser-plugin"),
            timeout.Token);
        await SendTextAsync("HELODV3");
        await SendTextAsync(extensionKey);

        var buffer = new byte[4096];
        var answer = await socket.ReceiveAsync(buffer, timeout.Token);
        if (Encoding.UTF8.GetString(buffer, 0, answer.Count) != "DVREADY")
            throw new Exception("The server didn't accept the connection");

        var data = JsonSerializer.SerializeToUtf8Bytes(message);
        var length = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        await socket.SendAsync((byte[])[..length, ..data], WebSocketMessageType.Binary, true, timeout.Token);

        Task SendTextAsync(string text)
        {
            return socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, timeout.Token);
        }
    }
}

/// <summary>
///   A page that doesn't finish loading until it is allowed to
/// </summary>
public sealed class HeldPage
{
    private readonly TaskCompletionSource requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    ///   Waits until the server is loading this. It may take a while as creating the thumbnails of the previous page is
    ///   tried again later if the browser asked for the same thumbnail at the same time.
    /// </summary>
    public Task WaitForRequestAsync()
    {
        return requested.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public void Release()
    {
        released.TrySetResult();
    }

    internal Task HandleRequestAsync()
    {
        requested.TrySetResult();
        return released.Task;
    }
}

public record TestGallery(string Name, string Url, List<string> PageUrls);
