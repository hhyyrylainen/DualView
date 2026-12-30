using System.Net.Http.Json;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests things that need multiple pages, usually in multiple tabs at the same time. Has its own server, as it is also
///   restarted.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class WorkflowTests : WebTestBase
{
    private TestServer server = null!;

    protected override TestServer Server => server;

    private ILocator Items => Page.Locator(".media-item");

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
    public async Task UploadedImageCanBeImportedAndEdited()
    {
        const string thumbnailSize = "() => { const image = document.querySelector('img.thumbnail'); " +
            "return image?.complete ? image.naturalWidth / image.naturalHeight : 0; }";

        var name = TestData.UniqueName("Whole workflow");
        await OpenAsync("/upload");
        await Page.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
        {
            Name = "uploaded.png",
            MimeType = "image/png",
            Buffer = Data.CreateUniqueImage(200, 100),
        });
        await Page.GetByLabel("Upload section name").FillAsync(name);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload", Exact = true }).ClickAsync();
        await Expect(Page.GetByText("Uploaded 1 file")).ToBeVisibleAsync();

        await OpenAsync("/import");
        var section = Page.GetByLabel($"Import section {name}");
        await Expect(section.GetByLabel("Collection name")).ToHaveValueAsync(name);
        await section.GetByRole(AriaRole.Button, new() { Name = "Import", Exact = true }).ClickAsync();
        await Expect(section).ToHaveCountAsync(0);

        var (collections, _) = await server.Database.GetMediaFolderContents(MediaFolderInfo.RootFolderId, 0, 10,
            FolderSortColumn.Name, SortDirection.Ascending, name, true);
        var collection = collections.Single(c => c.Name == name);
        await OpenAsync($"/collection/{collection.Id}");
        await WaitForConnectionAsync();
        await Page.WaitForFunctionAsync($"() => Math.abs(({thumbnailSize})() - 2) < 0.1");

        // Edited in another tab, where the editor is opened from the viewer
        await Items.First.DblClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Image", Exact = true }).ClickAsync();
        var editor = await Context.RunAndWaitForPageAsync(() =>
            Page.GetByRole(AriaRole.Menuitem, new() { Name = "Edit This..." })
                .ClickAsync(new() { Modifiers = [KeyboardModifier.ControlOrMeta] }));
        await editor.GetByLabel("Left", new() { Exact = true }).FillAsync("150", new() { Timeout = 30000 });
        var saveButton = editor.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true });
        await saveButton.ClickAsync();
        await Expect(saveButton).ToBeDisabledAsync();

        await Expect(Page.Locator("dialog[open]")).ToContainTextAsync("50x100");
        await Page.Keyboard.PressAsync("Escape");
        await Page.WaitForFunctionAsync($"() => Math.abs(({thumbnailSize})() - 0.5) < 0.1");
    }

    [Test]
    public async Task SendingToImportUpdatesImporterInAnotherTab()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Sent"), 3);
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Receiving"), 1);
        await server.Database.SetUploadSectionActiveAsync(section.Id);

        var importer = await OpenTabAsync("/import");
        await WaitForConnectionAsync(importer);
        var importSection = importer.GetByLabel($"Import section {section.Name}");
        await Expect(importSection).ToContainTextAsync("Images: 1");

        await OpenAsync($"/collection/{collection.Id}");
        await Items.First.ClickAsync();
        await Items.Nth(1).ClickAsync(new() { Modifiers = [KeyboardModifier.Shift] });
        await ChooseAsync("Collection", "Send selected to import");
        await Expect(importSection).ToContainTextAsync("Images: 3");

        // Importing to the same collection doesn't duplicate anything there
        await Expect(Items).ToHaveCountAsync(3);
    }

    [Test]
    public async Task ImportedImagesAppearInOpenCollection()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Target"), 1);
        var section = await Data.CreateSectionAsync(collection.Name, 2, "added");

        await OpenAsync($"/collection/{collection.Id}");
        await Expect(Items).ToHaveCountAsync(1);
        await WaitForConnectionAsync();

        var importer = await OpenTabAsync($"/import/section/{section.Id}");
        await importer.GetByRole(AriaRole.Button, new() { Name = "Import", Exact = true }).ClickAsync();
        await Expect(Items).ToHaveCountAsync(3);
        await Expect(Page.Locator(".statistics")).ToHaveTextAsync("3 images");

        // Opened in the viewer from the collection
        await Items.Last.DblClickAsync();
        await Expect(Page.Locator("dialog[open]")).ToContainTextAsync("(3 / 3)");
    }

    [Test]
    public async Task CollectionCoverIsUpdated()
    {
        var folder = TestData.UniqueName("Covers");
        var folderId = await Data.CreateFolderAsync(folder);
        var name = TestData.UniqueName("Cover");
        var collection = await Data.CreateCollectionFromFilesAsync(name,
            [("wide.png", Data.CreateUniqueImage(200, 100)), ("tall.png", Data.CreateUniqueImage(50, 200))]);
        await server.Database.AddCollectionToFolder(collection.Id, folderId);

        await OpenAsync($"/?path=/{folder}");
        await WaitForConnectionAsync();
        await WaitForCoverAsync(2);

        // Reordered
        await server.Database.ReorderCollection(collection.Id, [collection.MediaIds[1], collection.MediaIds[0]]);
        await WaitForCoverAsync(0.25);

        // Cropped
        var cover = await server.Database.GetConfiguredMediaAsync(collection.MediaIds[1], false);
        cover!.MediaFile.CropBottom = 150;
        await server.Database.SaveConfiguredMediaAsync(cover);
        await WaitForCoverAsync(1);
        return;

        Task WaitForCoverAsync(double aspectRatio)
        {
            return Page.WaitForFunctionAsync("""
                ratio => {
                    const image = document.querySelector("img.thumbnail");
                    return image?.complete && Math.abs(image.naturalWidth / image.naturalHeight - ratio) < 0.1 * ratio;
                }
                """, aspectRatio);
        }
    }

    [Test]
    public async Task CreatedMissingTagDisappears()
    {
        var name = TestData.UniqueName("missing").ToLowerInvariant();
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Missing tag"), 1);
        using var response = await server.HttpClient.PostAsJsonAsync("/api/v1/missingTag/report",
            new MissingTagDTO { Tag = name, Target = MissingTagTarget.UploadSection, TargetId = section.Id });
        response.EnsureSuccessStatusCode();

        await OpenAsync("/import?tab=missing-tags");
        await WaitForConnectionAsync();
        var row = Page.GetByLabel("Missing tags", new() { Exact = true }).GetByRole(AriaRole.Listitem)
            .Filter(new() { HasText = name });
        await Expect(row).ToHaveCountAsync(1);

        var manager = await Context.RunAndWaitForPageAsync(() =>
            row.GetByText("Create", new() { Exact = true }).ClickAsync());
        await Expect(manager.GetByRole(AriaRole.Region, new() { Name = "Create New Tag" })
            .GetByLabel("Name:")).ToHaveValueAsync(name, new() { Timeout = 30000 });
        await manager.GetByText("Create Tag", new() { Exact = true }).ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
    }

    [Test]
    public async Task DeletedImageCanBeRestored()
    {
        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Undo"), 2);
        await OpenAsync($"/collection/{collection.Id}");
        await WaitForConnectionAsync();

        var viewer = await OpenTabAsync($"/view/{collection.MediaIds[0]}?collection={collection.Id}");
        await ChooseAsync("Image", "Delete this", viewer);
        await Expect(Items).ToHaveCountAsync(1);
        await ChooseAsync("Image", "Restore this", viewer);
        await Expect(Items).ToHaveCountAsync(2);

        // The removal of an image can be undone, and it returns to the same place
        await Items.First.ClickAsync();
        await ChooseAsync("Collection", "Remove Selected");
        await Page.Locator("dialog[open]").GetByText("Yes", new() { Exact = true }).ClickAsync();
        await Expect(Items).ToHaveCountAsync(1);
        await ChooseAsync("Collection", "Undo remove");
        await Expect(Page.Locator(".media-name"))
            .ToHaveTextAsync([$"{collection.Name} 1.png", $"{collection.Name} 2.png"]);
    }

    [Test]
    public async Task PagesContinueAfterServerRestart()
    {
        // Browsers log failed connections
        AllowBrowserErrors = true;

        var collection = await Data.CreateCollectionAsync(TestData.UniqueName("Restart"), 1);
        var section = await Data.CreateSectionAsync(TestData.UniqueName("Restarted"), 1);
        await OpenAsync($"/collection/{collection.Id}");
        await WaitForConnectionAsync();
        var importer = await OpenTabAsync("/import");
        await WaitForConnectionAsync(importer);
        var name = importer.GetByLabel($"Import section {section.Name}").GetByLabel("Collection name");
        await Expect(name).ToHaveValueAsync(section.Name);

        await server.StopAsync();
        await Expect(Page.Locator(".connection-ok")).ToHaveCountAsync(0, new() { Timeout = 30000 });
        await server.StartAsync();

        // Changed before the page has connected again, so the page must notice this by itself
        var added = await Data.CreateSectionAsync(TestData.UniqueName("Added"), 1);
        await server.Database.AddMediaToCollection(added.MediaIds, collection.Id, 10);

        await WaitForConnectionAsync();
        await WaitForConnectionAsync(importer);
        await Expect(Items).ToHaveCountAsync(2);
        await Expect(importer.GetByLabel($"Import section {added.Name}")).ToBeVisibleAsync();

        // Live updates also work again
        await server.Database.AddMediaToCollection(section.MediaIds, collection.Id, 20);
        await Expect(Items).ToHaveCountAsync(3);
    }

    private async Task ChooseAsync(string menu, string item, IPage? page = null)
    {
        page ??= Page;
        await page.GetByRole(AriaRole.Button, new() { Name = menu, Exact = true }).ClickAsync();
        await page.GetByRole(AriaRole.Menuitem, new() { Name = item, Exact = true }).ClickAsync();
    }
}
