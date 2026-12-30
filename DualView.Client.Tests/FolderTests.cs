using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Search, folder management and tag editing starting from the main window
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class FolderTests : WebTestBase
{
    private ILocator Items => Page.Locator(".browser > .items .media-item");

    [Test]
    public async Task SearchFindsItems()
    {
        await OpenAsync("/");
        var search = Page.GetByLabel("Search", new() { Exact = true });
        await search.FillAsync("small birds");
        await Expect(Page.GetByText("Nothing found")).ToBeVisibleAsync();

        await Page.GetByLabel("Recursive").CheckAsync();
        await Expect(Items).ToHaveCountAsync(1);
        await Expect(Items).ToContainTextAsync(Shared.Birds.Name);
        await Page.ReloadAsync();
        await Expect(search).ToHaveValueAsync("small birds");
        await Expect(Items).ToHaveCountAsync(1);

        // Found folders may be anywhere
        await search.FillAsync("birds & more");
        await Expect(Items).ToContainTextAsync("Birds & more? #1");
        await Items.First.ClickAsync();
        await Expect(Page.GetByLabel("Path:")).ToHaveValueAsync(SharedData.FolderPath);

        // Up also clears the search
        await Page.GetByRole(AriaRole.Button, new() { Name = "UP" }).ClickAsync();
        await Expect(search).ToHaveValueAsync(string.Empty);
        await Expect(Page.GetByLabel("Path:")).ToHaveValueAsync("/Animals");
    }

    [Test]
    public async Task SearchWorksInCollections()
    {
        await OpenAsync($"/?collection={Shared.Birds.Id}");
        await Page.GetByLabel("Search", new() { Exact = true }).FillAsync("birds 3");
        await Expect(Items).ToHaveCountAsync(1);
        await Expect(Page.GetByText("Full View")).ToHaveAttributeAsync("href", $"collection/{Shared.Birds.Id}");
    }

    [Test]
    public async Task FolderCanBeRenamed()
    {
        var name = TestData.UniqueName("Old");
        var newName = TestData.UniqueName("Renamed");
        var parent = TestData.UniqueName("Parent");
        var id = await Data.CreateFolderAsync(name, await Data.CreateFolderAsync(parent));

        await OpenAsync($"/?path=/{parent}");
        await Items.First.ClickAsync(new() { Button = MouseButton.Right });
        await ChooseAsync("Rename");
        var input = Dialog.GetByRole(AriaRole.Textbox);
        await Expect(input).ToHaveValueAsync(name);
        await input.FillAsync(" ");
        await Expect(Dialog).ToContainTextAsync("Folder name cannot be empty");
        await Expect(Dialog.GetByText("Apply")).ToBeDisabledAsync();
        await input.FillAsync(newName);
        await Dialog.GetByText("Apply").ClickAsync();
        await Expect(Items).ToHaveTextAsync([newName]);
        Assert.That((await Server.Database.GetMediaFolderAsync(id))!.Name, Is.EqualTo(newName));
    }

    [Test]
    public async Task CollectionCanBeMovedBetweenFolders()
    {
        var first = TestData.UniqueName("First");
        var second = TestData.UniqueName("Second");
        var created = TestData.UniqueName("Created");
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Moved"), 0,
            await Data.CreateFolderAsync(first));
        await Data.CreateFolderAsync(second);

        await OpenAsync($"/?path=/{first}");
        await Items.First.ClickAsync(new() { Button = MouseButton.Right });
        await ChooseAsync("Manage Folders");
        await Expect(Dialog.Locator(".list-group-item")).ToContainTextAsync([$"/{first}"]);

        // Search, open, and create a folder with the picker
        await Dialog.GetByLabel("Search folders").FillAsync(second);
        await Expect(Dialog.Locator(".media-item")).ToHaveTextAsync([second]);
        await Dialog.Locator(".media-item").First.ClickAsync();
        await Expect(Dialog.GetByLabel("Folder path")).ToHaveValueAsync($"/{second}");
        await Dialog.GetByLabel("Search folders").FillAsync(string.Empty);
        await Dialog.GetByText("New Folder").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("New Media Folder");
        await Dialog.GetByRole(AriaRole.Textbox).FillAsync(created);
        await Dialog.GetByRole(AriaRole.Textbox).PressAsync("Enter");
        await Expect(Dialog.Locator(".media-item")).ToHaveTextAsync([created]);
        await Dialog.Locator(".media-item").First.ClickAsync();
        await Expect(Dialog.GetByLabel("Folder path")).ToHaveValueAsync($"/{second}/{created}");
        await SaveAllScreenshotsAsync("folders");

        await Dialog.GetByLabel("Keep In Folder").UncheckAsync();
        await Dialog.GetByText("Apply").ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);

        var paths = await Server.Database.GetCollectionFolderPaths(collection.Id);
        Assert.That(paths.Select(p => p.Path), Is.EqualTo([$"/{second}/{created}"]));
    }

    [Test]
    public async Task FolderCanBeMovedToAnotherFolder()
    {
        var first = TestData.UniqueName("Old parent");
        var second = TestData.UniqueName("New parent");
        var moved = await Data.CreateFolderAsync(TestData.UniqueName("Moved folder"),
            await Data.CreateFolderAsync(first));
        await Data.CreateFolderAsync(second);

        await OpenAsync($"/?path=/{first}");
        await Items.First.ClickAsync(new() { Button = MouseButton.Right });
        await ChooseAsync("Manage Folders");
        await Dialog.GetByLabel("Search folders").FillAsync(second);
        await Expect(Dialog.Locator(".media-item")).ToHaveTextAsync([second]);
        await Dialog.Locator(".media-item").First.ClickAsync();
        await Expect(Dialog.GetByLabel("Folder path")).ToHaveValueAsync($"/{second}");
        await Dialog.GetByLabel("Keep In Folder").UncheckAsync();
        await Dialog.GetByText("Apply").ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);

        // Not also in the root folder
        var paths = await Server.Database.GetFolderParentFolderPaths(moved);
        Assert.That(paths.Select(p => p.Path), Is.EqualTo([$"/{second}"]));
    }

    [Test]
    public async Task FolderPickerPathCanBeEntered()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/");
        await Items.Filter(new() { HasText = "Animals" }).ClickAsync(new() { Button = MouseButton.Right });
        await ChooseAsync("Manage Folders");
        var path = Dialog.GetByLabel("Folder path");
        await path.FillAsync("/Missing folder");
        await path.PressAsync("Enter");
        await Expect(Dialog).ToContainTextAsync("The entered folder path does not exist");
        await Page.Keyboard.PressAsync("Escape");
        await path.FillAsync("Many");
        await Dialog.GetByText("Go", new() { Exact = true }).ClickAsync();
        await Expect(path).ToHaveValueAsync("/Many");
        await Dialog.GetByText("UP", new() { Exact = true }).ClickAsync();
        await Expect(path).ToHaveValueAsync("/");

        // Nothing was changed
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);
        Assert.That((await Server.Database.GetMediaFoldersAsync(MediaFolderInfo.RootFolderId))
            .Any(f => f.Name == "Animals"));
    }

    [Test]
    [DevelopmentOnly]
    public async Task TagsOfMultipleImages()
    {
        var both = TestData.UniqueName("both").ToLowerInvariant();
        var one = TestData.UniqueName("one").ToLowerInvariant();
        await Server.Database.CreateTagAsync(both, TagCategory.DescribeCharacterObject);
        var oneId = await Server.Database.CreateTagAsync(one, TagCategory.DescribeCharacterObject);
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Tags"), 2);
        await Server.Database.AddAppliedTagToMediaAsync(collection.MediaIds[0], oneId, null, null, null);

        await OpenAsync($"/development/components?collection={collection.Id}");
        await Page.GetByText("Select all", new() { Exact = true }).ClickAsync();
        await Page.GetByText("Tags of selected").ClickAsync();
        await Expect(Dialog.Locator(".tag-row")).ToHaveCountAsync(1);
        await Expect(Dialog.Locator(".tag-count")).ToHaveTextAsync("1");

        // Added with a suggestion to both
        var input = Dialog.GetByLabel("New tag");
        await input.FillAsync(both[..^2]);
        await Expect(Dialog.GetByRole(AriaRole.Option, new() { Name = both, Exact = true })).ToBeVisibleAsync();
        await input.PressAsync("ArrowDown");
        await input.PressAsync("Enter");
        await Expect(input).ToHaveValueAsync(both);
        await input.PressAsync("Enter");
        await Expect(Dialog.Locator(".tag-row")).ToHaveCountAsync(2);
        await Expect(Dialog.Locator(".tag-row").First).ToContainTextAsync("2");
        await Expect(input).ToHaveValueAsync(string.Empty);
        await SaveAllScreenshotsAsync("tags");

        await Dialog.Locator(".tag-row").First.ClickAsync();
        await Dialog.GetByText("Delete selected").ClickAsync();
        await Expect(Dialog.Locator(".tag-name")).ToHaveTextAsync([one]);

        foreach (var id in collection.MediaIds)
        {
            Assert.That((await Server.Database.GetMediaAppliedTagsAsync(id)).Select(t => t.Tag!.Name),
                Has.None.EqualTo(both));
        }

        // Invalid ones aren't added
        AllowBrowserErrors = true;
        await input.FillAsync("not a real tag at all");
        await input.PressAsync("Enter");
        await Expect(Dialog.Locator(".tag-invalid")).ToBeVisibleAsync();
        await Expect(input).ToHaveValueAsync("not a real tag at all");
        await Expect(Dialog.GetByText("Tag manager")).ToHaveAttributeAsync("href",
            "tags?new=not%20a%20real%20tag%20at%20all");
    }

    private Task ChooseAsync(string item)
    {
        return Page.Locator(".menu:popover-open").GetByText(item, new() { Exact = true }).ClickAsync();
    }
}
