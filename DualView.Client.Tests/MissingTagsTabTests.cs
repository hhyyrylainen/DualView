using System.Net.Http.Json;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the missing tags tab of the importer. Has its own server, as the tests clear all missing tags.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class MissingTagsTabTests : WebTestBase
{
    private const string Address = "/import?tab=missing-tags";

    private TestServer server = null!;

    protected override TestServer Server => server;

    private ILocator Rows => Page.GetByLabel("Missing tags", new() { Exact = true }).GetByRole(AriaRole.Listitem);
    private ILocator Names => Page.Locator(".missing-tag-name");
    private ILocator Tab => Page.GetByLabel("Importer").GetByText("Missing Tags");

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
    public async Task ClearTags()
    {
        await server.Database.ClearIgnoredTagsAsync();
        await server.API.ClearCurrentMissingTagDetections();
    }

    [Test]
    public async Task TagsAreGroupedAndSorted()
    {
        await ReportAsync("once", 1);
        await ReportAsync("three times", 3);
        await ReportAsync("twice", 2);

        // The title has the count even if the tab hasn't been opened
        await OpenAsync("/import");
        await WaitForConnectionAsync();
        await Expect(Tab).ToHaveTextAsync("Missing Tags (3)");
        await Tab.ClickAsync();
        await Expect(Names).ToHaveTextAsync(["once", "three times (3)", "twice (2)"]);

        await Page.GetByLabel("Sort by frequency").CheckAsync();
        await Expect(Names).ToHaveTextAsync(["three times (3)", "twice (2)", "once"]);

        // Sorting also applies to updates
        await ReportAsync("new", 4);
        await Expect(Names).ToHaveTextAsync(["new (4)", "three times (3)", "twice (2)", "once"]);
        await Expect(Tab).ToHaveTextAsync("Missing Tags (4)");

        await Page.GetByLabel("Sort by frequency").UncheckAsync();
        await Expect(Names).ToHaveTextAsync(["once", "three times (3)", "twice (2)", "new (4)"]);
    }

    [Test]
    public async Task TagsCanBeIgnoredAndReset()
    {
        await ReportAsync("unwanted", 2);
        await ReportAsync("wanted", 1);
        await OpenAsync(Address);
        await WaitForConnectionAsync();

        await ClickAsync("unwanted (2)", "Ignore");
        await Expect(Names).ToHaveTextAsync(["wanted"]);
        await ReportAsync("unwanted", 1);
        Assert.That(await GetTagsAsync(), Is.EqualTo(["wanted"]));

        foreach (var answer in new[] { "No", "Cancel" })
        {
            await Page.GetByText("Reset ignored tags").ClickAsync();
            await Expect(Dialog).ToContainTextAsync("Reset ignored tags?");
            await Expect(Dialog).ToContainTextAsync("This will permanently clear ALL ignored tags, causing every " +
                "previously ignored tag to be detected as missing again. This cannot be undone. Continue?");
            await Dialog.GetByRole(AriaRole.Button, new() { Name = answer, Exact = true }).ClickAsync();
            await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
            await ReportAsync("unwanted", 1);
            Assert.That(await GetTagsAsync(), Is.EqualTo(["wanted"]));
        }

        await Page.GetByText("Reset ignored tags").ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        await WaitUntilAsync(async () =>
        {
            await ReportAsync("unwanted", 1);
            return (await GetTagsAsync()).Count == 2;
        });
        await Expect(Names).ToHaveTextAsync(["wanted", "unwanted"]);
    }

    [Test]
    public async Task CurrentDetectionsCanBeCleared()
    {
        await ReportAsync("cleared", 1);
        await OpenAsync(Address);
        await Expect(Names).ToHaveTextAsync(["cleared"]);
        await Page.GetByText("Clear current detections").ClickAsync();
        await Expect(Page.GetByText("No missing tags.")).ToBeVisibleAsync();
        await Expect(Tab).ToHaveTextAsync("Missing Tags (0)");
        Assert.That(await GetTagsAsync(), Is.Empty);

        // Clearing doesn't ignore the tags
        await ReportAsync("cleared", 1);
        Assert.That(await GetTagsAsync(), Is.EqualTo(["cleared"]));
    }

    [Test]
    public async Task TagsCanBeQuicklyCreated()
    {
        AllowBrowserErrors = true;
        var section = await Data.CreateSectionAsync("Tagged section", 1);
        await ReportAsync("some artist", 1, section.Id);
        await ReportAsync("someone (some series)", 1);
        await OpenAsync(Address);
        await WaitForConnectionAsync();

        await ClickAsync("some artist", "Create as artist");
        await Expect(Names).ToHaveTextAsync(["someone (some series)"]);
        var artist = await server.Database.GetTagByNameAsync("some artist");
        Assert.That(artist!.Category, Is.EqualTo(TagCategory.Meta));

        // The new tag is added to where it was missing from
        await WaitUntilAsync(async () =>
            (await server.Database.GetUploadSectionAppliedTagsAsync(section.Id)).Count == 1);

        // The series doesn't exist yet
        await ClickAsync("someone (some series)", "Create as character");
        await Expect(Dialog).ToContainTextAsync("Failed to create 'someone (some series)' as character");
        await Expect(Dialog).ToContainTextAsync("'some series') does not exist");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(Names).ToHaveTextAsync(["someone (some series)"]);

        await server.Database.CreateTagAsync("some series", TagCategory.SeriesUniverse);
        await ClickAsync("someone (some series)", "Create as character");
        await Expect(Names).ToHaveCountAsync(0);
        var character = await server.Database.GetTagByNameAsync("someone (some series)");
        Assert.That(character!.Category, Is.EqualTo(TagCategory.CharacterPerson));
    }

    [Test]
    public async Task CreateOpensTagManager()
    {
        await ReportAsync("c# & more?", 2);
        await OpenAsync(Address);
        var link = Rows.GetByRole(AriaRole.Link, new() { Name = "Create", Exact = true });
        await Expect(link).ToHaveAttributeAsync("href", "tags?new=c%23%20%26%20more%3F");
        await Expect(link).ToHaveAttributeAsync("target", "_blank");
    }

    [Test]
    public async Task ManyTagsWork()
    {
        await Page.RouteAsync("**/api/v1/missingTag", route => route.FulfillAsync(new()
        {
            ContentType = "application/json",
            Body = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1, 5000)
                .Select(i => new { tag = $"tag {i}", target = 0, targetId = i })),
        }));
        await OpenAsync(Address);
        await Expect(Tab).ToHaveTextAsync("Missing Tags (5000)");
        await Expect(Names.First).ToHaveTextAsync("tag 1");
        await Page.Locator(".missing-tags-list").EvaluateAsync("list => list.scrollTop = list.scrollHeight");
        await Expect(Page.GetByText("tag 5000", new() { Exact = true })).ToBeInViewportAsync();
        Assert.That(await Rows.CountAsync(), Is.LessThan(100));
    }

    [Test]
    public async Task Layout()
    {
        await ReportAsync("short", 1);
        await ReportAsync("some character (a series with quite a long name)", 12);
        await ReportAsync(string.Concat(Enumerable.Repeat("very long tag ", 15)), 1);
        await OpenAsync(Address);
        await Expect(Names).ToHaveCountAsync(3);
        await SaveAllScreenshotsAsync("tags");
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
    }

    private async Task ClickAsync(string tag, string button)
    {
        await Rows.Filter(new() { Has = Page.GetByText(tag, new() { Exact = true }) })
            .GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();
    }

    private async Task<List<string>> GetTagsAsync()
    {
        return (await server.Database.GetMissingTagsAsync()).Select(t => t.Tag).ToList();
    }

    /// <summary>
    ///   Reports a tag as missing from a number of import sections
    /// </summary>
    private async Task ReportAsync(string tag, int count, long firstTarget = 100000)
    {
        for (var i = 0; i < count; ++i)
        {
            using var response = await server.HttpClient.PostAsJsonAsync("api/v1/missingTag/report",
                new MissingTagDTO { Tag = tag, Target = MissingTagTarget.UploadSection, TargetId = firstTarget + i });
            response.EnsureSuccessStatusCode();
        }
    }
}
