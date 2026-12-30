using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class CollectionTests : WebTestBase
{
    private const string OperationRoute = "**/api/v1/operation/*";

    private ILocator Items => Page.Locator(".media-item");
    private ILocator Names => Page.Locator(".media-item .media-name");
    private ILocator SelectedItems => Page.Locator(".media-item[aria-selected=true]");
    private ILocator Statistics => Page.Locator(".statistics");
    private ILocator SaveButton => Page.GetByRole(AriaRole.Button, new() { Name = "Save Order" });
    private ILocator SimilarityStatus => Page.Locator(".similarity-status");
    private ILocator Search => Page.GetByLabel("Search item names");
    private ILocator Sort => Page.GetByLabel("Sort by:");
    private ILocator Reverse => Page.GetByLabel("Reverse");
    private ILocator PageStatus => Page.Locator(".page-status");

    [Test]
    public async Task DeletionElsewhereIsNoticed()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Deleted elsewhere"), 1);
        await OpenCollectionAsync(collection);
        await WaitForConnectionAsync();
        var deleted = Page.GetByText("DELETED", new() { Exact = true });

        await Server.Database.DeleteCollectionAsync(collection.Id);
        await Expect(deleted).ToBeVisibleAsync();
        await Server.Database.RestoreCollectionAsync(collection.Id);
        await Expect(deleted).ToHaveCountAsync(0);
    }

    // Search, sort, pages and information

    [Test]
    public async Task ItemsCanBeSearched()
    {
        await OpenCollectionAsync(Shared.Large);
        await Expect(Items).ToHaveCountAsync(250);
        await Expect(Page).ToHaveTitleAsync($"DualView - {Shared.Large.Name}");

        await Search.FillAsync("COLLECTION 24");
        await Expect(Items).ToHaveCountAsync(11);

        // The statistics are for the whole collection
        await Expect(Statistics).ToHaveTextAsync("250 images");
        await Expect(Page).ToHaveURLAsync(new Regex("search=COLLECTION"));

        await Page.ReloadAsync();
        await Expect(Search).ToHaveValueAsync("COLLECTION 24");
        await Expect(Items).ToHaveCountAsync(11);

        await Search.FillAsync("missing & #?");
        await Expect(Page.GetByText("Nothing found")).ToBeVisibleAsync();
        await Search.FillAsync(string.Empty);
        await Expect(Items).ToHaveCountAsync(250);
    }

    [Test]
    public async Task ItemsCanBeSortedAndReversed()
    {
        await OpenCollectionAsync(Shared.Large);
        var name = Shared.Large.Name;
        await Expect(Names.Nth(1)).ToHaveTextAsync($"{name} 2.png");

        await Sort.SelectOptionAsync("Name");
        await Expect(Names.Nth(1)).ToHaveTextAsync($"{name} 10.png");
        await Reverse.CheckAsync();
        await Expect(Names.First).ToHaveTextAsync($"{name} 99.png");
        await Expect(Page).ToHaveURLAsync(new Regex("sort=Name.*reverse=True", RegexOptions.IgnoreCase));

        await Page.ReloadAsync();
        await Expect(Reverse).ToBeCheckedAsync();
        await Expect(Sort).ToHaveValueAsync("Name");
        await Expect(Names.First).ToHaveTextAsync($"{name} 99.png");

        await Sort.SelectOptionAsync("Collection order");
        await Expect(Names.First).ToHaveTextAsync($"{name} 250.png");
        await Reverse.UncheckAsync();
        await Expect(Names.First).ToHaveTextAsync($"{name} 1.png");
    }

    [Test]
    public async Task PagesHaveTheirOwnScrollPositions()
    {
        await OpenCollectionAsync(Shared.Large);
        await Expect(PageStatus).ToHaveTextAsync("1 / 1");
        await Page.GetByLabel("Items per page:").SelectOptionAsync("100");
        await Expect(Items).ToHaveCountAsync(100);
        await Expect(PageStatus).ToHaveTextAsync("1 / 3");

        await ScrollAsync(700);
        await Page.GetByLabel("Next page").ClickAsync();
        await Expect(Names.First).ToHaveTextAsync($"{Shared.Large.Name} 101.png");
        await WaitForScrollAsync(0);
        await ScrollAsync(300);

        await Page.GetByLabel("Previous page").ClickAsync();
        await Expect(Names.First).ToHaveTextAsync($"{Shared.Large.Name} 1.png");
        await WaitForScrollAsync(700);
        await Page.GetByLabel("Next page").ClickAsync();
        await WaitForScrollAsync(300);
        await Page.GoBackAsync();
        await WaitForScrollAsync(700);

        await ChooseAsync("View", "Go to last page");
        await Expect(PageStatus).ToHaveTextAsync("3 / 3");
        await Expect(Items).ToHaveCountAsync(50);
        await ChooseAsync("View", "Go to first page");
        await Expect(PageStatus).ToHaveTextAsync("1 / 3");
        await WaitForScrollAsync(700);

        // A different sort forgets the positions
        await Sort.SelectOptionAsync("Name");
        await Expect(Names.Nth(1)).ToHaveTextAsync($"{Shared.Large.Name} 10.png");
        await WaitForScrollAsync(0);
        await Page.GetByLabel("Next page").ClickAsync();
        await Expect(PageStatus).ToHaveTextAsync("2 / 3");
        await WaitForScrollAsync(0);
    }

    [Test]
    public async Task TooLargePageGoesToTheLastOne()
    {
        await OpenAsync($"/collection/{Shared.Large.Id}?size=100&page=9");
        await Expect(PageStatus).ToHaveTextAsync("3 / 3");
        await Expect(Items).ToHaveCountAsync(50);
    }

    [Test]
    public async Task InformationAndTagsAreShown()
    {
        var tag = TestData.UniqueName("collection tag").ToLowerInvariant();
        await Server.Database.CreateTagAsync(tag, TagCategory.DescribeCharacterObject);
        var collection = await CreateAsync(1);

        await OpenCollectionAsync(collection);
        await Expect(Page.Locator("h1")).ToHaveTextAsync(collection.Name);
        await Expect(Statistics).ToHaveTextAsync("1 images");
        await Expect(Page.GetByText("Created: ")).ToBeVisibleAsync();

        await ChooseAsync("Tools", "Get Info");
        await Expect(Dialog).ToContainTextAsync($"Id: {collection.Id}");
        await Expect(Dialog).ToContainTextAsync($"Name: {collection.Name}");
        await Expect(Dialog).ToContainTextAsync($"Folder IDs: {MediaFolderInfo.RootFolderId}");
        await Page.Keyboard.PressAsync("Escape");

        await ChooseAsync("Tools", "Edit Tags");
        await Dialog.GetByLabel("New tag").FillAsync(tag);
        await Dialog.GetByLabel("New tag").PressAsync("Enter");
        await Expect(Dialog.Locator(".tag-name")).ToHaveTextAsync([tag]);
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Close" }).Last.ClickAsync();
        await Expect(Page.Locator(".tags")).ToHaveTextAsync(tag);
    }

    [Test]
    public async Task EmptyAndMissingCollections()
    {
        await OpenCollectionAsync(Shared.Empty);
        await Expect(Page.GetByText("Nothing here")).ToBeVisibleAsync();
        await OpenAsync("/collection/99999999");
        await Expect(Page.GetByText("Collection not found")).ToBeVisibleAsync();
    }

    [Test]
    public async Task ItemsAreSelectedAndOpened()
    {
        await OpenCollectionAsync(Shared.Birds);
        await Item(1).ClickAsync();
        await Item(3).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await Expect(SelectedItems).ToHaveCountAsync(3);
        await Expect(Page.Locator(".selected-count")).ToHaveTextAsync("3 selected");

        // The viewer browses the whole collection, and the selection isn't lost
        await Item(5).DblClickAsync();
        await Expect(Dialog.Locator(".viewer-info")).ToHaveTextAsync("64x48 (5 / 5)");
        await Page.GoBackAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(SelectedItems).ToHaveCountAsync(3);

        await ChooseAsync("Collection", "Select All");
        await Expect(SelectedItems).ToHaveCountAsync(5);
        await ChooseAsync("Collection", "Deselect All");
        await Expect(SelectedItems).ToHaveCountAsync(0);

        await Item(2).ClickAsync(new() { Button = MouseButton.Right });
        await Page.Locator(".menu:popover-open").GetByText("View", new() { Exact = true }).ClickAsync();
        await Expect(Dialog.Locator(".viewer-info")).ToHaveTextAsync("64x48 (2 / 5)");
    }

    // Order

    [Test]
    public async Task OrderCanBeChangedAndSaved()
    {
        var collection = await CreateAsync(4);
        var (a, b, c, d) = Ids(collection);
        await OpenCollectionAsync(collection);
        await Expect(SaveButton).ToHaveCountAsync(0);

        await DragAsync(Item(1), Item(3), 0.8f);
        await AssertShownAsync(b, c, a, d);
        await AssertOrderAsync(collection, a, b, c, d);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertOrderAsync(collection, b, c, a, d);

        // Multiple at once
        await Item(1).ClickAsync();
        await Item(3).ClickAsync();
        await DragAsync(Item(3), Item(4), 0.8f);
        await AssertShownAsync(c, d, b, a);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertOrderAsync(collection, c, d, b, a);
    }

    [Test]
    public async Task ReversedAndSortedOrdersCanBeSaved()
    {
        var collection = await CreateAsync(4);
        var (a, b, c, d) = Ids(collection);
        await OpenCollectionAsync(collection, "?reverse=true");
        await AssertShownAsync(d, c, b, a);
        await DragAsync(Item(1), Item(4), 0.8f);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertShownAsync(c, b, a, d);
        await AssertOrderAsync(collection, d, a, b, c);

        // The items stay where they were put, even though they aren't sorted by name anymore
        await OpenCollectionAsync(collection, "?sort=Name");
        await WaitForConnectionAsync();
        await AssertShownAsync(a, b, c, d);
        await DragAsync(Item(1), Item(2), 0.8f);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertOrderAsync(collection, b, a, c, d);
        await Page.WaitForTimeoutAsync(500);
        await AssertShownAsync(b, a, c, d);
        await Sort.SelectOptionAsync("Collection order");
        await AssertShownAsync(b, a, c, d);
    }

    [Test]
    public async Task SearchResultsCannotBeReordered()
    {
        var collection = await CreateAsync(3);
        await OpenCollectionAsync(collection, "?search=png");
        await Expect(Items).ToHaveCountAsync(3);
        await DragAsync(Item(1), Item(3), 0.8f);
        await Expect(SaveButton).ToHaveCountAsync(0);
        await Expect(Page.Locator(".media-name").First).ToHaveTextAsync($"{collection.Name} 1.png");
    }

    [Test]
    public async Task UnfinishedSearchDoesNotAffectNextPage()
    {
        var collection = await CreateAsync(1);
        await OpenAsync("/about");
        await Page.EvaluateAsync("address => Blazor.navigateTo(address)", $"/collection/{collection.Id}");
        await Expect(Items).ToHaveCountAsync(1);
        await Search.PressSequentiallyAsync("cat");
        await Page.GoBackAsync();
        await Expect(Page).ToHaveURLAsync(new Regex("/about$"));
        await Page.WaitForTimeoutAsync(600);
        await Expect(Page).ToHaveURLAsync(new Regex("/about$"));
    }

    [Test]
    public async Task OnlyTheCurrentPageIsReordered()
    {
        var collection = await CreateAsync(102);
        await OpenCollectionAsync(collection, "?size=100&page=2");
        await Expect(Items).ToHaveCountAsync(2);
        await DragAsync(Item(1), Item(2), 0.8f);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);

        var expected = collection.MediaIds.ToList();
        (expected[100], expected[101]) = (expected[101], expected[100]);
        await AssertOrderAsync(collection, expected.ToArray());
    }

    [Test]
    public async Task UnsavedOrderIsNotLostWithoutAsking()
    {
        var collection = await CreateAsync(3);
        var (a, b, c, _) = Ids(collection);
        await OpenCollectionAsync(collection);
        await DragAsync(Item(1), Item(3), 0.8f);
        await AssertShownAsync(b, c, a);

        // The controls also go back to the real values
        await Sort.SelectOptionAsync("Name");
        await AnswerAsync("Discard unsaved order?", "Cancel");
        await Expect(Sort).ToHaveValueAsync("CollectionOrder");
        await Reverse.ClickAsync();
        await AnswerAsync("Discard unsaved order?", "No");
        await Expect(Reverse).Not.ToBeCheckedAsync();
        await Search.FillAsync("something");
        await AnswerAsync("Discard unsaved order?", "Cancel");
        await Expect(Search).ToHaveValueAsync(string.Empty);
        await ChooseAsync("View", "Sort by visual similarity");
        await AnswerAsync("Discard unsaved order?", "Cancel");
        await Expect(SimilarityStatus).ToHaveCountAsync(0);

        // Viewing doesn't need a confirmation
        await Item(1).DblClickAsync();
        await Expect(Dialog.Locator(".viewer")).ToBeVisibleAsync();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);

        await ChooseAsync("Tools", "Reorder Collection");
        await AnswerAsync("Discard unsaved order?", "Cancel");
        await AssertShownAsync(b, c, a);
        await Expect(SaveButton).ToBeVisibleAsync();

        await Reverse.ClickAsync();
        await AnswerAsync("Discard unsaved order?", "Yes");
        await AssertShownAsync(c, b, a);
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertOrderAsync(collection, a, b, c);
    }

    [Test]
    public async Task ClosingTabWithUnsavedOrderWarns()
    {
        var collection = await CreateAsync(2);
        await OpenCollectionAsync(collection);
        await DragAsync(Item(1), Item(2), 0.8f);
        await Expect(SaveButton).ToBeVisibleAsync();

        var warning = new TaskCompletionSource<string>();
        Page.Dialog += async (_, dialog) =>
        {
            warning.TrySetResult(dialog.Type);
            await dialog.AcceptAsync();
        };
        await Page.ReloadAsync();
        Assert.That(await warning.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.EqualTo("beforeunload"));
    }

    // Live updates

    [Test]
    public async Task ChangesElsewhereAreShown()
    {
        var collection = await CreateAsync(4);
        var (a, b, c, d) = Ids(collection);
        await OpenCollectionAsync(collection);
        await WaitForConnectionAsync();
        await Item(1).ClickAsync();
        await Item(3).ClickAsync();

        await Server.Database.RemoveMediaFromCollectionAsync(collection.Id, [a]);
        await AssertShownAsync(b, c, d);
        await Expect(Statistics).ToHaveTextAsync("3 images");

        // The rest of the selection stays
        await Expect(SelectedItems).ToHaveCountAsync(1);
        await Expect(Item(2)).ToHaveAttributeAsync("aria-selected", "true");

        await Server.Database.ReorderCollection(collection.Id, [d, c, b]);
        await AssertShownAsync(d, c, b);
        await Server.Database.DeleteMediaAsync(c);
        await AssertShownAsync(d, b);
        await Server.Database.RestoreMediaAsync(c);
        await AssertShownAsync(d, c, b);
    }

    [Test]
    public async Task ChangesElsewhereKeepUnsavedOrder()
    {
        var collection = await CreateAsync(4);
        var other = await CreateAsync(1);
        var (a, b, c, d) = Ids(collection);
        await OpenCollectionAsync(collection);
        await WaitForConnectionAsync();
        await DragAsync(Item(1), Item(4), 0.8f);
        await AssertShownAsync(b, c, d, a);

        await Server.Database.AddMediaToCollection(other.MediaIds, collection.Id, 100);
        await AssertShownAsync(b, c, d, other.MediaIds[0], a);
        await Server.Database.RemoveMediaFromCollectionAsync(collection.Id, [c]);
        await AssertShownAsync(b, d, other.MediaIds[0], a);

        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertOrderAsync(collection, b, d, other.MediaIds[0], a);
    }

    // Changing the contents

    [Test]
    public async Task SelectedCanBeRemovedAndRemovalUndone()
    {
        var collection = await CreateAsync(3);
        var (a, b, c, _) = Ids(collection);
        await OpenCollectionAsync(collection);

        // Nothing happens without a selection
        await ChooseAsync("Collection", "Remove Selected");
        await Expect(Dialog).ToHaveCountAsync(0);

        await Item(2).ClickAsync();
        await ChooseAsync("Collection", "Remove Selected");
        await Expect(Dialog).ToContainTextAsync("1 selected image(s) would no longer be in any collection. " +
            "They will be added to the Uncategorized collection. Continue?");
        await AnswerAsync("Remove selected media?", "Cancel");
        await ChooseAsync("Collection", "Remove Selected");
        await AnswerAsync("Remove selected media?", "No");
        await AssertOrderAsync(collection, a, b, c);

        await ChooseAsync("Collection", "Remove Selected");
        await AnswerAsync("Remove selected media?", "Yes");
        await AssertShownAsync(a, c);
        await AssertOrderAsync(collection, a, c);
        Assert.That(await Server.Database.GetMediaCollectionsAsync(b), Is.EqualTo(new[] { 1 }));

        await ChooseAsync("Collection", "Undo remove");
        await AssertShownAsync(a, b, c);
        Assert.That(await Server.Database.GetMediaCollectionsAsync(b), Is.EqualTo(new[] { collection.Id }));
        await OpenMenuAsync("Collection");
        await Expect(MenuItem("Undo remove")).ToBeDisabledAsync();
    }

    [Test]
    public async Task RemovingImagesInOtherCollectionsDoesNotAsk()
    {
        var collection = await CreateAsync(2);
        var other = await CreateAsync(0);
        await Server.Database.AddMediaToCollection([collection.MediaIds[0]], other.Id, 1);
        await OpenCollectionAsync(collection);
        await Item(1).ClickAsync();
        await ChooseAsync("Collection", "Remove Selected");
        await AssertShownAsync(collection.MediaIds[1]);
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task SelectedCanBeDeleted()
    {
        var collection = await CreateAsync(3);
        var other = await CreateAsync(0);
        var (a, b, c, _) = Ids(collection);
        await Server.Database.AddMediaToCollection([a], other.Id, 1);
        await OpenCollectionAsync(collection);

        // Only asked when in other collections
        await Item(2).ClickAsync();
        await ChooseAsync("Collection", "DELETE selected");
        await AssertShownAsync(a, c);
        Assert.That(await IsDeletedAsync(b));

        await Item(1).ClickAsync();
        await ChooseAsync("Collection", "DELETE selected");
        await Expect(Dialog).ToContainTextAsync("1 selected image(s) are also in another collection. " +
            "They will be marked as deleted everywhere and removed during purge. Continue?");
        await AnswerAsync("Delete selected media?", "Cancel");
        await AssertShownAsync(a, c);
        Assert.That(await IsDeletedAsync(a), Is.False);

        await ChooseAsync("Collection", "DELETE selected");
        await AnswerAsync("Delete selected media?", "Yes");
        await AssertShownAsync(c);
        Assert.That(await IsDeletedAsync(a));
        Assert.That(await IsDeletedAsync(c), Is.False);
    }

    [Test]
    public async Task SelectedCanBeSentToImport()
    {
        var collection = await CreateAsync(3);
        await OpenCollectionAsync(collection);
        await Item(3).ClickAsync();
        await Item(1).ClickAsync();
        await ChooseAsync("Collection", "Send selected to import");
        await WaitUntilAsync(async () => (await Server.Database.GetUploadSectionsAsync())
            .Any(s => s.Media.Select(m => m.Id).Intersect(collection.MediaIds)
                .SequenceEqual([collection.MediaIds[0], collection.MediaIds[2]])));
    }

    [Test]
    public async Task CollectionCanBeDeletedAndRestored()
    {
        var collection = await CreateAsync(2);
        await OpenCollectionAsync(collection);
        await ChooseAsync("Collection", "Delete collection");
        await Expect(Dialog).ToContainTextAsync("2 non-deleted image(s) would become orphaned and will eventually " +
            "be moved to the Uncategorized collection. Continue?");
        await AnswerAsync("Delete collection?", "Cancel");
        Assert.That(await IsCollectionDeletedAsync(collection), Is.False);

        await ChooseAsync("Collection", "Delete collection");
        await AnswerAsync("Delete collection?", "Yes");
        await Expect(Page.GetByText("DELETED", new() { Exact = true })).ToBeVisibleAsync();
        Assert.That(await IsCollectionDeletedAsync(collection));

        // Can be restored even when opened later
        await Page.ReloadAsync();
        await Expect(Page.Locator("h1")).ToHaveTextAsync(collection.Name);
        await ChooseAsync("Collection", "Restore collection");
        await AnswerAsync("Restore collection?", "Cancel");
        Assert.That(await IsCollectionDeletedAsync(collection));
        await ChooseAsync("Collection", "Restore collection");
        await AnswerAsync("Restore collection?", "Yes");
        await Expect(Page.GetByText("DELETED", new() { Exact = true })).ToHaveCountAsync(0);
        Assert.That(await IsCollectionDeletedAsync(collection), Is.False);
        await Expect(Items).ToHaveCountAsync(2);
    }

    [Test]
    public async Task CollectionCanBeDeletedWithImages()
    {
        const string menuItem = "DELETE collection AND IMAGES";
        var collection = await CreateAsync(2);
        var other = await CreateAsync(0);
        var (a, b, _, _) = Ids(collection);
        await Server.Database.AddMediaToCollection([a], other.Id, 1);
        await OpenCollectionAsync(collection);

        await ChooseAsync("Collection", menuItem);
        await Expect(Dialog).ToContainTextAsync("This will mark the collection and every non-deleted image in it as " +
            "deleted. This is a dangerous operation. Continue?");
        await AnswerAsync("DELETE collection AND images?", "Cancel");

        await ChooseAsync("Collection", menuItem);
        await AnswerAsync("DELETE collection AND images?", "Yes");
        await Expect(Dialog).ToContainTextAsync("1 image(s) are also in other collections and will be marked as " +
            "deleted there too. Continue?");
        await AnswerAsync("Confirm DELETE collection AND images?", "No");
        Assert.That(await IsCollectionDeletedAsync(collection), Is.False);
        Assert.That(await IsDeletedAsync(a), Is.False);

        await ChooseAsync("Collection", menuItem);
        await AnswerAsync("DELETE collection AND images?", "Yes");
        await AnswerAsync("Confirm DELETE collection AND images?", "Yes");
        await Expect(Items).ToHaveCountAsync(0);
        Assert.That(await IsCollectionDeletedAsync(collection));
        Assert.That(await IsDeletedAsync(a));
        Assert.That(await IsDeletedAsync(b));

        // This now undoes everything
        await ChooseAsync("Collection", menuItem);
        await Expect(Dialog).ToContainTextAsync(
            "This collection is already deleted. Do you want to undo the deletion?");
        await AnswerAsync("Undo collection deletion?", "Cancel");
        await ChooseAsync("Collection", "Restore collection");
        await Expect(Dialog).ToContainTextAsync("Undo the collection and image deletion?");
        await AnswerAsync("Undo collection deletion?", "Yes");
        await AssertShownAsync(a, b);
        Assert.That(await IsCollectionDeletedAsync(collection), Is.False);
        Assert.That(await IsDeletedAsync(a), Is.False);
    }

    [Test]
    public async Task UncategorizedCannotBeDeleted()
    {
        await OpenAsync("/collection/1");
        await Expect(Statistics).ToBeVisibleAsync();
        await OpenMenuAsync("Collection");
        await Expect(MenuItem("Delete collection")).ToBeDisabledAsync();
        await Expect(MenuItem("DELETE collection AND IMAGES")).ToBeDisabledAsync();
    }

    // Special modes

    [Test]
    public async Task PairedImageMode()
    {
        AllowBrowserErrors = true;
        var collection = await CreateAsync(2);
        await OpenCollectionAsync(collection);
        await ChooseAsync("Tools", "Paired image mode");
        await WaitUntilAsync(async () =>
            (await Server.Database.GetCollectionAsync(collection.Id))!.ImageGroupSize == 2);
        await OpenMenuAsync("Tools");
        await Expect(MenuItem("Paired image mode")).ToHaveAttributeAsync("aria-checked", "true");
        await Page.Keyboard.PressAsync("Escape");

        // Pairs can't be broken
        await Item(1).ClickAsync();
        await ChooseAsync("Collection", "Remove Selected");
        await AnswerAsync("Remove selected media?", "Yes");
        await Expect(Dialog).ToContainTextAsync("Failed to remove selected media");
        await Expect(Dialog).ToContainTextAsync("groups of 2");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Items).ToHaveCountAsync(2);

        await ChooseAsync("Tools", "Paired image mode");
        await WaitUntilAsync(async () =>
            (await Server.Database.GetCollectionAsync(collection.Id))!.ImageGroupSize == 1);

        // Not possible with an odd number of images
        await Server.Database.RemoveMediaFromCollectionAsync(collection.Id, [collection.MediaIds[0]]);
        await Expect(Items).ToHaveCountAsync(1);
        await ChooseAsync("Tools", "Paired image mode");
        await Expect(Dialog).ToContainTextAsync("Failed to change paired image mode");
        await Page.Keyboard.PressAsync("Escape");
        await OpenMenuAsync("Tools");
        await Expect(MenuItem("Paired image mode")).ToHaveAttributeAsync("aria-checked", "false");
    }

    [Test]
    public async Task ItemsCanBeSortedByVisualSimilarity()
    {
        var collection = await CreateAsync(6);
        var ids = collection.MediaIds;
        await Server.Database.ReorderCollection(collection.Id, [ids[0], ids[5], ids[1], ids[4], ids[2], ids[3]]);
        var expected = await GetSimilarityOrderAsync(
            await Server.API.StartCollectionVisualSimilaritySort(collection.Id));

        await OpenCollectionAsync(collection);
        await Search.FillAsync($"{collection.Name} 1");
        await Expect(Items).ToHaveCountAsync(1);
        await ChooseAsync("View", "Sort by visual similarity");
        await Expect(SimilarityStatus).ToHaveTextAsync(
            "Visual similarity sorting complete. Most similar images are first (or last if reversed).");

        // The search is cleared as this needs everything
        await Expect(Search).ToHaveValueAsync(string.Empty);
        await Expect(Search).ToBeDisabledAsync();
        await Expect(Sort).ToBeDisabledAsync();
        await AssertShownAsync(expected);
        await Reverse.CheckAsync();
        await AssertShownAsync(expected.Reverse().ToArray());

        // Items can't be moved now
        await DragAsync(Item(1), Item(3), 0.8f);
        await Expect(SaveButton).ToHaveCountAsync(0);
        await AssertShownAsync(expected.Reverse().ToArray());

        await Reverse.UncheckAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Exit special mode" }).ClickAsync();
        await AssertShownAsync(ids[0], ids[5], ids[1], ids[4], ids[2], ids[3]);
        await Expect(SimilarityStatus).ToHaveCountAsync(0);
        await Expect(Search).ToBeEnabledAsync();
    }

    [Test]
    public async Task GoingBackLeavesSimilarityMode()
    {
        await OpenCollectionAsync(Shared.Birds, "?search=1");
        await Expect(Items).ToHaveCountAsync(1);
        await ChooseAsync("View", "Sort by visual similarity");
        await Expect(SimilarityStatus).ToContainTextAsync("complete");
        await Expect(Items).ToHaveCountAsync(5);
        await Page.GoBackAsync();
        await Expect(SimilarityStatus).ToHaveCountAsync(0);
        await Expect(Search).ToHaveValueAsync("1");
        await Expect(Items).ToHaveCountAsync(1);
    }

    [Test]
    public async Task MostSimilarToSelectionCanBeFound()
    {
        var collection = await CreateAsync(5);
        var selected = collection.MediaIds[3];
        await OpenCollectionAsync(collection);
        await ChooseAsync("View", "Find most similar images to current selection");
        await Expect(Dialog).ToContainTextAsync("Select at least one image first.");
        await Page.Keyboard.PressAsync("Escape");

        var expected = await GetSimilarityOrderAsync(
            await Server.API.StartCollectionVisualSimilaritySort(collection.Id, [selected]));
        await Item(4).ClickAsync();
        await ChooseAsync("View", "Find most similar images to current selection");
        await Expect(SimilarityStatus).ToContainTextAsync("Visual similarity sorting complete.");
        await AssertShownAsync(expected);
        await Expect(Item(1)).ToHaveAttributeAsync("data-key", $"Media-{selected}");
    }

    [Test]
    public async Task SimilarityProgressAndFailuresAreShown()
    {
        var response = """
            {"operationId":1,"mainStatusText":"Sorting","message":"Loaded 1 of 2 images","completionFraction":0.255}
            """;
        await Page.RouteAsync(OperationRoute, route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = response,
        }));

        await OpenCollectionAsync(Shared.Birds);
        await ChooseAsync("View", "Sort by visual similarity");
        await Expect(SimilarityStatus).ToHaveTextAsync(
            new Regex("^Visual similarity mode: 25[.,]5% — Loaded 1 of 2 images$"));
        await SaveAllScreenshotsAsync("similarity");

        // Exiting while this is still running
        await Page.GetByRole(AriaRole.Button, new() { Name = "Exit special mode" }).ClickAsync();
        await Expect(SimilarityStatus).ToHaveCountAsync(0);

        await ChooseAsync("View", "Sort by visual similarity");
        await Expect(SimilarityStatus).ToContainTextAsync("Loaded 1 of 2 images");
        response = """{"operationId":-1,"mainStatusText":"Operation not found","error":true}""";
        await Expect(SimilarityStatus).ToHaveTextAsync("Visual similarity sorting failed or was lost.");
    }

    // Appearance and errors

    [Test]
    public async Task FailedLoadCanBeRetried()
    {
        AllowBrowserErrors = true;
        await Page.RouteAsync("**/api/v1/collection/*/contents*", route => route.AbortAsync());
        await OpenAsync($"/collection/{Shared.Birds.Id}");
        await Expect(Dialog).ToContainTextAsync("Failed to load collection");
        await Page.Keyboard.PressAsync("Escape");
        await Page.UnrouteAsync("**/api/v1/collection/*/contents*");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Retry" }).ClickAsync();
        await Expect(Items).ToHaveCountAsync(5);
    }

    [Test]
    public async Task LooksRight()
    {
        var tag = TestData.UniqueName("quite a long tag for the collection").ToLowerInvariant();
        var tagId = await Server.Database.CreateTagAsync(tag, TagCategory.DescribeCharacterObject);
        var collection = await CreateAsync(12);
        await Server.Database.AddAppliedTagToCollectionAsync(collection.Id, tagId, null, null, null);
        await OpenCollectionAsync(collection);
        await Expect(Page.Locator(".tags")).ToHaveTextAsync(tag);
        await DragAsync(Item(1), Item(3), 0.8f);
        await Item(2).ClickAsync();
        await SaveAllScreenshotsAsync("collection");
        await OpenMenuAsync("Collection");
        await SaveScreenshotAsync("menu");
        await Page.Keyboard.PressAsync("Escape");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private static (long A, long B, long C, long D) Ids(TestCollection collection)
    {
        var ids = collection.MediaIds;
        return (ids[0], ids[1], ids.ElementAtOrDefault(2), ids.ElementAtOrDefault(3));
    }

    private Task<TestCollection> CreateAsync(int imageCount)
    {
        return Data.CreateCollectionAsync(TestData.UniqueName("Viewed"), imageCount);
    }

    private async Task OpenCollectionAsync(TestCollection collection, string query = "")
    {
        await OpenAsync($"/collection/{collection.Id}{query}");
        await Expect(Page.Locator("h1")).ToHaveTextAsync(collection.Name);
    }

    /// <param name="number">Starting from 1</param>
    private ILocator Item(int number)
    {
        return Items.Nth(number - 1);
    }

    private ILocator MenuItem(string name)
    {
        return Page.Locator(".menu:popover-open .dropdown-item")
            .Filter(new() { HasTextRegex = new Regex($"^\\s*✓?\\s*{Regex.Escape(name)}\\s*$") });
    }

    private Task OpenMenuAsync(string menu)
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = menu, Exact = true }).ClickAsync();
    }

    private async Task ChooseAsync(string menu, string item)
    {
        await OpenMenuAsync(menu);
        await MenuItem(item).ClickAsync();
    }

    private async Task AnswerAsync(string title, string answer)
    {
        await Expect(Dialog).ToContainTextAsync(title);
        await Dialog.GetByRole(AriaRole.Button, new() { Name = answer, Exact = true }).ClickAsync();
        await Expect(Page.Locator("dialog[open]", new() { HasText = title })).ToHaveCountAsync(0);
    }

    private async Task AssertShownAsync(params long[] mediaIds)
    {
        await Expect(Items).ToHaveCountAsync(mediaIds.Length);
        for (var i = 0; i < mediaIds.Length; ++i)
            await Expect(Item(i + 1)).ToHaveAttributeAsync("data-key", $"Media-{mediaIds[i]}");
    }

    private async Task AssertOrderAsync(TestCollection collection, params long[] mediaIds)
    {
        var contents = await Server.Database.GetCollectionContents(collection.Id);
        Assert.That(contents.Select(m => m.Id), Is.EqualTo(mediaIds));
    }

    private async Task<bool> IsDeletedAsync(long mediaId)
    {
        return (await Server.Database.GetConfiguredMediaAsync(mediaId, false))!.IsDeleted;
    }

    private async Task<bool> IsCollectionDeletedAsync(TestCollection collection)
    {
        return (await Server.Database.GetDeletedCollectionsAsync(1000)).Any(c => c.Id == collection.Id);
    }

    private async Task<long[]> GetSimilarityOrderAsync(long operationId)
    {
        await WaitUntilAsync(async () => (await Server.API.GetOperationStatus(operationId)).Completed);
        return (await Server.API.GetCollectionVisualSimilarityOrder(operationId)).ToArray();
    }

    private async Task ScrollAsync(int position)
    {
        await Page.Locator(".media-grid").EvaluateAsync("(element, top) => element.scrollTop = top", position);
        await WaitForScrollAsync(position);

        // The position is stored when the browser sends the event about it
        await Page.EvaluateAsync("() => new Promise(done => requestAnimationFrame(() => setTimeout(done)))");
    }

    private Task WaitForScrollAsync(int position)
    {
        return Page.WaitForFunctionAsync(
            "top => Math.abs(document.querySelector('.media-grid').scrollTop - top) < 1", position);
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
