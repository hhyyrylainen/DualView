using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ReorderTests : WebTestBase
{
    private ILocator ApplyButton => Page.GetByRole(AriaRole.Button, new() { Name = "Apply" });

    [Test]
    public async Task ItemsCanBeMovedThroughWorkspace()
    {
        var collection = await CreateAsync(5);
        var ids = collection.MediaIds;
        await OpenReorderAsync(collection);
        await Expect(ApplyButton).ToBeDisabledAsync();

        await SelectAsync("Main List", 1, 3);
        await ToWorkspaceAsync();
        await AssertShownAsync("Main List", ids[1], ids[3], ids[4]);
        await AssertShownAsync("Workspace", ids[0], ids[2]);
        await Expect(Page.Locator(".selected")).ToHaveCountAsync(0);

        // In front of the first selected one
        await SelectAsync("Main List", 2, 3);
        await SelectAsync("Workspace", 2);
        await FromWorkspaceAsync();
        await AssertShownAsync("Main List", ids[1], ids[2], ids[3], ids[4]);
        await AssertShownAsync("Workspace", ids[0]);

        // To the end when nothing is selected. The previous selection is still there.
        await SelectAsync("Main List", 3, 4);
        await SelectAsync("Workspace", 1);
        await FromWorkspaceAsync();
        await AssertShownAsync("Main List", ids[1], ids[2], ids[3], ids[4], ids[0]);
        await AssertShownAsync("Workspace");

        await AssertOrderAsync(collection, ids.ToArray());
        await ApplyButton.ClickAsync();
        await Expect(ApplyButton).ToBeDisabledAsync();
        await AssertOrderAsync(collection, ids[1], ids[2], ids[3], ids[4], ids[0]);

        await Page.GetByRole(AriaRole.Link, new() { Name = "Close" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/collection/{collection.Id}$"));
        await Expect(Page.Locator(".media-item").First).ToHaveAttributeAsync("data-key", $"Media-{ids[1]}");
    }

    [Test]
    public async Task WorkspaceNeedsSelection()
    {
        await OpenReorderAsync(Shared.Birds);
        await FromWorkspaceAsync();
        await Expect(Dialog).ToContainTextAsync("Select something in the main view to insert in front of first");
    }

    [Test]
    public async Task ItemsLeftInWorkspaceGoToTheEnd()
    {
        var collection = await CreateAsync(4);
        var ids = collection.MediaIds;
        await OpenReorderAsync(collection);
        await WaitForConnectionAsync();
        await SelectAsync("Main List", 1, 2);
        await ToWorkspaceAsync();
        await ApplyButton.ClickAsync();
        await Expect(ApplyButton).ToBeDisabledAsync();
        await AssertOrderAsync(collection, ids[2], ids[3], ids[0], ids[1]);

        // The update from the server doesn't empty the workspace
        await Page.WaitForTimeoutAsync(500);
        await AssertShownAsync("Main List", ids[2], ids[3]);
        await AssertShownAsync("Workspace", ids[0], ids[1]);
    }

    [Test]
    public async Task LeavingWithChangesAsks()
    {
        var collection = await CreateAsync(3);
        var ids = collection.MediaIds;
        await OpenReorderAsync(collection);
        await SelectAsync("Main List", 1);
        await ToWorkspaceAsync();

        var close = Page.GetByRole(AriaRole.Link, new() { Name = "Close" });
        await close.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Discard unsaved order?");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await AssertShownAsync("Workspace", ids[0]);

        await close.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex($"/collection/{collection.Id}$"));
        await AssertOrderAsync(collection, ids.ToArray());
    }

    [Test]
    public async Task ChangesElsewhereKeepNewOrder()
    {
        var collection = await CreateAsync(5);
        var other = await CreateAsync(1);
        var ids = collection.MediaIds;
        await OpenReorderAsync(collection);
        await WaitForConnectionAsync();

        // Without changes the order is just updated
        await Server.Database.ReorderCollection(collection.Id, [ids[1], ids[0], ids[2], ids[3], ids[4]]);
        await AssertShownAsync("Main List", ids[1], ids[0], ids[2], ids[3], ids[4]);

        await SelectAsync("Main List", 1, 2);
        await ToWorkspaceAsync();
        await SelectAsync("Workspace", 2);
        await FromWorkspaceAsync();
        await AssertShownAsync("Main List", ids[2], ids[3], ids[4], ids[0]);

        await Server.Database.RemoveMediaFromCollectionAsync(collection.Id, [ids[3]]);
        await AssertShownAsync("Main List", ids[2], ids[4], ids[0]);
        await Server.Database.AddMediaToCollection(other.MediaIds, collection.Id, 100);
        await AssertShownAsync("Main List", ids[2], ids[4], other.MediaIds[0], ids[0]);
        await AssertShownAsync("Workspace", ids[1]);

        await Server.Database.DeleteMediaAsync(ids[1]);
        await AssertShownAsync("Workspace");
    }

    [Test]
    public async Task FailuresAreShown()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/collection/99999999/reorder");
        await Expect(Page.GetByText("Collection not found")).ToBeVisibleAsync();

        var collection = await CreateAsync(2);
        await OpenReorderAsync(collection);
        await SelectAsync("Main List", 1);
        await ToWorkspaceAsync();
        await Page.RouteAsync("**/api/v1/collection/*/reorder", route => route.AbortAsync());
        await ApplyButton.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to apply new order");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(ApplyButton).ToBeEnabledAsync();
    }

    [Test]
    public async Task LooksRight()
    {
        await OpenReorderAsync(Shared.Large);
        await Expect(List("Main List").Locator(".media-item")).ToHaveCountAsync(250);
        await SelectAsync("Main List", 1, 3);
        await ToWorkspaceAsync();
        await SelectAsync("Main List", 2);
        await SaveAllScreenshotsAsync("reorder");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private Task<TestCollection> CreateAsync(int imageCount)
    {
        return Data.CreateCollectionAsync(TestData.UniqueName("Reordered"), imageCount);
    }

    private async Task OpenReorderAsync(TestCollection collection)
    {
        await OpenAsync($"/collection/{collection.Id}/reorder");
        await Expect(Page.Locator("h1")).ToHaveTextAsync($"Reorder Collection: {collection.Name}");
    }

    private ILocator List(string name)
    {
        return Page.GetByRole(AriaRole.Listbox, new() { Name = name });
    }

    /// <summary>
    ///   Clicks items, with numbers starting from 1
    /// </summary>
    private async Task SelectAsync(string list, params int[] numbers)
    {
        foreach (var number in numbers)
            await List(list).Locator(".media-item").Nth(number - 1).ClickAsync();
    }

    private Task ToWorkspaceAsync()
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = "Move to workspace" }).ClickAsync();
    }

    private Task FromWorkspaceAsync()
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = "Move from workspace" }).ClickAsync();
    }

    private async Task AssertShownAsync(string list, params long[] mediaIds)
    {
        var items = List(list).Locator(".media-item");
        await Expect(items).ToHaveCountAsync(mediaIds.Length);
        for (var i = 0; i < mediaIds.Length; ++i)
            await Expect(items.Nth(i)).ToHaveAttributeAsync("data-key", $"Media-{mediaIds[i]}");
    }

    private async Task AssertOrderAsync(TestCollection collection, params long[] mediaIds)
    {
        var contents = await Server.Database.GetCollectionContents(collection.Id);
        Assert.That(contents.Select(m => m.Id), Is.EqualTo(mediaIds));
    }
}
