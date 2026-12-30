using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests answering the browser extension's request to show an importer. Has its own server as the request goes to all
///   clients.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ImporterPageTests : WebTestBase
{
    private const string Request = "ShowImporter";
    private const string Answer = "ImporterShown";

    private TestServer server = null!;

    protected override TestServer Server => server;

    [OneTimeSetUp]
    public async Task StartServer()
    {
        server = await TestServer.StartNewAsync();
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (server != null!)
            await server.DisposeAsync();
    }

    [Test]
    public async Task OnlyOpenImporterAnswers()
    {
        var other = ListenToMessages(Page);
        await OpenAsync("/");
        await WaitForConnectionAsync();
        await SendImageFromExtensionAsync();

        // The server repeats the request until it gets an answer
        await WaitUntilAsync(() => other.Received >= 2, 12);
        Assert.That(other.Sent, Is.Zero);

        var importerPage = await Context.NewPageAsync();
        var importer = ListenToMessages(importerPage);
        await importerPage.GotoAsync("/import");
        await WaitUntilAsync(() => importer.Sent >= 1, 12);
        Assert.That(other.Sent, Is.Zero);

        // No longer repeated
        var received = other.Received;
        await Task.Delay(4000);
        Assert.That(other.Received, Is.EqualTo(received));
    }

    [Test]
    public async Task TabsHaveAddresses()
    {
        await OpenAsync("/import");
        var tabs = Page.GetByLabel("Importer");
        await Expect(tabs.Locator(".active")).ToHaveTextAsync("Import");
        await tabs.GetByText("Status").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"/import\?tab=status$"));
        await Expect(tabs.Locator(".active")).ToContainTextAsync("Status");
        await Page.GoBackAsync();
        await Expect(tabs.Locator(".active")).ToHaveTextAsync("Import");
    }

    private static MessageCounter ListenToMessages(IPage page)
    {
        var counter = new MessageCounter();
        page.WebSocket += (_, socket) =>
        {
            socket.FrameReceived += (_, frame) =>
            {
                if (frame.Text?.Contains(Request) == true)
                    ++counter.Received;
            };
            socket.FrameSent += (_, frame) =>
            {
                if (frame.Text?.Contains(Answer) == true)
                    ++counter.Sent;
            };
        };
        return counter;
    }

    /// <summary>
    ///   Does the same as sending an image with the browser extension
    /// </summary>
    private async Task SendImageFromExtensionAsync()
    {
        var key = await server.API.RegenerateBrowserPluginAccessKey();
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(server.BaseUrl.Replace("http://", "ws://") +
            "/api/v3/browser-plugin"), CancellationToken.None);
        await SendAsync("HELODV3");
        await SendAsync(key);
        Assert.That(await ReceiveAsync(), Is.EqualTo("DVREADY"));

        // Nothing listens on this port, so nothing is downloaded
        var message = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "sendImage", requestId = "1", imageUrl = "http://127.0.0.1:9/image.png",
        });

        var length = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(length, message.Length);
        await socket.SendAsync(length.Concat(message).ToArray(), WebSocketMessageType.Binary, true,
            CancellationToken.None);
        Assert.That(await ReceiveAsync(), Does.Contain("downloadQueued"));

        Task SendAsync(string text)
        {
            return socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true,
                CancellationToken.None);
        }

        async Task<string> ReceiveAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var buffer = new byte[4096];
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            return Encoding.UTF8.GetString(buffer, 0, result.Count);
        }
    }

    private sealed class MessageCounter
    {
        public volatile int Received;
        public volatile int Sent;
    }
}
