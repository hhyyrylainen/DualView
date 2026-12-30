using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class MainWindowTests : WebTestBase
{
    private ILocator Items => Page.Locator(".media-item");

    [Test]
    public async Task FoldersAndCollectionsCanBeNavigated()
    {
        await OpenAsync("/");
        await Items.Filter(new() { HasText = "Animals" }).ClickAsync();
        await Items.Filter(new() { HasText = "Birds & more? #1" }).ClickAsync();
        await Expect(Page.GetByLabel("Path:")).ToHaveValueAsync(SharedData.FolderPath);

        await Items.Filter(new() { HasText = Shared.Birds.Name }).ClickAsync();
        await Expect(Page.Locator("h1")).ToContainTextAsync(Shared.Birds.Name);
        await Expect(Items).ToHaveCountAsync(5);

        // The address has the full location
        await Page.ReloadAsync();
        await Expect(Items).ToHaveCountAsync(5);

        var up = Page.GetByRole(AriaRole.Button, new() { Name = "UP" });
        await up.ClickAsync();
        await Expect(Page.GetByLabel("Path:")).ToHaveValueAsync(SharedData.FolderPath);
        await Expect(Items).ToHaveCountAsync(1);
        await up.ClickAsync();
        await up.ClickAsync();
        await Expect(up).ToBeDisabledAsync();

        await Page.GoBackAsync();
        await Expect(Page.GetByLabel("Path:")).ToHaveValueAsync("/Animals");
    }

    [Test]
    public async Task PathCanBeEntered()
    {
        await OpenAsync("/");
        await Page.GetByLabel("Path:").FillAsync("Animals/");
        await Page.GetByLabel("Path:").PressAsync("Enter");
        await Expect(Items).ToHaveCountAsync(1);

        await Page.GetByLabel("Path:").FillAsync("/Missing");
        await Page.GetByLabel("Path:").PressAsync("Enter");
        await Expect(Page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Folder not found: /Missing");
    }

    [Test]
    public async Task PagesRememberScrollPosition()
    {
        await OpenAsync($"/?path={SharedData.ManyCollectionsPath}");
        await Expect(Items).ToHaveCountAsync(100);
        await Expect(Page.Locator(".pagination-bar")).ToContainTextAsync("1 / 3");

        var grid = Page.Locator(".media-grid");
        await grid.EvaluateAsync("element => element.scrollTop = 700");
        await Page.WaitForTimeoutAsync(200);

        await Page.GetByLabel("Next page").ClickAsync();
        await Expect(Items.First).ToContainTextAsync("Item 101");
        Assert.That(await grid.EvaluateAsync<int>("element => element.scrollTop"), Is.Zero);

        await Page.GoBackAsync();
        await Expect(Items.First).ToContainTextAsync("Item 001");
        await Page.WaitForFunctionAsync("() => document.querySelector('.media-grid').scrollTop === 700");
    }

    [Test]
    public async Task ThumbnailsAreOnlyLoadedWhenVisible()
    {
        var thumbnails = 0;
        Page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/thumbnail"))
                Interlocked.Increment(ref thumbnails);
        };

        await OpenAsync($"/?collection={Shared.Large.Id}");
        await Expect(Items).ToHaveCountAsync(100);
        await Expect(Page.Locator("img.thumbnail[src]").First).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(500);
        Assert.That(thumbnails, Is.InRange(10, 80));

        await Items.Last.ScrollIntoViewIfNeededAsync();
        await Expect(Items.Last.Locator("img.thumbnail[src]")).ToBeVisibleAsync();
    }

    [Test]
    public async Task VideoThumbnailsPlay()
    {
        await OpenAsync($"/?collection={Shared.Videos.Id}");
        var video = Items.First.Locator("video");
        await Expect(video).ToBeVisibleAsync();
        await Page.WaitForFunctionAsync("() => document.querySelector('video.thumbnail')?.currentTime > 0");
    }

    [Test]
    public async Task EmptyCollectionShowsMessage()
    {
        await OpenAsync($"/?collection={Shared.Empty.Id}");
        await Expect(Page.GetByText("Nothing here")).ToBeVisibleAsync();
    }

    [Test]
    public async Task ChangesOnServerAreShown()
    {
        var folderName = TestData.UniqueName("Live");
        var folder = await Data.CreateFolderAsync(folderName);

        await OpenAsync($"/?path=/{folderName}");
        await Expect(Page.GetByText("Nothing here")).ToBeVisibleAsync();
        await WaitForConnectionAsync();

        await Data.CreateCollectionAsync(TestData.UniqueName("New"), 0, folder);
        await Expect(Items).ToHaveCountAsync(1);
    }

    [Test]
    public async Task LooksRightInBothThemes()
    {
        await OpenAsync("/");
        await Expect(Items.First).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("main");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }
}
