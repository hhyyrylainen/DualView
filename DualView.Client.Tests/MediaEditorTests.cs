using System.Collections.Concurrent;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class MediaEditorTests : WebTestBase
{
    private const int ImageWidth = 200;
    private const int ImageHeight = 100;
    private const string PreviewRequests = "**/previewChanges";

    private ILocator Content => Page.Locator(".view-content");
    private ILocator Stats => Page.Locator(".stats");
    private ILocator SaveButton => Page.GetByRole(AriaRole.Button, new() { Name = "Save" });
    private ILocator RevertButton => Page.GetByRole(AriaRole.Button, new() { Name = "Revert Changes" });
    private ILocator MouseCropButton => Page.GetByRole(AriaRole.Button, new() { Name = "Mouse Crop Mode" });

    [Test]
    public async Task CropCanBeWrittenAndSaved()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        await Expect(Stats).ToHaveTextAsync("200x100");
        await Expect(SaveButton).ToBeDisabledAsync();
        await Expect(RevertButton).ToBeDisabledAsync();

        await Field("Left").FillAsync("50");
        await AssertPreviewAsync(150, 100, 50, 0);

        // Right is calculated from the full width, so it does nothing until it is more than the left crop
        await Field("Right").FillAsync("20");
        await Field("Top").FillAsync("10");
        await AssertPreviewAsync(150, 90, 50, 10);
        await Field("Right").FillAsync("120");
        await Field("Bottom").FillAsync("40");
        await AssertPreviewAsync(80, 60, 50, 10);
        await AssertSavedAsync(id, 0, 0, 0, 0);

        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToBeDisabledAsync();
        await AssertSavedAsync(id, 50, 10, 120, 40);
        await AssertPreviewAsync(80, 60, 50, 10);

        // The viewer shows the same as the preview
        await OpenAsync($"/view/{id}");
        await Expect(Page.Locator(".viewer-info")).ToHaveTextAsync("80x60");

        await OpenEditorAsync(id);
        await AssertFieldsAsync(50, 10, 120, 40);
        await Expect(Stats).ToHaveTextAsync(new Regex(@"200x100\s*After cropping: 80x60"));
        await Expect(SaveButton).ToBeDisabledAsync();
    }

    [Test]
    public async Task FieldsOnlyAcceptValidNumbers()
    {
        await OpenEditorAsync(await CreateImageAsync());

        await Field("Left").FillAsync("500");
        await Expect(Slider("Left")).ToHaveValueAsync("199");
        await Field("Left").BlurAsync();
        await Expect(Field("Left")).ToHaveValueAsync("199");
        await AssertPreviewAsync(1, 100, 199, 0);

        // Emptying the field to write something else doesn't change anything
        await Field("Left").FillAsync("30");
        await Field("Left").FillAsync("");
        await Expect(Slider("Left")).ToHaveValueAsync("30");
        await Expect(Field("Left")).ToHaveValueAsync("");
        await Field("Left").BlurAsync();
        await Expect(Field("Left")).ToHaveValueAsync("30");

        await Field("Top").FillAsync("-5");
        await Field("Top").BlurAsync();
        await Expect(Field("Top")).ToHaveValueAsync("0");

        await Slider("Bottom").FillAsync("25");
        await Expect(Field("Bottom")).ToHaveValueAsync("25");
        await AssertPreviewAsync(170, 75, 30, 0);
    }

    [Test]
    public async Task CropCanBeSelectedWithTwoClicks()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        await MouseCropButton.ClickAsync();
        await Expect(MouseCropButton).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();

        await MoveToAsync(150, 80);
        await Expect(Page.Locator(".crosshair-horizontal")).ToBeVisibleAsync();
        await Expect(Page.Locator(".crosshair-vertical")).ToBeVisibleAsync();
        await ClickAtAsync(150, 80);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();

        // The corners can be selected in any order
        await AssertLineWidthAsync();
        await AssertBoxFollowsAsync(100, 60, 100, 60, 50, 20);
        await AssertBoxFollowsAsync(170, 90, 150, 80, 20, 10);
        await AssertBoxFollowsAsync(40, 20, 40, 20, 110, 60);
        await AssertLineWidthAsync();
        await SaveScreenshotAsync("selection");
        await ClickAtAsync(40, 20);

        await Expect(MouseCropButton).ToHaveAttributeAsync("aria-pressed", "false");
        await Expect(Page.Locator(".box-line, .crosshair")).ToHaveCountAsync(0);
        await AssertPreviewAsync(110, 60, 40, 20);
        await AssertFieldsAsync(40, 20, 90, 40);

        // Without the mode clicks don't do anything
        await Content.ClickAsync();
        await AssertFieldsAsync(40, 20, 90, 40);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToBeDisabledAsync();
        await AssertSavedAsync(id, 40, 20, 90, 40);
    }

    [Test]
    public async Task MouseCropModeShowsFullImageFirst()
    {
        var id = await CreateImageAsync();
        await SaveOnServerAsync(id, 100, 50, 0, 0);
        await OpenEditorAsync(id);
        await AssertPreviewAsync(100, 50, 100, 50);

        // Clicks on the still visible cropped image are ignored
        var allowResponse = new TaskCompletionSource();
        await Page.RouteAsync(PreviewRequests, async route =>
        {
            await allowResponse.Task;
            await route.ContinueAsync();
        });
        await MouseCropButton.ClickAsync();
        await AssertFieldsAsync(0, 0, 0, 0);
        await Expect(Page.Locator(".preview-status")).ToHaveTextAsync("Loading...");
        await Content.ClickAsync();
        allowResponse.SetResult();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();
        await AssertPreviewAsync(200, 100, 0, 0);

        // Turning the mode off forgets the first corner
        await ClickAtAsync(20, 20);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();
        await MouseCropButton.ClickAsync();
        await Expect(Page.Locator(".preview-status")).ToHaveCountAsync(0);
        await MouseCropButton.ClickAsync();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();

        // Writing a value ends the mode, as the full image isn't visible anymore
        await Field("Left").FillAsync("10");
        await Expect(MouseCropButton).ToHaveAttributeAsync("aria-pressed", "false");
        await AssertPreviewAsync(190, 100, 10, 0);

        await RevertButton.ClickAsync();
        await AssertFieldsAsync(100, 50, 0, 0);
        await AssertSavedAsync(id, 100, 50, 0, 0);
    }

    [Test]
    public async Task SelectionWorksWhenZoomedAndWithLargeImages()
    {
        const int width = 3000;
        const int height = 2000;
        await OpenEditorAsync(await CreateImageAsync(width, height));
        await MouseCropButton.ClickAsync();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();
        await ClickAtAsync(1500, 1000, width, height);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();
        await AssertLineWidthAsync();
        await MoveUntilAsync(1800, 1200, "width", new Regex("^(29|30)[0-9]$"), width, height);
        await AssertLineWidthAsync();

        // The point under the mouse stays the same
        await Page.Mouse.WheelAsync(0, -300);
        await AssertLineWidthAsync();
        await Expect(Page.Locator(".box-line")).ToHaveAttributeAsync("width", new Regex("^(29|30)[0-9]$"));
        await SaveScreenshotAsync("zoomed");
        await Page.Mouse.DownAsync();
        await Page.Mouse.UpAsync();
        await Expect(Stats).ToContainTextAsync(new Regex("After cropping: (29|30)[0-9]x(19|20)[0-9]$"));
    }

    [Test]
    public async Task SelectionWithoutSizeLeavesOnePixel()
    {
        await OpenEditorAsync(await CreateImageAsync());
        await MouseCropButton.ClickAsync();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();
        await ClickAtAsync(60, 30);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();
        await ClickAtAsync(60, 30);
        await AssertPreviewAsync(1, 1, 60, 30);
    }

    [Test]
    public async Task PreviewsAreLimitedAndOutdatedOnesCanceled()
    {
        await OpenEditorAsync(await CreateImageAsync());
        await Page.WaitForTimeoutAsync(600);

        var requests = new ConcurrentQueue<DateTime>();
        var canceled = new ConcurrentQueue<string>();
        Page.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/previewChanges"))
                requests.Enqueue(DateTime.UtcNow);
        };
        Page.RequestFailed += (_, request) => canceled.Enqueue(request.Url);

        for (var i = 1; i <= 40; ++i)
            await Slider("Left").FillAsync(i.ToString());

        await AssertPreviewAsync(160, 100, 40, 0);
        var times = requests.ToArray();
        Assert.That(times, Has.Length.LessThan(20));

        for (var i = 1; i < times.Length; ++i)
            Assert.That((times[i] - times[i - 1]).TotalMilliseconds, Is.GreaterThan(400));

        // A slow response for an old value never replaces a newer one
        canceled.Clear();
        var firstReceived = new TaskCompletionSource();
        await Page.RouteAsync(PreviewRequests, route =>
        {
            // The first one never gets a response
            if (firstReceived.TrySetResult())
                return Task.CompletedTask;

            return route.ContinueAsync();
        });
        await Slider("Left").FillAsync("70");
        await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Slider("Left").FillAsync("90");
        await AssertPreviewAsync(110, 100, 90, 0);
        await WaitUntilAsync(() => canceled.Count == 1);
    }

    [Test]
    public async Task ChangesCanBeReverted()
    {
        var id = await CreateImageAsync();
        await SaveOnServerAsync(id, 10, 0, 0, 0);
        await OpenEditorAsync(id);
        await AssertFieldsAsync(10, 0, 0, 0);
        await Field("Left").FillAsync("80");
        await Field("Bottom").FillAsync("30");
        await AssertPreviewAsync(120, 70, 80, 0);

        await RevertButton.ClickAsync();
        await AssertFieldsAsync(10, 0, 0, 0);
        await AssertPreviewAsync(190, 100, 10, 0);
        await Expect(RevertButton).ToBeDisabledAsync();
        await Expect(SaveButton).ToBeDisabledAsync();
        await AssertSavedAsync(id, 10, 0, 0, 0);
    }

    [Test]
    public async Task LeavingWithChangesAsks()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        var home = Page.Locator(".app-header").GetByRole(AriaRole.Link, new() { Name = "Tags" });

        await Field("Left").FillAsync("80");
        await home.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Discard unsaved changes?");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page).ToHaveURLAsync(new Regex($"/edit/{id}$"));
        await AssertFieldsAsync(80, 0, 0, 0);

        // The browser asks by itself when leaving the whole app
        var browserDialog = new TaskCompletionSource<string>();
        Page.Dialog += async (_, dialog) =>
        {
            browserDialog.TrySetResult(dialog.Type);
            await dialog.DismissAsync();
        };
        await Page.EvaluateAsync("() => { setTimeout(() => location.reload(), 0); }");
        Assert.That(await browserDialog.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo("beforeunload"));
        await AssertFieldsAsync(80, 0, 0, 0);

        await home.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Page).Not.ToHaveURLAsync(new Regex("/edit/"));
        await AssertSavedAsync(id, 0, 0, 0, 0);
    }

    [Test]
    public async Task LeavingWithoutChangesDoesNotAsk()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);

        // Going back to the original value isn't a change
        await Field("Left").FillAsync("80");
        await Field("Left").FillAsync("0");
        await Expect(SaveButton).ToBeDisabledAsync();
        await Page.Locator(".app-header").GetByRole(AriaRole.Link, new() { Name = "Tags" }).ClickAsync();
        await Expect(Page).Not.ToHaveURLAsync(new Regex("/edit/"));
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task DeletedMediaCannotBeEdited()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        await WaitForConnectionAsync();
        await Field("Left").FillAsync("80");
        await AssertPreviewAsync(120, 100, 80, 0);

        await Server.Database.DeleteMediaAsync(id);
        await Expect(Page.Locator("h1")).ToHaveTextAsync("Cannot edit a deleted media");
        await Expect(SaveButton).ToHaveCountAsync(0);

        // The changes are still there if it is restored
        await Server.Database.RestoreMediaAsync(id);
        await AssertPreviewAsync(120, 100, 80, 0);
        await AssertFieldsAsync(80, 0, 0, 0);

        await Server.Database.DeleteMediaAsync(id);
        await OpenTabAndCheckDeletedAsync(id);
    }

    [Test]
    public async Task MissingMediaIsReported()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/edit/99999999");
        await Expect(Page.Locator("h1")).ToHaveTextAsync("Media not found");
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ChangesElsewhereDoNotReplaceUnsavedOnes()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        await WaitForConnectionAsync();
        var message = Page.GetByText("The crop was changed elsewhere");

        await SaveOnServerAsync(id, 20, 0, 0, 0);
        await AssertFieldsAsync(20, 0, 0, 0);
        await AssertPreviewAsync(180, 100, 20, 0);
        await Expect(message).ToHaveCountAsync(0);

        await Field("Top").FillAsync("30");
        await SaveOnServerAsync(id, 60, 0, 0, 0);
        await Expect(message).ToBeVisibleAsync();
        await AssertFieldsAsync(20, 30, 0, 0);

        await RevertButton.ClickAsync();
        await AssertFieldsAsync(60, 0, 0, 0);
        await Expect(message).ToHaveCountAsync(0);

        // The update caused by saving here isn't reported
        await Field("Top").FillAsync("30");
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToBeDisabledAsync();
        await Field("Top").FillAsync("35");
        await Page.WaitForTimeoutAsync(500);
        await Expect(message).ToHaveCountAsync(0);
        await AssertFieldsAsync(60, 35, 0, 0);
        await AssertSavedAsync(id, 60, 30, 0, 0);
    }

    [Test]
    public async Task ChangesElsewhereDoNotInterruptSelecting()
    {
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);
        await WaitForConnectionAsync();
        await MouseCropButton.ClickAsync();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();
        await ClickAtAsync(40, 20);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();

        await SaveOnServerAsync(id, 60, 0, 0, 0);
        await Expect(Page.GetByText("The crop was changed elsewhere")).ToBeVisibleAsync();
        await ClickAtAsync(150, 80);
        await AssertFieldsAsync(40, 20, 90, 40);
        await AssertPreviewAsync(110, 60, 40, 20);
    }

    [Test]
    public async Task FailuresAreShown()
    {
        AllowBrowserErrors = true;
        var id = await CreateImageAsync();
        await OpenEditorAsync(id);

        await Page.RouteAsync(PreviewRequests, route => route.FulfillAsync(new() { Status = 500 }));
        await Field("Left").FillAsync("40");
        await Expect(Dialog).ToContainTextAsync("Failed to load media preview with changes");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);
        await Page.UnrouteAsync(PreviewRequests);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Retry" }).ClickAsync();
        await AssertPreviewAsync(160, 100, 40, 0);
        await Expect(Page.Locator(".preview-status")).ToHaveCountAsync(0);

        // Only saving uses PUT
        var address = new Regex($"/api/v1/media/{id}$", RegexOptions.IgnoreCase);
        await Page.RouteAsync(address, route => route.Request.Method == "PUT" ?
            route.FulfillAsync(new() { Status = 500 }) :
            route.ContinueAsync());
        await SaveButton.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to save media changes");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);
        await AssertFieldsAsync(40, 0, 0, 0);
        await Expect(SaveButton).ToBeEnabledAsync();
        await AssertSavedAsync(id, 0, 0, 0, 0);

        await Page.UnrouteAsync(address);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToBeDisabledAsync();
        await AssertSavedAsync(id, 40, 0, 0, 0);
    }

    [Test]
    public async Task VideosAreShownWithoutCropping()
    {
        await OpenAsync($"/edit/{Shared.Videos.MediaIds[0]}");
        await Page.WaitForFunctionAsync("() => document.querySelector('video.view-content')?.currentTime > 0");
        await Expect(Page.GetByText("Cropping videos is not supported yet")).ToBeVisibleAsync();
        await Expect(Stats).ToContainTextAsync("160x120 10 frames @ 10 FPS");
        await Expect(MouseCropButton).ToHaveCountAsync(0);
    }

    [Test]
    public async Task AddressChangeShowsOtherMedia()
    {
        var first = await CreateImageAsync();
        var second = await CreateImageAsync(80, 40);
        await OpenAsync($"/view/{first}");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Image", Exact = true }).ClickAsync();
        await Page.Locator("a[role=menuitem]", new() { HasText = "Edit This..." }).ClickAsync();
        await AssertPreviewAsync(200, 100, 0, 0);
        await Field("Left").FillAsync("10");

        await Page.EvaluateAsync("address => Blazor.navigateTo(address)", $"/edit/{second}");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Stats).ToHaveTextAsync("80x40");
        await AssertFieldsAsync(0, 0, 0, 0);
        await Expect(Slider("Left")).ToHaveAttributeAsync("max", "79");
    }

    [Test]
    public async Task PageFitsInNarrowWindow()
    {
        var id = await CreateImageAsync(600, 400);
        await OpenEditorAsync(id);
        await SaveAllScreenshotsAsync("full");
        await Field("Left").FillAsync("100");
        await Field("Bottom").FillAsync("150");
        await Expect(Stats).ToContainTextAsync("After cropping: 500x250");
        await SaveAllScreenshotsAsync("cropped");

        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
        await MouseCropButton.ClickAsync();
        await Expect(Page.GetByText("Click the first corner")).ToBeVisibleAsync();
        await ClickAtAsync(150, 100, 600, 400);
        await Expect(Page.GetByText("Click the opposite corner")).ToBeVisibleAsync();
        await AssertLineWidthAsync();
        await MoveToAsync(450, 300, 600, 400);
        await SaveAllScreenshotsAsync("selecting");
        await SaveOnServerAsync(id, 5, 0, 0, 0);
        await Expect(Page.GetByText("The crop was changed elsewhere")).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("changed");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private async Task<long> CreateImageAsync(int width = ImageWidth, int height = ImageHeight)
    {
        var name = TestData.UniqueName("Editing");
        var collection = await Data.CreateCollectionFromFilesAsync(name,
            [($"{name}.png", Data.CreateUniqueImage(width, height))]);
        return collection.MediaIds[0];
    }

    private async Task OpenEditorAsync(long id)
    {
        await OpenAsync($"/edit/{id}");
        await Page.WaitForFunctionAsync("() => document.querySelector('.view-stage[data-ready]')");
    }

    private async Task OpenTabAndCheckDeletedAsync(long id)
    {
        var tab = await OpenTabAsync($"/edit/{id}");
        await Expect(tab.Locator("h1")).ToHaveTextAsync("Cannot edit a deleted media");
        await Expect(tab.Locator(".editor")).ToHaveCountAsync(0);
    }

    private ILocator Field(string name)
    {
        return Page.GetByLabel(name, new() { Exact = true });
    }

    private ILocator Slider(string name)
    {
        return Page.GetByLabel($"{name} slider");
    }

    private async Task AssertFieldsAsync(int left, int top, int right, int bottom)
    {
        foreach (var (name, value) in new[] { ("Left", left), ("Top", top), ("Right", right), ("Bottom", bottom) })
        {
            await Expect(Field(name)).ToHaveValueAsync(value.ToString());
            await Expect(Slider(name)).ToHaveValueAsync(value.ToString());
        }
    }

    /// <summary>
    ///   Waits until the shown image has the right size and its top left corner is from the right place. The colours of
    ///   the test images depend on the position.
    /// </summary>
    private async Task AssertPreviewAsync(int width, int height, int left, int top)
    {
        // The first pixel of the whole image has a special colour
        const string script = """
            ([width, height, red, green]) => {
                const image = document.querySelector("img.view-content");
                if (!image?.complete || image.naturalWidth !== width || image.naturalHeight !== height)
                    return false;

                if (red === 0 && green === 0)
                    return true;

                const canvas = document.createElement("canvas");
                canvas.width = width;
                canvas.height = height;
                const context = canvas.getContext("2d");
                context.drawImage(image, 0, 0);
                const [r, g] = context.getImageData(0, 0, 1, 1).data;
                return Math.abs(r - red) <= 1 && (red === 0 || Math.abs(g - green) <= 1);
            }
            """;

        await Page.WaitForFunctionAsync(script,
            new[] { width, height, left * 255 / ImageWidth, top * 255 / ImageHeight });
    }

    private async Task AssertSavedAsync(long id, int left, int top, int right, int bottom)
    {
        // The button is disabled already while saving, so this may need to wait
        await WaitUntilAsync(async () =>
        {
            var media = (await Server.Database.GetConfiguredMediaAsync(id, false))!;
            return (media.CropLeft, media.CropTop, media.CropRight, media.CropBottom) == (left, top, right, bottom);
        });
    }

    private async Task SaveOnServerAsync(long id, int left, int top, int right, int bottom)
    {
        ConfiguredMediaDTO media = (await Server.Database.GetConfiguredMediaAsync(id, false))!;
        media.CropLeft = left;
        media.CropTop = top;
        media.CropRight = right;
        media.CropBottom = bottom;
        await Server.Database.SaveConfiguredMediaAsync(media);
    }

    /// <summary>
    ///   Moves the mouse to a pixel of the image
    /// </summary>
    private async Task MoveToAsync(int x, int y, int width = ImageWidth, int height = ImageHeight)
    {
        var box = await Content.BoundingBoxAsync() ?? throw new Exception("No image");
        await Page.Mouse.MoveAsync(box.X + box.Width * x / width, box.Y + box.Height * y / height);
    }

    private async Task ClickAtAsync(int x, int y, int width = ImageWidth, int height = ImageHeight)
    {
        await MoveToAsync(x, y, width, height);
        await Page.Mouse.DownAsync();
        await Page.Mouse.UpAsync();
    }

    /// <summary>
    ///   Checks that the selection box has 2 pixels wide lines on the screen
    /// </summary>
    private async Task AssertLineWidthAsync()
    {
        await Page.WaitForFunctionAsync("""
            () => {
                const line = document.querySelector(".box-line");
                const svg = line.ownerSVGElement;
                const scale = svg.getBoundingClientRect().width / svg.viewBox.baseVal.width;
                return Math.abs(parseFloat(getComputedStyle(line).strokeWidth) * scale - 2) < 0.05;
            }
            """);
    }

    /// <summary>
    ///   Moves the mouse until the selection box follows it, which starts slightly after the box is visible
    /// </summary>
    private async Task MoveUntilAsync(int x, int y, string attribute, Regex value, int width = ImageWidth,
        int height = ImageHeight)
    {
        await Expect(async () =>
        {
            await MoveToAsync(x - 1, y, width, height);
            await MoveToAsync(x, y, width, height);
            await Expect(Page.Locator(".box-line")).ToHaveAttributeAsync(attribute, value, new() { Timeout = 200 });
        }).ToPassAsync(new() { Timeout = 5000 });
    }

    private async Task AssertBoxFollowsAsync(int mouseX, int mouseY, int x, int y, int width, int height)
    {
        await MoveUntilAsync(mouseX, mouseY, "x", new Regex($"^{x}$"));

        foreach (var (name, value) in new[] { ("x", x), ("y", y), ("width", width), ("height", height) })
            await Expect(Page.Locator(".box-line")).ToHaveAttributeAsync(name, value.ToString());
    }
}
