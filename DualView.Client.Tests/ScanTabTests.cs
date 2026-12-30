using System.Text.Json;
using System.Text.Json.Nodes;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the scan tab of the importer. Has its own server, as only one gallery is scanned at a time.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ScanTabTests : WebTestBase
{
    private const string Address = "/import?tab=scan";

    private TestServer server = null!;
    private ScanTestSite site = null!;

    protected override TestServer Server => server;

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

    [Test]
    public async Task ScanCanBePausedAndResumed()
    {
        await OpenAsync(Address);
        await WaitForConnectionAsync();

        // The tab was open before the scan was started
        var gallery = site.CreateGallery("pausing", 2, 1, 1, 1);
        var hold = site.HoldPage(gallery.PageUrls[1]);
        await site.StartScanAsync(gallery);

        var panel = GetPanel("pausing");
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(2);
        await Expect(panel.GetByText("Scanning 2 images…")).ToBeVisibleAsync();
        await Expect(panel.GetByText(gallery.PageUrls[1])).ToBeVisibleAsync();
        await Expect(GetButton(panel, "Resume")).ToHaveCountAsync(0);

        await hold.WaitForRequestAsync();
        await GetButton(panel, "Pause").ClickAsync();
        await Expect(panel.GetByText("Paused")).ToBeVisibleAsync();
        await Expect(GetButton(panel, "Pause")).ToHaveCountAsync(0);

        // The page that was already being loaded is still finished
        hold.Release();
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(3);
        await Expect(panel.GetByText(gallery.PageUrls[2])).ToBeVisibleAsync();
        await Expect(panel.GetByText("Paused")).ToBeVisibleAsync();

        await GetButton(panel, "Resume (skip current)").ClickAsync();
        await Expect(panel.GetByText("Scan complete (4 images)")).ToBeVisibleAsync(new() { Timeout = 20000 });
        await Expect(GetButton(panel, "Resume")).ToHaveCountAsync(0);

        var names = (await site.FindScanAsync("pausing"))!.Media.Select(m => m.Name);
        Assert.That(names, Does.Not.Contain("pausing-4.webm").And.Contain("pausing-5.webm"));
    }

    [Test]
    public async Task ResumingContinuesFromSamePage()
    {
        var gallery = site.CreateGallery("resuming", 1, 1, 1);
        var hold = site.HoldPage(gallery.PageUrls[0]);
        await site.StartScanAsync(gallery);
        await OpenAsync(Address);

        var panel = GetPanel("resuming");
        await hold.WaitForRequestAsync();
        await GetButton(panel, "Pause").ClickAsync();
        await Expect(panel.GetByText("Paused")).ToBeVisibleAsync();
        hold.Release();
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(1);
        await GetButton(panel, "Resume").ClickAsync();
        await Expect(panel.GetByText("Scan complete (3 images)")).ToBeVisibleAsync(new() { Timeout = 20000 });
    }

    [Test]
    public async Task FailedScanShowsError()
    {
        var scan = await site.ScanGalleryAsync("failing", 1);

        // A real failure takes almost a minute due to the retries
        await Page.RouteAsync($"**/api/v1/scannedCollection/{scan.Id}*/**", ReplaceStatus);
        await Page.RouteAsync($"**/api/v1/scannedCollection/{scan.Id}", ReplaceStatus);
        await OpenAsync(Address);

        var panel = GetPanel("failing");
        await Expect(panel.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Something went wrong");
        await Expect(panel.Locator(".scan-status-text")).ToHaveTextAsync("Something went wrong");
        await Expect(GetButton(panel, "Resume")).ToBeVisibleAsync();
        await Expect(GetButton(panel, "Resume (skip current)")).ToBeVisibleAsync();
        await Expect(GetButton(panel, "Pause")).ToHaveCountAsync(0);

        static async Task ReplaceStatus(IRoute route)
        {
            if (route.Request.Method != "GET" || route.Request.Url.Contains("/thumbnail/"))
            {
                await route.ContinueAsync();
                return;
            }

            var response = await route.FetchAsync();
            var status = JsonNode.Parse(await response.TextAsync())!;
            status["scanFailed"] = true;
            status["scanError"] = "Something went wrong";
            await route.FulfillAsync(new() { Response = response, Body = status.ToJsonString() });
        }
    }

    [Test]
    public async Task SelectionIsStoredOnServer()
    {
        var scan = await site.ScanGalleryAsync("selecting", 6);
        await OpenAsync(Address);

        var panel = GetPanel("selecting");
        var items = panel.Locator(".media-item");
        await Expect(items).ToHaveCountAsync(6);
        await Expect(GetButton(panel, "Accept (6)")).ToBeVisibleAsync();

        await items.Nth(1).ClickAsync();
        await Expect(GetButton(panel, "Accept (5)")).ToBeVisibleAsync();
        await WaitForSelectionAsync(scan.Id, [0, 2, 3, 4, 5]);

        await GetButton(panel, "Deselect All").ClickAsync();
        await Expect(GetButton(panel, "Accept (0)")).ToBeVisibleAsync();
        await WaitForSelectionAsync(scan.Id, []);

        // Ranges work in both directions
        await items.Nth(4).ClickAsync();
        await items.Nth(2).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await WaitForSelectionAsync(scan.Id, [2, 3, 4]);

        await Page.ReloadAsync();
        await Expect(GetButton(panel, "Accept (3)")).ToBeVisibleAsync();
        await Expect(items.Nth(3)).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(items.Nth(5)).ToHaveAttributeAsync("aria-selected", "false");

        await GetButton(panel, "Select All").ClickAsync();
        await WaitForSelectionAsync(scan.Id, [0, 1, 2, 3, 4, 5]);

        // Changes made elsewhere are also noticed
        await server.Database.SetScannedMediaSelectedAsync(scan.Media[0].Id, false);
        await Expect(GetButton(panel, "Accept (5)")).ToBeVisibleAsync();
        await Expect(items.First).ToHaveAttributeAsync("aria-selected", "false");
    }

    [Test]
    public async Task FailingToSaveSelectionRevertsIt()
    {
        AllowBrowserErrors = true;
        await site.ScanGalleryAsync("notsaving", 2);
        await Page.RouteAsync("**/api/v1/scannedCollection/**/selection",
            route => route.FulfillAsync(new() { Status = 500 }));
        await OpenAsync(Address);

        var panel = GetPanel("notsaving");
        await panel.Locator(".media-item").First.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to update gallery selection");
        await Expect(GetButton(panel, "Accept (2)")).ToBeVisibleAsync();
    }

    [Test]
    public async Task ViewerChangesSelection()
    {
        var scan = await site.ScanGalleryAsync("viewing", 3);
        await OpenAsync(Address);

        var panel = GetPanel("viewing");
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(3);

        // The first click of a double click changes the selection, and the second changes it back
        await panel.Locator(".media-item").First.DblClickAsync();
        await Expect(Dialog.Locator("video")).ToBeVisibleAsync();
        await Expect(Dialog).ToContainTextAsync("(1 / 3)");
        await Expect(Dialog.GetByLabel("Selected")).ToBeCheckedAsync();

        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Dialog).ToContainTextAsync("(2 / 3)");
        await Page.Keyboard.PressAsync("Space");
        await Expect(Dialog.GetByLabel("Selected")).Not.ToBeCheckedAsync();
        await WaitForSelectionAsync(scan.Id, [0, 2]);

        await Page.Keyboard.PressAsync("Escape");
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(GetButton(panel, "Accept (2)")).ToBeVisibleAsync();
        await Expect(Page).Not.ToHaveURLAsync(new Regex("#viewer"));
    }

    [Test]
    public async Task AcceptingMovesSelectedMedia()
    {
        AllowBrowserErrors = true;
        await site.ScanGalleryAsync("accepting", 3);
        var existing = await Data.CreateSectionAsync("Existing scan target", 1);
        await OpenAsync(Address);

        var panel = GetPanel("accepting");
        var name = panel.GetByLabel("Target name");
        await Expect(name).ToHaveValueAsync("accepting");

        await name.FillAsync("  ");
        await GetButton(panel, "Accept (3)").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Cannot accept gallery");
        await Expect(Dialog).ToContainTextAsync("Enter a target name.");
        await Page.Keyboard.PressAsync("Escape");

        // Suggestions need at least 3 characters
        await name.FillAsync("");
        await name.PressSequentiallyAsync("Ex");
        await Task.Delay(500);
        await Expect(panel.GetByRole(AriaRole.Option, new() { Name = existing.Name })).ToHaveCountAsync(0);
        await name.PressSequentiallyAsync("isting");
        await panel.GetByRole(AriaRole.Option, new() { Name = existing.Name }).ClickAsync();
        await Expect(name).ToHaveValueAsync(existing.Name);

        await panel.Locator(".media-item").Nth(1).ClickAsync();
        await GetButton(panel, "Accept (2)").ClickAsync();
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(1);
        await Expect(GetButton(panel, "Accept (0)")).ToBeVisibleAsync();
        await Expect(name).ToHaveValueAsync(existing.Name);

        var section = await server.Database.GetUploadSectionAsync(existing.Id);
        Assert.That(section!.Media.Select(m => m.OriginalFileName),
            Is.EqualTo(["Existing scan target 1.png", "accepting-1.webm", "accepting-3.webm"]));

        // The scan is removed once it is empty
        await GetButton(panel, "Select All").ClickAsync();
        await GetButton(panel, "Accept (1)").ClickAsync();
        await Expect(panel).ToHaveCountAsync(0);
        Assert.That(await site.FindScanAsync("accepting"), Is.Null);
    }

    [Test]
    public async Task DeletingRemovesScanFromAllTabs()
    {
        await site.ScanGalleryAsync("deleting", 1);
        await site.ScanGalleryAsync("keeping", 1);
        await OpenAsync(Address);
        var tab = await OpenTabAsync(Address);
        await WaitForConnectionAsync(tab);
        await Expect(GetPanel("deleting", tab)).ToBeVisibleAsync();

        await GetButton(GetPanel("deleting"), "Delete").ClickAsync();
        await Expect(GetPanel("deleting")).ToHaveCountAsync(0);
        await Expect(GetPanel("deleting", tab)).ToHaveCountAsync(0);
        await Expect(GetPanel("keeping")).ToBeVisibleAsync();
        await Expect(GetPanel("keeping", tab)).ToBeVisibleAsync();
        Assert.That(await site.FindScanAsync("deleting"), Is.Null);
        Assert.That(await site.FindScanAsync("keeping"), Is.Not.Null);

        // The other tab may have asked for the status at the same time as this was deleted
        AllowBrowserErrors = true;
    }

    [Test]
    public async Task FailingToDeleteKeepsScan()
    {
        AllowBrowserErrors = true;
        var scan = await site.ScanGalleryAsync("notdeleting", 1);
        await Page.RouteAsync($"**/api/v1/scannedCollection/{scan.Id}", route => route.Request.Method == "DELETE"
            ? route.FulfillAsync(new() { Status = 500 })
            : route.ContinueAsync());
        await OpenAsync(Address);

        await GetButton(GetPanel("notdeleting"), "Delete").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to delete gallery scan");
        await Expect(GetPanel("notdeleting")).ToBeVisibleAsync();
    }

    [Test]
    public async Task StatusIsOnlyPolledWhileShown()
    {
        var scan = await site.ScanGalleryAsync("polling", 1);
        var requests = 0;
        Page.Request += (_, request) =>
        {
            if (request.Url.Contains($"/scannedCollection/{scan.Id}/status"))
                Interlocked.Increment(ref requests);
        };

        await OpenAsync("/import");
        await Task.Delay(1500);
        Assert.That(requests, Is.Zero);

        var tabs = Page.GetByLabel("Importer");
        await tabs.GetByText("Scan").ClickAsync();
        await WaitUntilAsync(() => requests >= 3);

        await tabs.GetByText("Status").ClickAsync();
        await Expect(GetPanel("polling")).ToBeHiddenAsync();
        var before = requests;
        await Task.Delay(2500);
        Assert.That(requests, Is.EqualTo(before));

        await tabs.GetByText("Scan").ClickAsync();
        await WaitUntilAsync(() => requests > before + 1);
    }

    [Test]
    public async Task UpdatesKeepWhatUserIsDoing()
    {
        var gallery = site.CreateGallery("updating", 14, 2);
        var hold = site.HoldPage(gallery.PageUrls[1]);
        await site.StartScanAsync(gallery);
        await Page.SetViewportSizeAsync(400, 800);

        // Opened through another tab, as the address then changes while the tab exists
        await OpenAsync("/import");
        await WaitForConnectionAsync();
        await Page.GetByLabel("Importer").GetByText("Scan").ClickAsync();

        var panel = GetPanel("updating");
        var items = panel.Locator(".media-item");
        await Expect(items).ToHaveCountAsync(14);
        var grid = panel.Locator(".media-grid");

        await items.First.ClickAsync();
        await panel.GetByLabel("Target name").FillAsync("My own na");
        await grid.EvaluateAsync("element => element.scrollTop = 200");
        await WaitUntilAsync(async () => await GetScrollAsync() >= 199);

        hold.Release();
        await Expect(items).ToHaveCountAsync(16, new() { Timeout = 20000 });
        await Expect(panel.GetByText("Scan complete (16 images)")).ToBeVisibleAsync();

        await Expect(panel.GetByLabel("Target name")).ToHaveValueAsync("My own na");
        await Expect(panel.GetByLabel("Target name")).ToBeFocusedAsync();
        await Expect(items.First).ToHaveAttributeAsync("aria-selected", "false");
        await Expect(GetButton(panel, "Accept (15)")).ToBeVisibleAsync();
        Assert.That(await GetScrollAsync(), Is.EqualTo(200).Within(1));

        Task<double> GetScrollAsync()
        {
            return grid.EvaluateAsync<double>("element => element.scrollTop");
        }
    }

    [Test]
    public async Task SelectionChangedDuringUpdateIsKept()
    {
        var scan = await site.ScanGalleryAsync("racing", 3);
        await OpenAsync(Address);
        await WaitForConnectionAsync();
        var panel = GetPanel("racing");
        await Expect(panel.Locator(".media-item")).ToHaveCountAsync(3);

        // Delay an update that has the old selection
        var received = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        await Page.RouteAsync($"**/api/v1/scannedCollection/{scan.Id}", async route =>
        {
            var response = await route.FetchAsync();
            received.TrySetResult();
            await release.Task;
            await route.FulfillAsync(new() { Response = response });
        });

        // Causes an update without changing anything visible
        await server.API.PauseScannedCollectionAsync(scan.Id);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await panel.Locator(".media-item").First.ClickAsync();
        await WaitForSelectionAsync(scan.Id, [1, 2]);
        release.SetResult();

        await Expect(panel.GetByText("Paused")).ToBeVisibleAsync();
        await Expect(GetButton(panel, "Accept (2)")).ToBeVisibleAsync();
        await WaitForSelectionAsync(scan.Id, [1, 2]);
    }

    [Test]
    public async Task Layout()
    {
        await site.ScanGalleryAsync("layoutcomplete", 5);
        var gallery = site.CreateGallery("layoutscanning", 14, 1);
        var hold = site.HoldPage(gallery.PageUrls[1]);
        await site.StartScanAsync(gallery);

        // Only show these two, as the other tests leave theirs
        await Page.RouteAsync("**/api/v1/scannedCollection", async route =>
        {
            var response = await route.FetchAsync();
            var scans = JsonNode.Parse(await response.TextAsync())!.AsArray()
                .Where(s => s!["name"]!.GetValue<string>().StartsWith("layout")).Select(s => s!.DeepClone());
            await route.FulfillAsync(new()
            {
                Response = response, Body = JsonSerializer.Serialize(scans),
            });
        });

        await OpenAsync(Address);
        await Expect(GetPanel("layoutscanning").GetByText("Scanning 14 images…")).ToBeVisibleAsync();
        await GetPanel("layoutscanning").Locator(".media-item").Nth(1).ClickAsync();
        await Expect(GetPanel("layoutcomplete").Locator(".media-item video").First)
            .ToHaveJSPropertyAsync("readyState", 4);
        await SaveAllScreenshotsAsync("scans");

        await GetButton(GetPanel("layoutscanning"), "Pause").ClickAsync();
        await Expect(GetButton(GetPanel("layoutscanning"), "Resume")).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("paused");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
        hold.Release();
    }

    private static ILocator GetButton(ILocator parent, string name)
    {
        return parent.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    private ILocator GetPanel(string name, IPage? page = null)
    {
        return (page ?? Page).GetByRole(AriaRole.Region, new() { Name = name, Exact = true });
    }

    /// <summary>
    ///   Waits until exactly the items at the given indexes are selected on the server
    /// </summary>
    private async Task WaitForSelectionAsync(long scanId, List<int> expected)
    {
        await WaitUntilAsync(async () =>
        {
            var scan = await server.Database.GetScannedCollectionAsync(scanId);
            return scan!.Media.OrderBy(m => m.Id).Index().Where(m => m.Item.Selected).Select(m => m.Index)
                .SequenceEqual(expected);
        });
    }
}
