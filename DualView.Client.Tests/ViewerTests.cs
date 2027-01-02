using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ViewerTests : WebTestBase
{
    private ILocator Content => Page.Locator(".view-content");
    private ILocator Info => Page.Locator(".viewer-info");

    [Test]
    public async Task ImagesCanBeBrowsed()
    {
        await OpenAsync($"/?collection={Shared.Birds.Id}");
        await Page.Locator(".media-item").First.ClickAsync();
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");
        await Expect(Page).ToHaveTitleAsync($"DualView - {Shared.Birds.Name} 1.png (1 / 5)");

        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Info).ToHaveTextAsync("64x48 (2 / 5)");
        await Expect(Page).ToHaveURLAsync(new Regex($"/view/{Shared.Birds.MediaIds[1]}\\?collection="));

        // Wraps around
        await Page.Keyboard.PressAsync("ArrowLeft");
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");
        await Page.Keyboard.PressAsync("ArrowLeft");
        await Expect(Info).ToHaveTextAsync("64x48 (5 / 5)");
        await Page.GetByLabel("Next image").ClickAsync();
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");

        await ChooseAsync("View", "Go to last page");
        await Expect(Info).ToHaveTextAsync("64x48 (5 / 5)");
        await ChooseAsync("View", "Go to first page");
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");

        // Browsing isn't in the history
        await Page.GoBackAsync();
        await Expect(Page.Locator("h1")).ToContainTextAsync(Shared.Birds.Name);
    }

    [Test]
    public async Task ImageCanBeZoomedAndMoved()
    {
        await OpenAsync($"/view/{Shared.Birds.MediaIds[0]}");
        await Expect(Info).ToHaveTextAsync("64x48");
        var original = await BoxAsync();

        // The point under the cursor stays in place
        var x = original.X + original.Width / 4;
        var y = original.Y + original.Height / 4;
        await Page.Mouse.MoveAsync(x, y);
        await Page.Mouse.WheelAsync(0, -300);
        await Page.WaitForFunctionAsync("width => document.querySelector('.view-content').getBoundingClientRect()" +
            ".width > width * 1.4", original.Width);
        var zoomed = await BoxAsync();
        Assert.That((x - zoomed.X) / zoomed.Width, Is.EqualTo(0.25).Within(0.01));
        Assert.That((y - zoomed.Y) / zoomed.Height, Is.EqualTo(0.25).Within(0.01));

        foreach (var button in new[] { MouseButton.Middle, MouseButton.Left })
        {
            var before = await BoxAsync();
            await Page.Mouse.MoveAsync(x, y);
            await Page.Mouse.DownAsync(new() { Button = button });
            await Page.Mouse.MoveAsync(x + 60, y + 30, new() { Steps = 5 });
            await Page.Mouse.UpAsync(new() { Button = button });
            var moved = await BoxAsync();
            Assert.That(moved.X - before.X, Is.EqualTo(60).Within(1), button.ToString());
            Assert.That(moved.Y - before.Y, Is.EqualTo(30).Within(1), button.ToString());
        }

        await ChooseAsync("View", "Reset zoom");
        var reset = await BoxAsync();
        Assert.That(reset.Width, Is.EqualTo(original.Width).Within(0.5));
        Assert.That(reset.X, Is.EqualTo(original.X).Within(0.5));

        // Also with a double click
        await Page.Mouse.MoveAsync(x, y);
        await Page.Mouse.WheelAsync(0, -300);
        await Page.Mouse.DblClickAsync(x, y);
        Assert.That((await BoxAsync()).Width, Is.EqualTo(original.Width).Within(0.5));
    }

    [Test]
    public async Task VideosPlayAndUnsupportedOnesCanBeDownloaded()
    {
        await OpenAsync($"/view/{Shared.Videos.MediaIds[0]}?collection={Shared.Videos.Id}");
        await Expect(Info).ToContainTextAsync("(1 / 3)");
        await Page.WaitForFunctionAsync("() => document.querySelector('video.view-content')?.currentTime > 0");

        // An image between the videos needs a different element
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Page.Locator("img.view-content")).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Page.GetByText("The browser can't show this file (MKV)")).ToBeVisibleAsync();
        await Expect(Info).ToHaveTextAsync("No image loaded (3 / 3)");
        var download = await Page.RunAndWaitForDownloadAsync(() =>
            Page.Locator(".media-view").GetByText("Download").ClickAsync());
        Assert.That(download.SuggestedFilename, Is.EqualTo("unplayable.mkv"));

        await Page.Keyboard.PressAsync("ArrowLeft");
        await Expect(Info).ToHaveTextAsync("64x48 (2 / 3)");
    }

    [Test]
    public async Task ImageCanBeExported()
    {
        await OpenAsync($"/view/{Shared.Birds.MediaIds[0]}");
        await Expect(Info).ToHaveTextAsync("64x48");
        await Page.GetByRole(AriaRole.Button, new() { Name = "File" }).ClickAsync();
        var item = Page.Locator("a[role=menuitem]", new() { HasText = "Export..." });
        var download = await Page.RunAndWaitForDownloadAsync(() => item.ClickAsync());
        Assert.That(download.SuggestedFilename, Is.EqualTo($"{Shared.Birds.Name} 1.png"));
    }

    [Test]
    public async Task ImageCanBeDeletedAndRestored()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Deleting"), 3);
        await OpenAsync($"/view/{collection.MediaIds[1]}?collection={collection.Id}");
        await Expect(Info).ToHaveTextAsync("64x48 (2 / 3)");

        await ChooseAsync("Image", "Delete this");
        await Expect(Info).ToHaveTextAsync("DELETED");
        Assert.That((await Server.Database.GetConfiguredMediaAsync(collection.MediaIds[1], false))!.IsDeleted);

        await ChooseAsync("Image", "Restore this");
        await Expect(Info).ToContainTextAsync("64x48");
        Assert.That((await Server.Database.GetConfiguredMediaAsync(collection.MediaIds[1], false))!.IsDeleted,
            Is.False);
    }

    [Test]
    public async Task OverlayStaysOnBrowsedImage()
    {
        await OpenAsync($"/collection/{Shared.Birds.Id}");
        await Page.Locator(".media-item").First.DblClickAsync();
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");

        for (var i = 2; i <= 4; ++i)
        {
            await Page.Keyboard.PressAsync("ArrowRight");
            await Expect(Info).ToHaveTextAsync($"64x48 ({i} / 5)");

            // The title and other information update after the image, and that must not change the image
            await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await Page.WaitForTimeoutAsync(500);
            await Expect(Info).ToHaveTextAsync($"64x48 ({i} / 5)");
            await Expect(Dialog.Locator("h2")).ToContainTextAsync($"({i} / 5)");
        }
    }

    [Test]
    public async Task PositionIsKeptWhenImageIsRemoved()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Removing"), 4);
        await OpenAsync($"/view/{collection.MediaIds[1]}?collection={collection.Id}");
        await Expect(Info).ToHaveTextAsync("64x48 (2 / 4)");
        await Server.Database.RemoveMediaFromCollectionAsync(collection.Id, [collection.MediaIds[1]]);

        // The next one has now taken the place of the removed one
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Info).ToHaveTextAsync("64x48 (2 / 3)");
        await Expect(Page).ToHaveURLAsync(new Regex($"/view/{collection.MediaIds[2]}\\?"));
    }

    [Test]
    public async Task ToolsWork()
    {
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        var tag = TestData.UniqueName("viewer tag").ToLowerInvariant();
        await Server.Database.CreateTagAsync(tag, TagCategory.DescribeCharacterObject);
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Tools"), 1);
        var id = collection.MediaIds[0];

        await OpenAsync($"/view/{id}");
        await Expect(Info).ToHaveTextAsync("64x48");

        await ChooseAsync("Image", "Copy ID");
        await Page.WaitForFunctionAsync("async id => await navigator.clipboard.readText() === id", id.ToString());

        await ChooseAsync("Tools", "Get Info");
        await Expect(Dialog).ToContainTextAsync($"Id: {id}");
        await Expect(Dialog).ToContainTextAsync("Dimensions: 64x48");
        await Page.Keyboard.PressAsync("Escape");

        await ChooseAsync("Tools", "Redetect Type");
        await Expect(Dialog).ToContainTextAsync("already correct");
        await Page.Keyboard.PressAsync("Escape");

        await ChooseAsync("Tools", "Edit Tags");
        await Dialog.GetByLabel("New tag").FillAsync(tag);
        await Dialog.GetByLabel("New tag").PressAsync("Enter");
        await Expect(Dialog.Locator(".tag-name")).ToHaveTextAsync([tag]);

        // The arrow keys must not browse while a dialog is open
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page.Locator(".viewer-tags")).ToHaveTextAsync(tag);

        await ChooseAsync("Image", "Send to import");
        await WaitUntilAsync(async () => (await Server.Database.GetUploadSectionsAsync())
            .Any(s => s.Media.Any(m => m.Id == id)));
        await ChooseAsync("File", "Refresh");
        await Expect(Info).ToHaveTextAsync("64x48");
    }

    [Test]
    public async Task CollectionsContainingImageCanBeShownAndOpened()
    {
        var first = await Data.CreateCollectionAsync(TestData.UniqueName("First Collection"), 1);
        var second = await Data.CreateCollectionAsync(TestData.UniqueName("Second Collection"), 1);
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Standalone"), 1);
        var mediaId = first.MediaIds[0];

        await Server.Database.AddMediaToCollection([mediaId,], second.Id, 2);

        // From the viewer page, both collections are listed and clicking one opens it
        await OpenAsync($"/view/{mediaId}");
        await Expect(Info).ToHaveTextAsync("64x48");
        await ChooseAsync("Image", "Show collections this is in");
        await Expect(Dialog.Locator(".media-item")).ToHaveCountAsync(2);
        await Expect(Dialog).ToContainTextAsync(first.Name);
        await Expect(Dialog).ToContainTextAsync(second.Name);

        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
        await Page.SetViewportSizeAsync(1280, 800);

        await Dialog.Locator(".media-item", new() { HasText = second.Name }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/collection/{second.Id}$"));
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("h1")).ToHaveTextAsync(second.Name);

        // From the viewer overlay on a collection page, opening another collection closes both dialogs
        await Page.Locator(".media-item", new() { HasText = $"{first.Name} 1.png" }).DblClickAsync();
        await Expect(Info).ToContainTextAsync("64x48");
        await ChooseAsync("Image", "Show collections this is in");
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(2);

        await Dialog.Locator(".media-item", new() { HasText = first.Name }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/collection/{first.Id}$"));
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("h1")).ToHaveTextAsync(first.Name);

        // An image not in any collection shows an empty message
        await OpenAsync($"/view/{section.MediaIds[0]}");
        await Expect(Info).ToHaveTextAsync("64x48");
        await ChooseAsync("Image", "Show collections this is in");
        await Expect(Dialog).ToContainTextAsync("This image is not in any collection.");
    }

    [Test]
    public async Task MissingMediaShowsMessage()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/view/99999999");
        await Expect(Page.GetByText("Media not found")).ToBeVisibleAsync();
    }

    [Test]
    public async Task LooksRight()
    {
        await OpenAsync($"/view/{Shared.Birds.MediaIds[0]}?collection={Shared.Birds.Id}");
        await Expect(Info).ToHaveTextAsync("64x48 (1 / 5)");
        await SaveAllScreenshotsAsync("viewer");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private async Task ChooseAsync(string menu, string item)
    {
        await Page.GetByRole(AriaRole.Button, new() { Name = menu, Exact = true }).ClickAsync();
        await Page.Locator(".menu:popover-open").GetByText(item, new() { Exact = true }).ClickAsync();
    }

    private async Task<LocatorBoundingBoxResult> BoxAsync()
    {
        return await Content.BoundingBoxAsync() ?? throw new Exception("Not visible");
    }
}
