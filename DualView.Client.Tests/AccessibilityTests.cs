using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Checks things that should be true for every page
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class AccessibilityTests : WebTestBase
{
    private TestCollection collection = null!;
    private TestCollection section = null!;

    [OneTimeSetUp]
    public async Task CreateData()
    {
        collection = await Data.CreateCollectionAsync(TestData.UniqueName("Accessible"), 3);
        section = await Data.CreateSectionAsync(TestData.UniqueName("Accessible"), 3);
    }

    [Test]
    [TestCase("/")]
    [TestCase("/collection/{collection}")]
    [TestCase("/collection/{collection}/reorder")]
    [TestCase("/view/{media}?collection={collection}")]
    [TestCase("/edit/{media}")]
    [TestCase("/import")]
    [TestCase("/import?tab=scan")]
    [TestCase("/import?tab=status")]
    [TestCase("/import?tab=missing-tags")]
    [TestCase("/import/section/{section}")]
    [TestCase("/upload")]
    [TestCase("/tags")]
    [TestCase("/tags?tab=super-aliases")]
    [TestCase("/tags?tab=modifiers")]
    [TestCase("/settings")]
    [TestCase("/settings?tab=misc")]
    [TestCase("/settings?tab=login")]
    [TestCase("/maintenance")]
    [TestCase("/deleted")]
    [TestCase("/deleted?tab=media")]
    [TestCase("/about")]
    public async Task PageIsAccessible(string address)
    {
        await OpenAsync(address.Replace("{collection}", collection.Id.ToString())
            .Replace("{media}", collection.MediaIds[0].ToString()).Replace("{section}", section.Id.ToString()));
        await WaitForConnectionAsync();
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        foreach (var width in new[] { 1280, 400 })
        {
            await Page.SetViewportSizeAsync(width, 800);
            await AssertNoHorizontalOverflowAsync();
            Assert.That(await FindProblemsAsync(), Is.Empty, $"Problems with width {width}");
        }

        // Focus moves with the keyboard and is visible
        await Page.SetViewportSizeAsync(1280, 800);
        var focused = new HashSet<string>();
        for (var i = 0; i < 12; ++i)
        {
            await Page.Keyboard.PressAsync("Tab");
            focused.Add(await Page.EvaluateAsync<string>("""
                () => {
                    const element = document.activeElement;
                    if (!element || element === document.body)
                        return "";

                    // Sliders show the focus on their thumb, which can't be checked here
                    const style = getComputedStyle(element);
                    const visible = element.type === "range" || style.outlineStyle !== "none" || style.boxShadow !== "none";
                    return `${visible ? "" : "INVISIBLE "}${element.outerHTML.slice(0, 150)}`;
                }
                """));
        }

        Assert.That(focused, Has.Count.GreaterThan(5));
        Assert.That(focused.Where(f => f.StartsWith("INVISIBLE")), Is.Empty);
    }

    [Test]
    public async Task DialogKeepsAndReturnsFocus()
    {
        await OpenAsync($"/collection/{collection.Id}");
        var tools = Page.GetByRole(AriaRole.Button, new() { Name = "Tools", Exact = true });
        await tools.FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Page.GetByRole(AriaRole.Menuitem, new() { Name = "Get Info" }).FocusAsync();
        await Page.Keyboard.PressAsync("Enter");
        await Expect(Dialog).ToHaveCountAsync(1);

        for (var i = 0; i < 6; ++i)
        {
            Assert.That(await Page.EvaluateAsync<bool>("""
                () => document.activeElement === document.body || !!document.activeElement.closest("dialog[open]")
                """));
            await Page.Keyboard.PressAsync("Tab");
        }

        await Page.Keyboard.PressAsync("Escape");
        await Expect(Dialog).ToHaveCountAsync(0);

        // Otherwise keyboard users would need to start from the beginning of the page
        await Expect(tools).ToBeFocusedAsync();
    }

    private Task<string[]> FindProblemsAsync()
    {
        return Page.EvaluateAsync<string[]>("""
            () => {
                const problems = [];
                const describe = element => element.outerHTML.slice(0, 200);
                const hasLabel = element => element.getAttribute("aria-label")?.trim() || element.title?.trim() ||
                    [...(element.labels ?? [])].some(label => label.textContent.trim()) ||
                    element.getAttribute("aria-labelledby")?.split(" ")
                        .some(id => document.getElementById(id)?.textContent.trim());

                for (const element of document.querySelectorAll("input, select, textarea, progress")) {
                    if (element.checkVisibility() && !hasLabel(element))
                        problems.push("No label: " + describe(element));
                }

                for (const element of document.querySelectorAll("button, a[href]")) {
                    const hasText = element.textContent.trim() ||
                        [...element.querySelectorAll("img")].some(image => image.alt);
                    if (element.checkVisibility() && !hasText && !hasLabel(element))
                        problems.push("No name: " + describe(element));
                }

                for (const element of document.querySelectorAll("img:not([alt])"))
                    problems.push("No alternative text: " + describe(element));

                const ids = [...document.querySelectorAll("[id]")].map(element => element.id);
                for (const id of new Set(ids.filter((id, index) => ids.indexOf(id) !== index)))
                    problems.push("Duplicate ID: " + id);

                return problems;
            }
            """);
    }
}
