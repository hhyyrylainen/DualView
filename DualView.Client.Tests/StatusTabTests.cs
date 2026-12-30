using System.Text.Json;
using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the status tab of the importer. Has its own server, as the events are shared by everything on a server.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class StatusTabTests : WebTestBase
{
    private const string Address = "/import?tab=status";
    private const string EventsAddress = "**/api/v1/remoteScan/events";

    private TestServer server = null!;
    private ScanTestSite site = null!;

    protected override TestServer Server => server;

    private ILocator Rows => GetRows(Page);

    [OneTimeSetUp]
    public async Task StartServer()
    {
        server = await TestServer.StartNewAsync();
        site = await ScanTestSite.StartAsync(server);
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (site != null!)
            await site.DisposeAsync();

        if (server != null!)
            await server.DisposeAsync();
    }

    [SetUp]
    public async Task ClearEvents()
    {
        await server.API.ClearRemoteScanEvents();
    }

    [Test]
    public async Task MatchingEventsAreAcknowledged()
    {
        await OpenAsync("/import");
        await WaitForConnectionAsync();
        await Expect(GetTab(Page)).ToHaveTextAsync("Status");

        await site.CauseFailureAsync("same", "https://example.com/referrer");
        await WaitForEventsAsync(1);
        await site.CauseFailureAsync("same", "https://example.com/referrer");
        await WaitForEventsAsync(2);
        await site.CauseFailureAsync("same", "https://example.com/other");
        await WaitForEventsAsync(3);

        // The title changes even when the tab hasn't been opened
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (3)");
        await GetTab(Page).ClickAsync();
        await Expect(Rows).ToHaveCountAsync(3);
        await Expect(Rows.First).ToContainTextAsync("scan-failed");
        await Expect(Rows.First).ToContainTextAsync("Reddit videos can't be downloaded");

        var tab = await OpenTabAsync(Address);
        await WaitForConnectionAsync(tab);
        await Expect(GetTab(tab)).ToHaveTextAsync("Status (3)");

        await Rows.Nth(1).GetByText("Acknowledge").ClickAsync();

        foreach (var page in new[] { Page, tab })
        {
            await Expect(GetTab(page)).ToHaveTextAsync("Status (1)");
            await Expect(GetRows(page).GetByRole(AriaRole.Button, new() { Name = "Acknowledge", Exact = true }))
                .ToHaveCountAsync(1);
            await Expect(GetRows(page).Last.GetByText("Acknowledge", new() { Exact = true })).ToBeEnabledAsync();
        }

        await WaitUntilAsync(async () => (await server.API.GetRemoteScanEvents()).Count(e => e.Acknowledged) == 2);
        await Page.ReloadAsync();
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (1)");
    }

    [Test]
    public async Task AddressesCanBeOpenedAndCopied()
    {
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await ReplaceEventsAsync([
            CreateEvent(1, "scan-failed", "http://127.0.0.1:9/main", "https://127.0.0.1:9/referrer"),
            CreateEvent(2, "scan-failed", "javascript:alert(1)", "data:text/html,test"),
            CreateEvent(3, "scan-succeeded", "http://127.0.0.1:9/fine"),
        ]);
        await Context.RouteAsync("http://127.0.0.1:9/**",
            route => route.FulfillAsync(new() { ContentType = "text/html", Body = "Opened" }));
        await OpenAsync(Address);
        await Expect(Rows).ToHaveCountAsync(3);

        var link = Rows.First.GetByText("Open Main URL");
        await Expect(link).ToHaveAttributeAsync("href", "http://127.0.0.1:9/main");
        await Expect(link).ToHaveAttributeAsync("rel", "noopener noreferrer");

        await Rows.First.GetByText("Copy referrer").ClickAsync();
        await WaitForClipboardAsync("https://127.0.0.1:9/referrer");
        await ChooseAsync(Rows.First, "Copy Main URL");
        await WaitForClipboardAsync("http://127.0.0.1:9/main");

        await Rows.First.GetByLabel("More actions").ClickAsync();
        await Expect(GetMenuItem("Open Referrer")).ToHaveAttributeAsync("href", "https://127.0.0.1:9/referrer");
        await Page.Keyboard.PressAsync("Escape");

        // Other than web addresses can only be copied
        await Expect(Rows.Nth(1)).ToContainTextAsync("javascript:alert(1)");
        await Expect(Rows.Nth(1).GetByRole(AriaRole.Link)).ToHaveCountAsync(0);
        await ChooseAsync(Rows.Nth(1), "Copy Main URL");
        await WaitForClipboardAsync("javascript:alert(1)");
        await Rows.Nth(1).GetByLabel("More actions").ClickAsync();
        await Expect(GetMenuItem("Copy Main URL")).ToBeVisibleAsync();
        await Expect(GetMenuItem("Open Referrer")).ToHaveCountAsync(0);
        await Expect(GetMenuItem("Open and Acknowledge")).ToHaveCountAsync(0);
        await Page.Keyboard.PressAsync("Escape");

        // Only warnings and errors can be acknowledged
        await Expect(Rows.Nth(2).GetByText("Acknowledge")).ToHaveCountAsync(0);
        await Expect(Rows.Nth(2).GetByText("Copy referrer")).ToBeDisabledAsync();

        await Expect(GetTab(Page)).ToHaveTextAsync("Status (2)");
        var opened = await Context.RunAndWaitForPageAsync(() => ChooseAsync(Rows.First, "Open and Acknowledge"));
        await Expect(opened).ToHaveURLAsync("http://127.0.0.1:9/main");
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (1)");
        await Expect(Page).ToHaveURLAsync(new Regex("tab=status$"));
    }

    [Test]
    public async Task EventsReceivedDuringLoadingAreKept()
    {
        await site.CauseFailureAsync("before");
        await WaitForEventsAsync(1);

        var received = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        await Page.RouteAsync(EventsAddress, async route =>
        {
            var response = await route.FetchAsync();
            received.TrySetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = response });
        });

        await OpenAsync(Address);
        await WaitForConnectionAsync();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await site.CauseFailureAsync("during");
        await Expect(Rows).ToHaveCountAsync(1);
        await Expect(Rows).ToContainTextAsync("/during/");

        release.SetResult();
        await Expect(Rows).ToHaveCountAsync(2);
        await Expect(Rows.First).ToContainTextAsync("/before/");
        await Expect(Rows.Last).ToContainTextAsync("/during/");
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (2)");
    }

    [Test]
    public async Task OnlyLatestEventsAreShown()
    {
        await ReplaceEventsAsync(Enumerable.Range(1, 1000)
            .Select(i => CreateEvent(i, "scan-succeeded", $"http://127.0.0.1:9/number-{i}")));
        await OpenAsync(Address);
        await WaitForConnectionAsync();
        await Expect(Rows.First).ToContainTextAsync("number-1");
        await Expect(Rows.First).Not.ToContainTextAsync("number-10");

        await site.CauseFailureAsync("latest");
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (1)");
        await Expect(Rows.First).ToContainTextAsync("number-2");

        await Page.Locator(".status-events").EvaluateAsync("list => list.scrollTop = list.scrollHeight");
        await Expect(Rows.Last).ToContainTextAsync("/latest/");
        await Expect(Rows.Last).ToBeInViewportAsync();
        Assert.That(await Rows.CountAsync(), Is.LessThan(100));
    }

    [Test]
    public async Task EventsCanBeCleared()
    {
        await site.CauseFailureAsync("cleared");
        await WaitForEventsAsync(1);
        await OpenAsync(Address);
        await WaitForConnectionAsync();
        await Expect(GetTab(Page)).ToHaveTextAsync("Status (1)");

        await Page.GetByText("Clear all").ClickAsync();
        await Expect(Page.GetByText("No events.")).ToBeVisibleAsync();
        await Expect(GetTab(Page)).ToHaveTextAsync("Status");
        Assert.That(await server.API.GetRemoteScanEvents(), Is.Empty);

        await site.CauseFailureAsync("afterwards");
        await Expect(Rows).ToHaveCountAsync(1);
    }

    [Test]
    public async Task RetriesCanBeSkipped()
    {
        await OpenAsync(Address);
        await WaitForConnectionAsync();
        await Page.GetByText("Skip current image retries").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("No remote download was in progress to skip.");
        await Page.Keyboard.PressAsync("Escape");

        await site.StartFailingDownloadAsync();
        await Expect(Rows.Filter(new() { HasText = "download-retry" })).ToHaveCountAsync(1);
        await Page.GetByText("Skip current image retries").ClickAsync();
        await Expect(Rows.Filter(new() { HasText = "Retries skipped by user." })).ToHaveCountAsync(1);
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task FailuresShowErrors()
    {
        AllowBrowserErrors = true;
        await Page.RouteAsync("**/api/v1/remoteScan/**", route => route.Request.Method == "GET"
            ? route.FulfillAsync(new()
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new[] { CreateEvent(1, "scan-failed", "http://127.0.0.1:9/") }),
            })
            : route.FulfillAsync(new() { Status = 500 }));
        await OpenAsync(Address);

        foreach (var (button, error) in new[]
                 {
                     ("Clear all", "Failed to clear remote scan events"),
                     ("Skip current image retries", "Failed to skip current download retries"),
                     ("Acknowledge", "Failed to save acknowledgement on the server"),
                 })
        {
            await Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();
            await Expect(Dialog).ToContainTextAsync(error);
            await Page.Keyboard.PressAsync("Escape");
            await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        }

        await Expect(Rows).ToHaveCountAsync(1);
    }

    [Test]
    public async Task Layout()
    {
        await ReplaceEventsAsync([
            CreateEvent(1, "scan-succeeded", "https://example.com/gallery/1", "https://example.com/"),
            CreateEvent(2, "download-retry", $"https://example.com/{new string('a', 200)}.png",
                "https://example.com/gallery/1", "Response status code does not indicate success: 404 (Not Found)."),
            CreateEvent(3, "download-failed", "https://example.com/image.png", "https://example.com/gallery/1",
                "The image could not be loaded", true),
            CreateEvent(4, "download-queued", "https://example.com/image.png"),
        ]);
        await OpenAsync(Address);
        await Expect(Rows).ToHaveCountAsync(4);
        await SaveAllScreenshotsAsync("events");
        await Rows.Nth(1).GetByLabel("More actions").ClickAsync();
        await Expect(GetMenuItem("Open and Acknowledge")).ToBeVisibleAsync();
        await SaveScreenshotAsync("menu");
        await Page.Keyboard.PressAsync("Escape");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private static object CreateEvent(int number, string type, string mainUrl, string? referrerUrl = null,
        string? detail = null, bool acknowledged = false)
    {
        return new
        {
            createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(number),
            eventType = type, mainUrl, referrerUrl, detail, acknowledged,
        };
    }

    private static ILocator GetRows(IPage page)
    {
        return page.GetByLabel("Remote scan events").GetByRole(AriaRole.Listitem);
    }

    private static ILocator GetTab(IPage page)
    {
        return page.GetByLabel("Importer").GetByText("Status");
    }

    private Task ReplaceEventsAsync(IEnumerable<object> events)
    {
        var body = JsonSerializer.Serialize(events);
        return Page.RouteAsync(EventsAddress,
            route => route.FulfillAsync(new() { ContentType = "application/json", Body = body }));
    }

    private async Task WaitForEventsAsync(int count)
    {
        await WaitUntilAsync(async () => (await server.API.GetRemoteScanEvents()).Count == count);
    }

    private async Task WaitForClipboardAsync(string text)
    {
        await Page.WaitForFunctionAsync("async text => await navigator.clipboard.readText() === text", text);
    }

    private async Task ChooseAsync(ILocator row, string action)
    {
        await row.GetByLabel("More actions").ClickAsync();
        await GetMenuItem(action).ClickAsync();
    }

    private ILocator GetMenuItem(string name)
    {
        return Page.GetByRole(AriaRole.Menuitem, new() { Name = name, Exact = true });
    }
}
