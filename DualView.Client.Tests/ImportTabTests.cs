using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the list of import sections. Has its own server as only one section can be active at a time.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ImportTabTests : WebTestBase
{
    private TestServer server = null!;

    protected override TestServer Server => server;

    private ILocator Sections => Page.Locator(".import-section");
    private ILocator RecentNames => Page.Locator(".recent-name");
    private ILocator SearchInput => Page.GetByLabel("Search or create section");
    private ILocator TargetNewSection => Page.GetByLabel("Target new section");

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

    [SetUp]
    public async Task RemoveSections()
    {
        foreach (var section in await Server.Database.GetUploadSectionsAsync())
            await Server.Database.DeleteUploadSectionAsync(section.Id);
    }

    [Test]
    public async Task SectionsCanBeSearchedAndCreated()
    {
        await OpenAsync("/import");
        await Expect(Page.GetByText("There are no import sections")).ToBeVisibleAsync();

        var first = TestData.UniqueName("Lions");
        var second = TestData.UniqueName("Tigers");
        await SearchInput.FillAsync(first);
        await SearchInput.PressAsync("Enter");
        await Expect(GetSection(first).GetByLabel("Active")).ToBeCheckedAsync();

        await SearchInput.FillAsync(second);
        await SearchInput.PressAsync("Enter");
        await Expect(GetSection(second).GetByLabel("Active")).ToBeCheckedAsync();
        await Expect(GetSection(first).GetByLabel("Active")).Not.ToBeCheckedAsync();
        await Expect(Sections).ToHaveCountAsync(2);

        // Newest first, and also in the recent names, which are filtered
        await Expect(Sections.First).ToHaveAttributeAsync("aria-label", $"Import section {second}");
        await Expect(RecentNames).ToHaveTextAsync([second]);
        await SearchInput.FillAsync(first.ToUpperInvariant()[..^4]);
        await Expect(RecentNames).ToHaveTextAsync([first]);

        // An existing section is activated instead of creating a new one
        await RecentNames.First.ClickAsync();
        await Expect(GetSection(first).GetByLabel("Active")).ToBeCheckedAsync();
        await Expect(GetSection(second).GetByLabel("Active")).Not.ToBeCheckedAsync();
        await Expect(Sections).ToHaveCountAsync(2);
    }

    [Test]
    public async Task RecentNamesFollowChanges()
    {
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Original"), 1);
        await OpenAsync("/import");
        await Expect(RecentNames.Filter(new() { HasText = section.Name })).ToHaveCountAsync(1);

        var newName = TestData.UniqueName("Renamed");
        await GetSection(section.Name).GetByLabel("Collection name").FillAsync(newName);
        await Expect(RecentNames.Filter(new() { HasText = newName })).ToHaveCountAsync(1);
        await Expect(RecentNames.Filter(new() { HasText = section.Name })).ToHaveCountAsync(0);

        // Stays in the list after everything is imported and the section is gone
        await Page.GetByRole(AriaRole.Button, new() { Name = "Import", Exact = true }).ClickAsync();
        await Expect(Sections).ToHaveCountAsync(0);
        await Expect(RecentNames.Filter(new() { HasText = newName })).ToHaveCountAsync(1);
        await RecentNames.Filter(new() { HasText = newName }).ClickAsync();
        await Expect(Sections).ToHaveCountAsync(1);
    }

    [Test]
    public async Task ActiveSectionAndTargetingNewOne()
    {
        var first = await Data.CreateSectionAsync(TestData.UniqueName("First"), 1);
        var second = await Data.CreateSectionAsync(TestData.UniqueName("Second"), 1);
        await Server.Database.SetUploadSectionActiveAsync(first.Id);
        await OpenAsync("/import");
        await WaitForConnectionAsync();
        var firstActive = GetSection(first.Name).GetByLabel("Active");
        var secondActive = GetSection(second.Name).GetByLabel("Active");
        await Expect(firstActive).ToBeCheckedAsync();

        await secondActive.CheckAsync();
        await Expect(firstActive).Not.ToBeCheckedAsync();
        await WaitUntilAsync(async () => await GetActiveAsync() == second.Id);

        await TargetNewSection.CheckAsync();
        await Expect(secondActive).Not.ToBeCheckedAsync();
        await WaitUntilAsync(async () => await GetActiveAsync() == null);
        await Expect(TargetNewSection).ToBeCheckedAsync();

        // Changed elsewhere
        await Server.Database.SetUploadSectionActiveAsync(first.Id);
        await Expect(firstActive).ToBeCheckedAsync();
        await Expect(TargetNewSection).Not.ToBeCheckedAsync();
        await firstActive.UncheckAsync();
        await WaitUntilAsync(async () => await GetActiveAsync() == null);

        // Sending images creates a new section, which becomes the active one
        await TargetNewSection.CheckAsync();
        await Server.Database.AddMediaToActiveUploadSectionAsync([first.MediaIds[0], second.MediaIds[0]]);
        await Expect(Sections).ToHaveCountAsync(3);
        await Expect(Sections.First.GetByLabel("Active")).ToBeCheckedAsync();
        await Expect(Sections.First.Locator(".image-count")).ToHaveTextAsync("Images: 2 (0 selected)");
        await Expect(TargetNewSection).Not.ToBeCheckedAsync();
    }

    [Test]
    public async Task SectionCanBeClonedAndCollapsed()
    {
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Cloning"), 2);
        await OpenAsync("/import");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Clone" }).ClickAsync();
        await Expect(Sections).ToHaveCountAsync(2);
        await Expect(Sections.First.Locator(".image-count")).ToHaveTextAsync("Images: 2 (0 selected)");
        await Expect(Sections.First.GetByLabel("Collection name")).ToHaveValueAsync(section.Name);

        await Sections.First.GetByText("Collapse").ClickAsync();
        await Expect(Sections.First.GetByText("Clone")).ToBeHiddenAsync();
        await Expect(Sections.Last.GetByText("Clone")).ToBeVisibleAsync();
        await Expect(Sections.First.GetByLabel("Collection name")).ToBeVisibleAsync();
        await Sections.First.GetByText("Images", new() { Exact = true }).ClickAsync();
        await Expect(Sections.First.Locator(".images-grid .media-item")).ToHaveCountAsync(2);
    }

    [Test]
    public async Task SectionCanBePoppedOut()
    {
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Popping"), 2);
        await OpenAsync("/import");
        var popup = await Page.RunAndWaitForPopupAsync(() => Page.GetByText("Pop Out").ClickAsync());
        await Expect(popup).ToHaveURLAsync(new Regex($"/import/section/{section.Id}$"));
        await WaitForConnectionAsync(popup);
        await WaitForConnectionAsync();

        // Both show the same state
        var newName = TestData.UniqueName("Popped");
        await popup.GetByLabel("Collection name").FillAsync(newName);
        await Expect(GetSection(newName)).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Button, new() { Name = "DELETE", Exact = true }).ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Expect(Sections).ToHaveCountAsync(0);
        await Expect(popup.GetByText("This import section doesn't exist.")).ToBeVisibleAsync();
    }

    [Test]
    public async Task ImagesCanBeDraggedBetweenSections()
    {
        var target = await Data.CreateSectionAsync(TestData.UniqueName("Target"), 2);
        var source = await Data.CreateSectionAsync(TestData.UniqueName("Source"), 4);
        await Page.SetViewportSizeAsync(1280, 1200);
        await OpenAsync("/import");
        await ShowImagesAsync(source);
        await ShowImagesAsync(target);

        // Moving the selection
        await GetItem(source, 1).ClickAsync();
        await GetItem(source, 2).ClickAsync();
        await DragAsync(GetItem(source, 2), GetItem(target, 1), 0.8f);
        await ExpectMediaAsync(target, target.MediaIds[0], source.MediaIds[0], source.MediaIds[1], target.MediaIds[1]);
        await ExpectMediaAsync(source, source.MediaIds[2], source.MediaIds[3]);
        await Expect(GetSection(source.Name).Locator(".image-count")).ToHaveTextAsync("Images: 2 (0 selected)");

        // Copying
        await Page.Keyboard.DownAsync("Control");
        await DragAsync(GetItem(source, 1), GetItem(target, 1), 0.2f);
        await Page.Keyboard.UpAsync("Control");
        await ExpectMediaAsync(target, source.MediaIds[2], target.MediaIds[0], source.MediaIds[0],
            source.MediaIds[1], target.MediaIds[1]);
        await ExpectMediaAsync(source, source.MediaIds[2], source.MediaIds[3]);

        // An image that is already in the target is only removed from the source
        await DragAsync(GetItem(source, 1), GetItem(target, 3), 0.8f);
        await ExpectMediaAsync(source, source.MediaIds[3]);
        await ExpectMediaAsync(target, source.MediaIds[2], target.MediaIds[0], source.MediaIds[0],
            source.MediaIds[1], target.MediaIds[1]);
    }

    [Test]
    public async Task UpdatesKeepStateOfOtherSections()
    {
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Stable"), 40);
        await OpenAsync("/import");
        await WaitForConnectionAsync();
        await ShowImagesAsync(section);
        await GetItem(section, 2).ClickAsync();
        var grid = GetSection(section.Name).Locator(".images-grid .media-grid");
        await grid.EvaluateAsync("element => element.scrollTop = 300");
        await SearchInput.FillAsync("typed text");

        // A new section above this one, and a change to this
        await Data.CreateSectionAsync(TestData.UniqueName("New"), 2);
        await Data.UploadAsync("extra.png", Data.CreateUniqueImage(), section.Name);
        await Expect(Sections).ToHaveCountAsync(2);
        await Expect(Sections.First.Locator(".image-count")).ToHaveTextAsync("Images: 2 (0 selected)");
        await Expect(GetSection(section.Name).Locator(".image-count")).ToHaveTextAsync("Images: 41 (1 selected)");
        await Expect(SearchInput).ToHaveValueAsync("typed text");
        Assert.That(await grid.EvaluateAsync<int>("element => element.scrollTop"), Is.EqualTo(300));

        // Changes while another tab is shown are loaded when coming back
        var tabs = Page.GetByLabel("Importer");
        await tabs.GetByText("Status").ClickAsync();
        await Expect(grid).ToBeHiddenAsync();
        await Data.UploadAsync("extra2.png", Data.CreateUniqueImage(), section.Name);
        await Data.CreateSectionAsync(TestData.UniqueName("Newer"), 1);
        await tabs.GetByText("Import", new() { Exact = true }).ClickAsync();
        await Expect(Sections).ToHaveCountAsync(3);
        await Expect(GetSection(section.Name).Locator(".image-count")).ToHaveTextAsync("Images: 42 (1 selected)");
        Assert.That(await grid.EvaluateAsync<int>("element => element.scrollTop"), Is.EqualTo(300));
    }

    [Test]
    public async Task PageLooksRight()
    {
        await Data.CreateSectionAsync(TestData.UniqueName("Older section"), 12);
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Newer section"), 30);
        await OpenAsync("/import");
        await Expect(Page.GetByLabel("Folder path")).ToHaveCountAsync(2);
        await SaveAllScreenshotsAsync("collection");
        await ShowImagesAsync(section);
        await GetItem(section, 2).ClickAsync();
        await SaveAllScreenshotsAsync("images");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();

        await Page.GetByLabel("Hide side panel").ClickAsync();
        await Expect(SearchInput).ToHaveCountAsync(0);
        await Page.GetByLabel("Show side panel").ClickAsync();
        await Expect(SearchInput).ToBeVisibleAsync();
        await Expect(Page.GetByText("Upload media")).ToHaveAttributeAsync("href", "upload");
    }

    private ILocator GetSection(string name)
    {
        return Page.GetByLabel($"Import section {name}", new() { Exact = true });
    }

    private ILocator GetItem(TestCollection section, int number)
    {
        return GetSection(section.Name).Locator($".images-grid .media-item:nth-child({number})");
    }

    private Task ShowImagesAsync(TestCollection section)
    {
        return GetSection(section.Name).GetByRole(AriaRole.Button, new() { Name = "Images", Exact = true })
            .ClickAsync();
    }

    private async Task<long?> GetActiveAsync()
    {
        return (await Server.Database.GetUploadSectionsAsync()).FirstOrDefault(s => s.Selected)?.Id;
    }

    /// <summary>
    ///   Checks both the page and the server
    /// </summary>
    private async Task ExpectMediaAsync(TestCollection section, params long[] mediaIds)
    {
        await Expect(GetSection(section.Name).Locator(".images-grid .media-item")).ToHaveCountAsync(mediaIds.Length);
        for (var i = 0; i < mediaIds.Length; ++i)
            await Expect(GetItem(section, i + 1)).ToHaveAttributeAsync("data-key", $"Media-{mediaIds[i]}");

        await WaitUntilAsync(async () => (await Server.Database.GetUploadSectionAsync(section.Id))!.Media
            .Select(m => m.Id).SequenceEqual(mediaIds));
    }

    private async Task DragAsync(ILocator from, ILocator to, float horizontalPosition)
    {
        var start = await from.BoundingBoxAsync() ?? throw new Exception("Not visible");
        var end = await to.BoundingBoxAsync() ?? throw new Exception("Not visible");
        await Page.Mouse.MoveAsync(start.X + start.Width / 2, start.Y + start.Height / 2);
        await Page.Mouse.DownAsync();
        await Page.Mouse.MoveAsync(end.X + end.Width * horizontalPosition, end.Y + end.Height / 2,
            new() { Steps = 8 });
        await Page.Mouse.UpAsync();
    }
}
