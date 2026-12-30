using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the maintenance page. Has its own server as the operations affect everything on it.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class MaintenanceTests : WebTestBase
{
    private TestServer server = null!;
    private TestCollection collection = null!;

    protected override TestServer Server => server;

    private ILocator Results => Page.GetByRole(AriaRole.List, new() { Name = "Results" })
        .GetByRole(AriaRole.Listitem);

    [OneTimeSetUp]
    public async Task StartServer()
    {
        server = await TestServer.StartNewAsync();
        collection = await server.Data.CreateCollectionAsync("Maintained", 3);
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (server != null!)
            await server.DisposeAsync();
    }

    [Test]
    public async Task ImageCheckReportsProblems()
    {
        await OpenAsync("/maintenance");
        await Expect(Page.GetByText("Idle")).ToBeVisibleAsync();
        await RunAsync("Check Image Files");
        await Expect(Results).ToHaveTextAsync(new[]
        {
            new Regex("Starting image exist check"), new Regex(@"Started image check operation: \d+"),
            new Regex("The image check has ended"),
        });
        await Expect(Page.GetByText("Idle")).ToBeVisibleAsync();

        await Button("Clear Results").ClickAsync();
        await Expect(Results).ToHaveCountAsync(0);

        var file = await UploadBrokenImageAsync();
        await RunAsync("Check Image Files");
        await Expect(Results.Last).ToContainTextAsync("The image check found problems");
        await Expect(Results.Last).ToContainTextAsync(file);
        await SaveAllScreenshotsAsync("results");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    [Test]
    public async Task ThumbnailsAreDeleted()
    {
        using var response = await server.HttpClient.GetAsync(
            $"/api/v1/MediaContent/{collection.MediaIds[0]}/thumbnail");
        Assert.That(response.IsSuccessStatusCode);
        var folder = Path.Join(server.DataFolder, "thumbnails");
        await WaitUntilAsync(() => CountFiles(folder) > 0);

        await OpenAsync("/maintenance");
        await RunAsync("Delete All Thumbnails");
        await Expect(Results.Last).ToHaveTextAsync("The thumbnail deletion has ended");
        Assert.That(CountFiles(folder), Is.Zero);
    }

    [Test]
    public async Task OrphanedResourcesAreFixed()
    {
        // Images are left without any collection when their import section is deleted
        var section = await server.Data.CreateSectionAsync(TestData.UniqueName("Orphans"), 2);
        await server.Database.DeleteUploadSectionAsync(section.Id);
        Assert.That(await server.Database.GetMediaCollectionsAsync(section.MediaIds[0]), Is.Empty);

        await OpenAsync("/maintenance");
        await RunAsync("Fix Orphaned Resources");
        await Expect(Results.Last).ToContainTextAsync("The orphaned resource fix has ended");
        await Expect(Results.Last).ToContainTextAsync(
            "Added 2 orphaned media files to Uncategorized collection.");
        await Expect(Results.Last).ToContainTextAsync("No orphaned folders found.");

        foreach (var id in section.MediaIds)
            Assert.That(await server.Database.GetMediaCollectionsAsync(id), Is.Not.Empty);
    }

    [Test]
    public async Task OperationCanBeHiddenAndCanceled()
    {
        // Pretends that the operation is slow
        var completed = false;
        await Page.RouteAsync("**/api/v1/maintenance/checkFiles", route => route.FulfillAsync(new()
        {
            ContentType = "application/json", Body = "987654",
        }));
        await Page.RouteAsync("**/api/v1/operation/987654**", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = $$"""
                {"operationId": 987654, "mainStatusText": "Maintenance", "completionFraction": 0.5,
                "completed": {{(completed ? "true" : "false")}}}
                """,
        }));
        await Page.RouteAsync("**/api/v1/operation/987654/cancel", route =>
        {
            completed = true;
            return route.FulfillAsync(new() { ContentType = "application/json", Body = "true" });
        });

        await OpenAsync("/maintenance");
        await WaitForConnectionAsync();
        await Expect(Button("Cancel")).ToBeDisabledAsync();
        await Button("Check Image Files").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Maintenance");
        await Expect(Dialog.Locator("progress")).ToHaveAttributeAsync("value", "0.5");
        await SaveScreenshotAsync("dialog");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Hide" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);

        // Only one at a time
        await Expect(Page.GetByText("Checking if all images exist...")).ToBeVisibleAsync();
        await Expect(Button("Check Image Files")).ToBeDisabledAsync();
        await Expect(Button("Delete All Thumbnails")).ToBeDisabledAsync();
        await Expect(Button("Fix Orphaned Resources")).ToBeDisabledAsync();

        await Button("Cancel").ClickAsync();
        await WaitUntilAsync(() => completed);
        await Expect(Button("Cancel")).ToBeDisabledAsync();

        // There is no live update about the pretended operation, but the status is also checked after reconnecting
        await server.RestartAsync();
        await Expect(Results.Last).ToHaveTextAsync("The image check was canceled", new() { Timeout = 30000 });
        await Expect(Button("Check Image Files")).ToBeEnabledAsync();
        AllowBrowserErrors = true;
    }

    [Test]
    public async Task FailedStartIsShown()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/maintenance");
        await Page.RouteAsync("**/api/v1/maintenance/**", route => route.AbortAsync());
        await Button("Delete All Thumbnails").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to delete thumbnails");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Button("Delete All Thumbnails")).ToBeEnabledAsync();
        await Expect(Button("Cancel")).ToBeDisabledAsync();
    }

    private static int CountFiles(string folder)
    {
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length : 0;
    }

    /// <summary>
    ///   Creates an image and then removes its file
    /// </summary>
    private async Task<string> UploadBrokenImageAsync()
    {
        var before = GetMediaFiles().ToHashSet();
        var broken = await server.Data.CreateCollectionAsync(TestData.UniqueName("Broken"), 1);
        var created = GetMediaFiles().Where(f => !before.Contains(f)).ToList();
        Assert.That(created, Is.Not.Empty);

        foreach (var file in created)
            File.Delete(file);

        return $"File missing for media {broken.MediaIds[0]}";
    }

    private IEnumerable<string> GetMediaFiles()
    {
        return Directory.GetFiles(server.DataFolder, "*.png", SearchOption.AllDirectories)
            .Where(f => !f.Contains("thumbnails"));
    }

    private ILocator Button(string name)
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    /// <summary>
    ///   Starts an operation and waits for it with the progress dialog
    /// </summary>
    private async Task RunAsync(string name)
    {
        await Button(name).ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Maintenance");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Close", Exact = true })
            .And(Page.Locator(".btn-primary")).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Button(name)).ToBeEnabledAsync();
    }
}
