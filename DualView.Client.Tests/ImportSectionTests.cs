using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Utils;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests single import sections, mostly on their own page
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ImportSectionTests : WebTestBase
{
    private ILocator NameInput => Page.GetByLabel("Collection name");
    private ILocator Status => Page.Locator(".import-status");
    private ILocator Count => Page.Locator(".image-count");
    private ILocator SelectedItems => Page.Locator(".images-grid .media-item.selected");

    [Test]
    public async Task NameIsSavedAfterPause()
    {
        var section = await CreateSectionAsync("Naming", 1);
        await OpenSectionAsync(section.Id, false);
        await Expect(Page).ToHaveTitleAsync($"DualView - Import section: {section.Name}");

        var newName = TestData.UniqueName("Changed");
        await NameInput.FillAsync(newName + " ");
        Assert.That((await GetAsync(section.Id)).Name, Is.EqualTo(section.Name));
        await WaitUntilAsync(async () => (await GetAsync(section.Id)).Name == newName);
        await Expect(Page).ToHaveTitleAsync($"DualView - Import section: {newName}");

        // The space is only removed once it can't bother the user
        await Expect(NameInput).ToHaveValueAsync(newName + " ");
        await NameInput.BlurAsync();
        await Expect(NameInput).ToHaveValueAsync(newName);

        // Leaving immediately doesn't lose the change
        var lastName = TestData.UniqueName("Last");
        await NameInput.FillAsync(lastName);
        await Page.GetByText("Open importer").ClickAsync();
        await WaitUntilAsync(async () => (await GetAsync(section.Id)).Name == lastName);
    }

    [Test]
    public async Task NamesAreSuggested()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Zebra suggestion"), 0);
        var section = await CreateSectionAsync("Suggesting", 1);
        await OpenSectionAsync(section.Id, false);

        await NameInput.ClearAsync();
        await NameInput.PressSequentiallyAsync(collection.Name.ToLowerInvariant()[..^3]);
        await Page.GetByRole(AriaRole.Option, new() { Name = collection.Name }).ClickAsync();
        await Expect(NameInput).ToHaveValueAsync(collection.Name);
        await WaitUntilAsync(async () => (await GetAsync(section.Id)).Name == collection.Name);
    }

    [Test]
    public async Task OptionsAreSavedAndUpdated()
    {
        var section = await CreateSectionAsync("Options", 1);
        var before = await GetAsync(section.Id);
        await OpenSectionAsync(section.Id, false);
        await WaitForConnectionAsync();

        var keep = Page.GetByLabel("Keep even when empty");
        var remove = Page.Locator(".collection-view").GetByLabel("Remove items after adding");
        var prevent = Page.Locator(".collection-view").GetByLabel("Prevent full import");
        await keep.SetCheckedAsync(!before.KeepTarget);
        await remove.SetCheckedAsync(!before.RemoveAfterImport);
        await prevent.SetCheckedAsync(!before.PreventFullImport);
        await WaitUntilAsync(async () =>
        {
            var current = await GetAsync(section.Id);
            return current.KeepTarget != before.KeepTarget && current.RemoveAfterImport != before.RemoveAfterImport &&
                current.PreventFullImport != before.PreventFullImport && current.Name == section.Name;
        });

        // The other view has the same options
        await Page.GetByRole(AriaRole.Button, new() { Name = "Images", Exact = true }).ClickAsync();
        await Expect(Page.Locator(".images-view").GetByLabel("Prevent full import"))
            .ToBeCheckedAsync(new() { Checked = !before.PreventFullImport });

        // Changing back elsewhere
        await Server.Database.SaveUploadSectionAsync(before);
        await Expect(Page.Locator(".images-view").GetByLabel("Prevent full import"))
            .ToBeCheckedAsync(new() { Checked = before.PreventFullImport });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Collection", Exact = true }).ClickAsync();
        await Expect(keep).ToBeCheckedAsync(new() { Checked = before.KeepTarget });
        await Expect(remove).ToBeCheckedAsync(new() { Checked = before.RemoveAfterImport });
    }

    [Test]
    public async Task TargetFolderIsUsedAndReset()
    {
        var folderName = TestData.UniqueName("Target");
        var folder = await Data.CreateFolderAsync(folderName);
        var section = await CreateSectionAsync("Folder", 2);
        await OpenSectionAsync(section.Id, false);
        await WaitForConnectionAsync();

        var path = Page.GetByLabel("Folder path");
        await Page.Locator(".folder-picker .media-item").Filter(new() { HasText = folderName }).ClickAsync();
        await Expect(path).ToHaveValueAsync($"/{folderName}");
        await WaitUntilAsync(async () => (await GetAsync(section.Id)).TargetFolderId == folder);

        // Is shown again when the page is opened
        await Page.ReloadAsync();
        await WaitForConnectionAsync();
        await Expect(path).ToHaveValueAsync($"/{folderName}");

        // The server resets the folder after importing
        await Page.GetByRole(AriaRole.Button, new() { Name = "Images", Exact = true }).ClickAsync();
        await Item(1).ClickAsync();
        await ImportAsync();
        await Expect(Status).ToHaveTextAsync($"Imported 1 image(s) to collection '{section.Name}'.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Collection", Exact = true }).ClickAsync();
        await Expect(path).ToHaveValueAsync("/");

        var (contents, _) = await Server.Database.GetMediaFolderContents(folder, 0, 10, FolderSortColumn.Name,
            SortDirection.Ascending);
        Assert.That(contents.Select(i => i.Name), Does.Contain(section.Name));
    }

    [Test]
    public async Task SectionTagsCanBeEdited()
    {
        var tag = TestData.UniqueName("sectiontag").Replace(' ', 'x');
        await Server.Database.CreateTagAsync(tag, TagCategory.DescribeCharacterObject);
        var section = await CreateSectionAsync("Tags", 1);
        await OpenSectionAsync(section.Id, false);

        var tags = Page.Locator(".collection-tags");
        await tags.GetByLabel("New tag").FillAsync(tag);
        await tags.GetByLabel("New tag").PressAsync("Enter");
        await Expect(tags.Locator(".tag-row")).ToContainTextAsync(tag);
        Assert.That(await Server.Database.GetUploadSectionAppliedTagsAsync(section.Id), Has.Count.EqualTo(1));

        await tags.Locator(".tag-row").ClickAsync();
        await tags.GetByText("Delete selected").ClickAsync();
        await Expect(tags.Locator(".tag-row")).ToHaveCountAsync(0);
        Assert.That(await Server.Database.GetUploadSectionAppliedTagsAsync(section.Id), Is.Empty);
    }

    [Test]
    public async Task ImageTagsCanBeEditedWithLargePreview()
    {
        var tag = TestData.UniqueName("imagetag").Replace(' ', 'x');
        await Server.Database.CreateTagAsync(tag, TagCategory.DescribeCharacterObject);
        var section = await CreateSectionAsync("Image tags", 3);
        await OpenSectionAsync(section.Id);
        await Page.GetByLabel("Edit Image Tags").CheckAsync();

        var editor = Page.Locator(".image-tags");
        await Expect(editor).ToContainTextAsync("No media selected");
        await Item(3).ClickAsync();
        await Expect(editor).ToContainTextAsync($"Selected media with ID {section.MediaIds[2]}");

        // The preview shows the first one in the order of the section
        await Item(2).ClickAsync();
        await Expect(editor).ToContainTextAsync("2 media selected");
        await Expect(editor.Locator("img.view-content"))
            .ToHaveAttributeAsync("src", new Regex($"/{section.MediaIds[1]}/content"));

        await editor.GetByLabel("New tag").FillAsync(tag);
        await editor.GetByLabel("New tag").PressAsync("Enter");
        await Expect(editor.Locator(".tag-row")).ToContainTextAsync(tag);
        await Expect(editor.Locator(".tag-count")).ToHaveTextAsync("2");
        Assert.That(await Server.Database.GetMediaAppliedTagsAsync(section.MediaIds[0]), Is.Empty);
        Assert.That(await Server.Database.GetMediaAppliedTagsAsync(section.MediaIds[2]), Has.Count.EqualTo(1));
        await SaveAllScreenshotsAsync("image-tags");

        await editor.GetByRole(AriaRole.Button, new() { Name = "View" }).ClickAsync();
        await Expect(Dialog.Locator(".viewer-info")).ToHaveTextAsync("64x48 (2 / 3)");
    }

    [Test]
    public async Task PreviewSizeCanBeChanged()
    {
        var section = await CreateSectionAsync("Big", 4);
        await OpenSectionAsync(section.Id);
        var before = (await Item(1).BoundingBoxAsync())!;
        Assert.That(before.Width, Is.InRange(110, 220));
        await Page.GetByLabel("Big Previews").CheckAsync();
        await Expect(Page.Locator(".images-content.big")).ToBeVisibleAsync();
        var big = (await Item(1).BoundingBoxAsync())!;
        Assert.That(big.Width, Is.GreaterThanOrEqualTo(275));
        Assert.That(big.Height, Is.GreaterThan(before.Height * 2));
    }

    [Test]
    public async Task SelectedImagesCanBeImported()
    {
        var section = await CreateSectionAsync("Importing", 4);
        await SetOptionsAsync(section.Id, remove: false);
        await OpenSectionAsync(section.Id);
        await Page.GetByLabel("Auto deselect after import").CheckAsync();
        await Item(2).ClickAsync();
        await Item(3).ClickAsync();
        await ImportAsync();
        await Expect(Status).ToHaveTextAsync($"Imported 2 image(s) to collection '{section.Name}'.");
        await Expect(Count).ToHaveTextAsync("Images: 4 (0 selected)");
        Assert.That(await GetCollectionMediaAsync(section.Name),
            Is.EqualTo(new[] { section.MediaIds[1], section.MediaIds[2] }));

        // Without the option the images stay selected, and are removed when wanted
        await Page.GetByLabel("Auto deselect after import").UncheckAsync();
        await Item(1).ClickAsync();
        await ImportAsync();
        await Expect(Status).ToContainTextAsync("Imported 1 image(s)");
        await Expect(Count).ToHaveTextAsync("Images: 4 (1 selected)");
        await Page.Locator(".images-view").GetByLabel("Remove items after adding").CheckAsync();
        await ImportAsync();
        await Expect(Status).ToContainTextAsync("Imported 0 image(s)");
        await Expect(Count).ToHaveTextAsync("Images: 3 (0 selected)");
    }

    [Test]
    public async Task AllImagesCanBeImportedUnlessPrevented()
    {
        var section = await CreateSectionAsync("Full import", 3);
        await SetOptionsAsync(section.Id, prevent: true);
        await OpenSectionAsync(section.Id);
        await ImportAsync();
        await Expect(Dialog).ToContainTextAsync("Import prevented");
        await Expect(Dialog).ToContainTextAsync("Select at least one image before importing.");
        await Page.Keyboard.PressAsync("Escape");
        Assert.That((await GetAsync(section.Id)).Media, Has.Count.EqualTo(3));

        // The section is removed once everything is imported
        await Page.Locator(".images-view").GetByLabel("Prevent full import").UncheckAsync();
        await ImportAsync();
        await Expect(Page.GetByText("This import section doesn't exist.")).ToBeVisibleAsync();
        Assert.That(await GetCollectionMediaAsync(section.Name), Is.EqualTo(section.MediaIds));
    }

    [Test]
    public async Task FailedImportIsShown()
    {
        AllowBrowserErrors = true;
        var section = await CreateSectionAsync("Failing", 1);
        await OpenSectionAsync(section.Id);
        await NameInput.ClearAsync();
        await ImportAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to import section");
        await Expect(Status).ToHaveTextAsync("Import failed: Section name cannot be empty or whitespace");
        Assert.That((await GetAsync(section.Id)).Media, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ImagesCanBeSelected()
    {
        var section = await CreateSectionAsync("Selecting", 6);
        await OpenSectionAsync(section.Id);
        await Item(4).ClickAsync();

        // Also works towards a later selected image
        await Item(2).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await Expect(Count).ToHaveTextAsync("Images: 6 (3 selected)");
        await Page.GetByText("Deselect All").ClickAsync();
        await Expect(Count).ToHaveTextAsync("Images: 6 (0 selected)");
        await Expect(SelectedItems).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ViewerChangesSelection()
    {
        var section = await CreateSectionAsync("Viewing", 3);
        await OpenSectionAsync(section.Id);
        await Item(2).DblClickAsync();
        await Expect(Dialog.Locator(".viewer-info")).ToHaveTextAsync("64x48 (2 / 3)");
        await Page.Keyboard.PressAsync("Space");
        await Expect(Dialog.GetByLabel("Selected")).ToBeCheckedAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(Dialog.Locator(".viewer-info")).ToHaveTextAsync("64x48 (3 / 3)");
        await Page.Keyboard.PressAsync("Space");
        await Page.GoBackAsync();
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await Expect(Count).ToHaveTextAsync("Images: 3 (2 selected)");
        await Expect(Item(1)).ToHaveAttributeAsync("aria-selected", "false");
    }

    [Test]
    public async Task ImagesCanBeRemovedAndReversed()
    {
        var section = await CreateSectionAsync("Changing", 5);
        var ids = section.MediaIds;
        await OpenSectionAsync(section.Id);
        var reverse = Page.GetByText("Reverse Images");
        var remove = Page.GetByText("Remove Selected");
        await Expect(remove).ToBeDisabledAsync();

        await reverse.ClickAsync();
        await ExpectOrderAsync(section.Id, ids[4], ids[3], ids[2], ids[1], ids[0]);

        // Only the places of the selected images change
        await Item(1).ClickAsync();
        await Expect(reverse).ToBeDisabledAsync();
        await Item(3).ClickAsync();
        await reverse.ClickAsync();
        await ExpectOrderAsync(section.Id, ids[2], ids[3], ids[4], ids[1], ids[0]);
        await Expect(Count).ToHaveTextAsync("Images: 5 (2 selected)");

        await remove.ClickAsync();
        await ExpectOrderAsync(section.Id, ids[3], ids[1], ids[0]);
        await Expect(Count).ToHaveTextAsync("Images: 3 (0 selected)");
    }

    [Test]
    public async Task ImagesCanBeReorderedByDragging()
    {
        var section = await CreateSectionAsync("Ordering", 4);
        var ids = section.MediaIds;
        await OpenSectionAsync(section.Id);
        await DragAsync(Item(1), Item(3), 0.8f);
        await ExpectOrderAsync(section.Id, ids[1], ids[2], ids[0], ids[3]);
        await Expect(Count).ToHaveTextAsync("Images: 4 (0 selected)");

        // The whole selection moves
        await Item(3).ClickAsync();
        await Item(4).ClickAsync();
        await DragAsync(Item(4), Item(1), 0.2f);
        await ExpectOrderAsync(section.Id, ids[0], ids[3], ids[1], ids[2]);
        await Expect(Count).ToHaveTextAsync("Images: 4 (2 selected)");
    }

    [Test]
    public async Task ImagesCanBeSortedBySimilarity()
    {
        var section = await CreateSectionAsync("Sorting", 6);

        // A completely different order to start from
        var mixed = new[] { 0, 3, 1, 5, 2, 4 }.Select(i => section.MediaIds[i]).ToList();
        await Server.Database.ReorderUploadSectionAsync(section.Id, mixed);
        await OpenSectionAsync(section.Id);
        await Expect(Page.GetByText("Clear groups")).ToHaveCountAsync(0);

        foreach (var (button, mode) in new[]
                 {
                     ("Sort by visual similarity", VisualSimilaritySortMode.Paired),
                     ("Sort by visual similarity (grouped)", VisualSimilaritySortMode.Grouped),
                 })
        {
            await Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();
            await Expect(Page.Locator(".groups-text")).ToContainTextAsync($"Similarity groups ({mode})",
                new() { Timeout = 15000 });
            await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);

            var groups = (await Server.API.GetImportSectionSimilarityGroups(section.Id))!;
            var order = groups.Groups.SelectMany(g => g.MediaIds).ToArray();
            Assert.That(order, Is.Not.EqualTo(mixed));
            await ExpectOrderAsync(section.Id, order);
            await Expect(Page.Locator(".group-end"))
                .ToHaveCountAsync(SimilarityGroupUtils.GetMarkers(groups, order).Count(m => m.IsGroupEnd));

            if (mode == VisualSimilaritySortMode.Paired)
            {
                await Expect(Page.Locator(".group-end").First)
                    .ToHaveAttributeAsync("title", new Regex("^Group 1 of "));
                await SaveAllScreenshotsAsync("groups");
            }
        }

        await Page.GetByLabel("Show similarity groups").UncheckAsync();
        await Expect(Page.Locator(".group-end")).ToHaveCountAsync(0);
        await Page.GetByText("Clear groups").ClickAsync();
        await Expect(Page.GetByLabel("Show similarity groups")).ToHaveCountAsync(0);
        await Expect(Page.Locator(".groups-text")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task UpdatesDoNotDisturbTheUser()
    {
        var section = await CreateSectionAsync("Updating", 60);
        await Page.SetViewportSizeAsync(700, 700);
        await OpenSectionAsync(section.Id);
        await WaitForConnectionAsync();
        await Item(2).ClickAsync();
        await Item(3).ClickAsync();

        var grid = Page.Locator(".images-grid .media-grid");
        await grid.EvaluateAsync("element => element.scrollTop = 500");
        await NameInput.PressAsync("End");
        await NameInput.PressSequentiallyAsync(" typed");

        // Settings and contents change elsewhere while the name isn't saved yet
        var changed = await GetAsync(section.Id);
        changed.KeepTarget = !changed.KeepTarget;
        await Server.Database.SaveUploadSectionAsync(changed);
        await Server.Database.RemoveMediaFromUploadSectionAsync(section.Id, [section.MediaIds[2]]);
        await Data.UploadAsync("extra.png", Data.CreateUniqueImage(), section.Name);
        await Expect(Count).ToHaveTextAsync("Images: 60 (1 selected)");
        await Expect(NameInput).ToHaveValueAsync($"{section.Name} typed");
        await Expect(NameInput).ToBeFocusedAsync();

        // The browser keeps the visible images in place, which can move this by one row when an earlier one is removed
        var scrollPosition = await grid.EvaluateAsync<int>("element => element.scrollTop");
        Assert.That(scrollPosition, Is.EqualTo(500).Within(210));
        await Expect(Item(2)).ToHaveAttributeAsync("aria-selected", "true");

        await WaitUntilAsync(async () => (await GetAsync(section.Id)).Name == $"{section.Name} typed");
        await Expect(NameInput).ToHaveValueAsync($"{section.Name} typed");

        // A name changed elsewhere is shown when nothing is being typed
        changed = await GetAsync(section.Id);
        changed.Name = TestData.UniqueName("Elsewhere");
        await Server.Database.SaveUploadSectionAsync(changed);
        await Expect(NameInput).ToHaveValueAsync(changed.Name);
        Assert.That(await grid.EvaluateAsync<int>("element => element.scrollTop"), Is.EqualTo(scrollPosition));
        await Expect(Count).ToHaveTextAsync("Images: 60 (1 selected)");
    }

    [Test]
    public async Task SectionCanBeDeleted()
    {
        var section = await CreateSectionAsync("Deleting", 2);
        await OpenSectionAsync(section.Id, false);
        var delete = Page.GetByRole(AriaRole.Button, new() { Name = "DELETE", Exact = true });

        foreach (var answer in new[] { "No", "Cancel" })
        {
            await delete.ClickAsync();
            await Expect(Dialog).ToContainTextAsync("DELETE import section?");
            await Expect(Dialog).ToContainTextAsync(
                "This import section contains 2 image(s). Delete it and abandon these images?");
            await Dialog.GetByRole(AriaRole.Button, new() { Name = answer, Exact = true }).ClickAsync();
            await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        }

        Assert.That(await Server.Database.GetUploadSectionAsync(section.Id), Is.Not.Null);

        await delete.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Expect(Page.GetByText("This import section doesn't exist.")).ToBeVisibleAsync();
        Assert.That(await Server.Database.GetUploadSectionAsync(section.Id), Is.Null);
    }

    [Test]
    public async Task EmptySectionIsDeletedWithoutQuestion()
    {
        var section = await CreateSectionAsync("Empty", 0);
        await OpenSectionAsync(section.Id, false);
        await Page.GetByRole(AriaRole.Button, new() { Name = "DELETE", Exact = true }).ClickAsync();
        await Expect(Page.GetByText("This import section doesn't exist.")).ToBeVisibleAsync();
    }

    [Test]
    public async Task MissingSectionIsReported()
    {
        await OpenAsync("/import/section/999999");
        await Expect(Page.GetByText("This import section doesn't exist.")).ToBeVisibleAsync();
    }

    [Test]
    public async Task PageLooksRight()
    {
        var section = await CreateSectionAsync("Looks", 8);
        await OpenSectionAsync(section.Id, false);
        await Expect(Page.GetByLabel("Folder path")).ToHaveValueAsync("/");
        await SaveAllScreenshotsAsync("collection");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Images", Exact = true }).ClickAsync();
        await Item(1).ClickAsync();
        await SaveAllScreenshotsAsync("images");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private Task<TestCollection> CreateSectionAsync(string name, int imageCount)
    {
        return Data.CreateSectionAsync(TestData.UniqueName(name), imageCount);
    }

    private async Task<UploadSectionDTO> GetAsync(long id)
    {
        return await Server.Database.GetUploadSectionAsync(id) ?? throw new Exception("Section doesn't exist");
    }

    private async Task SetOptionsAsync(long id, bool? remove = null, bool? prevent = null)
    {
        var section = await GetAsync(id);
        section.RemoveAfterImport = remove ?? section.RemoveAfterImport;
        section.PreventFullImport = prevent ?? section.PreventFullImport;
        await Server.Database.SaveUploadSectionAsync(section);
    }

    private async Task<List<long>> GetCollectionMediaAsync(string name)
    {
        var (collections, _) = await Server.Database.GetMediaFolderContents(MediaFolderInfo.RootFolderId, 0, 10,
            FolderSortColumn.Name, SortDirection.Ascending, name, true);
        var collection = collections.Single(i => i.Name == name);
        var (contents, _) = await Server.Database.GetCollectionContents(collection.Id, 0, 100,
            CollectionSortColumn.CollectionOrder, SortDirection.Ascending);
        return contents.Select(i => i.Id).ToList();
    }

    private async Task OpenSectionAsync(long id, bool showImages = true)
    {
        await OpenAsync($"/import/section/{id}");
        await Expect(NameInput).ToBeVisibleAsync();

        if (showImages)
            await Page.GetByRole(AriaRole.Button, new() { Name = "Images", Exact = true }).ClickAsync();
    }

    private Task ImportAsync()
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = "Import", Exact = true }).ClickAsync();
    }

    private ILocator Item(int number)
    {
        return Page.Locator($".images-grid .media-item:nth-child({number})");
    }

    /// <summary>
    ///   Checks both the page and the server
    /// </summary>
    private async Task ExpectOrderAsync(long sectionId, params long[] mediaIds)
    {
        await Expect(Page.Locator(".images-grid .media-item")).ToHaveCountAsync(mediaIds.Length);
        for (var i = 0; i < mediaIds.Length; ++i)
            await Expect(Item(i + 1)).ToHaveAttributeAsync("data-key", $"Media-{mediaIds[i]}");

        Assert.That((await GetAsync(sectionId)).Media.Select(m => m.Id), Is.EqualTo(mediaIds));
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
