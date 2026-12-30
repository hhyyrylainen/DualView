using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests restoring deleted items. Has its own server as the page lists everything that has been deleted.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class RestoreDeletedTests : WebTestBase
{
    private const int PageSize = 100;

    private TestServer server = null!;

    protected override TestServer Server => server;

    private ILocator MediaItems => Page.Locator(".media-item");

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

    [Test]
    public async Task FolderIsRestored()
    {
        var name = TestData.UniqueName("Folder");
        var id = await Data.CreateFolderAsync(name);
        await server.Database.DeleteMediaFolderAsync(id);

        await OpenAsync("/deleted");
        await RestoreButton(name).ClickAsync();
        await Expect(RestoreButton(name)).ToHaveCountAsync(0);
        await Expect(Dialog).ToHaveCountAsync(0);
        Assert.That((await server.Database.GetMediaFoldersAsync(MediaFolderInfo.RootFolderId)).Any(f => f.Id == id));
    }

    [Test]
    public async Task CollectionIsRestored()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Collection"), 1);
        var other = await Data.CreateCollectionAsync(TestData.UniqueName("Other"), 1);
        await server.Database.DeleteCollectionAsync(collection.Id);
        await server.Database.DeleteCollectionAsync(other.Id);

        await OpenAsync("/deleted");
        await Page.GetByRole(AriaRole.Navigation, new() { Name = "Type of deleted items" })
            .GetByRole(AriaRole.Link, new() { Name = "Collections" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"/deleted\?tab=collections$"));
        await RestoreButton(collection.Name).ClickAsync();
        await Expect(RestoreButton(collection.Name)).ToHaveCountAsync(0);
        await Expect(RestoreButton(other.Name)).ToBeVisibleAsync();
        Assert.That((await server.Database.GetCollectionAsync(collection.Id))?.Name, Is.EqualTo(collection.Name));
        Assert.That((await server.Database.GetDeletedCollectionsAsync(100)).Select(c => c.Id),
            Does.Contain(other.Id).And.Not.Contain(collection.Id));
    }

    [Test]
    public async Task MediaIsRestored()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Media"), 3);
        await server.Database.DeleteMediaAsync(collection.MediaIds[0]);
        await server.Database.DeleteMediaAsync(collection.MediaIds[1]);

        await OpenAsync("/deleted?tab=media");
        var first = Item(collection.MediaIds[0]);
        await Expect(first).ToBeVisibleAsync();
        await Page.WaitForFunctionAsync(
            $"() => document.querySelector('[data-key=\"Media-{collection.MediaIds[0]}\"] img')?.naturalWidth > 0");
        await Expect(first.GetByRole(AriaRole.Link))
            .ToHaveAttributeAsync("href", new Regex($"view/{collection.MediaIds[0]}$"));

        await RestoreButton($"{collection.Name} 1.png").ClickAsync();
        await Expect(first).ToHaveCountAsync(0);
        await Expect(Item(collection.MediaIds[1])).ToBeVisibleAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await AssertDeletedAsync(collection.MediaIds[0], false);
        await AssertDeletedAsync(collection.MediaIds[1], true);

        // Also in the menu
        await Item(collection.MediaIds[1]).ClickAsync(new() { Button = MouseButton.Right });
        await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Restore", Exact = true }).ClickAsync();
        await Expect(Item(collection.MediaIds[1])).ToHaveCountAsync(0);
        await AssertDeletedAsync(collection.MediaIds[1], false);
    }

    [Test]
    public async Task UnbalancedPairedCollectionsAreWarnedAbout()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Pairs"), 4);
        await server.Database.SetCollectionImageGroupSizeAsync(collection.Id, 2);
        await server.Database.DeleteMediaAsync(collection.MediaIds[0]);
        await server.Database.DeleteMediaAsync(collection.MediaIds[1]);

        await OpenAsync("/deleted?tab=media");
        await RestoreButton($"{collection.Name} 1.png").ClickAsync();
        await Expect(Dialog).ToContainTextAsync(
            $"Restoring this image made these paired collections unbalanced: {collection.Name}.");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "OK" }).ClickAsync();

        // Balanced again
        await RestoreButton($"{collection.Name} 2.png").ClickAsync();
        await Expect(Item(collection.MediaIds[1])).ToHaveCountAsync(0);
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    [Test]
    public async Task MediaHasPages()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Many"), PageSize + 5);
        foreach (var id in collection.MediaIds)
            await server.Database.DeleteMediaAsync(id);

        var deleted = await server.Database.GetDeletedMediaAsync(1000);
        Assert.That(deleted.Count, Is.LessThan(PageSize * 2));

        await OpenAsync("/deleted?tab=media");
        await Expect(MediaItems).ToHaveCountAsync(PageSize);
        await Expect(Page.GetByText("Page 1")).ToBeVisibleAsync();
        await Expect(Button("Previous")).ToBeDisabledAsync();
        await Expect(MediaItems.First).ToHaveAttributeAsync("data-key", $"Media-{collection.MediaIds[^1]}");
        await SaveAllScreenshotsAsync("media");

        await Button("Next").ClickAsync();
        await Expect(Page).ToHaveURLAsync(new Regex(@"tab=media&page=2$"));
        await Expect(MediaItems).ToHaveCountAsync(deleted.Count - PageSize);
        await Expect(Button("Next")).ToBeDisabledAsync();
        await Page.GoBackAsync();
        await Expect(MediaItems).ToHaveCountAsync(PageSize);
        await Expect(Button("Next")).ToBeEnabledAsync();

        // Goes back when everything on the page is restored
        await Button("Next").ClickAsync();
        await Expect(MediaItems).ToHaveCountAsync(deleted.Count - PageSize);
        await WaitForConnectionAsync();
        foreach (var media in deleted.Skip(PageSize))
            await server.Database.RestoreMediaAsync(media.Id);

        await Expect(Page.GetByText("Page 1")).ToBeVisibleAsync();
        await Expect(MediaItems).ToHaveCountAsync(PageSize);
        await Expect(Button("Next")).ToBeDisabledAsync();
    }

    [Test]
    public async Task ChangesElsewhereAreShown()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Live"), 1);
        await OpenAsync("/deleted?tab=media");
        await WaitForConnectionAsync();
        await server.Database.DeleteMediaAsync(collection.MediaIds[0]);
        await Expect(Item(collection.MediaIds[0])).ToBeVisibleAsync();

        await OpenAsync("/deleted?tab=collections");
        await WaitForConnectionAsync();
        await server.Database.DeleteCollectionAsync(collection.Id);
        await Expect(RestoreButton(collection.Name)).ToBeVisibleAsync();
        await server.Database.RestoreCollectionAsync(collection.Id);
        await Expect(RestoreButton(collection.Name)).ToHaveCountAsync(0);
    }

    [Test]
    public async Task FailuresAreShown()
    {
        AllowBrowserErrors = true;
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Failing"), 0);
        await server.Database.DeleteCollectionAsync(collection.Id);
        await OpenAsync("/deleted?tab=collections");
        await Page.RouteAsync("**/api/v1/collection/*/restore", route => route.AbortAsync());
        await RestoreButton(collection.Name).ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to restore collection");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(RestoreButton(collection.Name)).ToBeEnabledAsync();

        await Page.RouteAsync("**/api/v1/mediaFolder/deleted*", route => route.AbortAsync());
        await Page.GetByRole(AriaRole.Link, new() { Name = "Folders" }).ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to load deleted folders");
    }

    [Test]
    public async Task LooksRight()
    {
        foreach (var name in new[] { "Landscapes", "A folder with quite a long name that needs more than one line" })
        {
            await server.Database.DeleteMediaFolderAsync(await Data.CreateFolderAsync(TestData.UniqueName(name)));
        }

        await OpenAsync("/deleted");
        await Expect(Page.GetByText("Landscapes")).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("folders");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
        await OpenAsync("/deleted?tab=media");
        await Expect(Button("Next")).ToBeVisibleAsync();
        await AssertNoHorizontalOverflowAsync();
    }

    private ILocator Item(long mediaId)
    {
        return Page.Locator($"[data-key='Media-{mediaId}']");
    }

    private ILocator RestoreButton(string name)
    {
        return Button($"Restore {name}");
    }

    private ILocator Button(string name)
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    private async Task AssertDeletedAsync(long mediaId, bool deleted)
    {
        var isDeleted = (await server.Database.GetDeletedMediaAsync(1000)).Any(m => m.Id == mediaId);
        Assert.That(isDeleted, Is.EqualTo(deleted));
    }
}
