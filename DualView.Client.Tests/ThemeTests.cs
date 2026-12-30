using Microsoft.Playwright;

namespace DualView.Client.Tests;

[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class ThemeTests : WebTestBase
{
    private ILocator Root => Page.Locator("html");

    [Test]
    public async Task AutomaticFollowsSystemWithoutCookie()
    {
        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await OpenAsync("/");
        await Expect(Root).ToHaveAttributeAsync("data-bs-theme", "dark");
        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Expect(Root).ToHaveAttributeAsync("data-bs-theme", "light");
        await AssertNoThemeCookieAsync();
    }

    [Test]
    public async Task ChoiceIsRemembered()
    {
        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await OpenAsync("/");
        await SelectAsync("Dark");
        await Expect(Root).ToHaveAttributeAsync("data-bs-theme", "dark");

        // The server needs to send the right theme for it to be used without a flash of the wrong one
        var response = await Page.ReloadAsync();
        Assert.That(await response!.TextAsync(), Does.Contain("data-bs-theme=\"dark\""));
        await Expect(Root).ToHaveAttributeAsync("data-bs-theme", "dark");

        await Expect(Page.Locator(".app-header")).ToBeVisibleAsync(new() { Timeout = 30000 });
        await SelectAsync("Automatic");
        await Expect(Root).ToHaveAttributeAsync("data-bs-theme", "light");
        await AssertNoThemeCookieAsync();
    }

    private async Task AssertNoThemeCookieAsync()
    {
        Assert.That((await Context.CookiesAsync()).Select(c => c.Name), Does.Not.Contain("theme"));
    }

    private async Task SelectAsync(string theme)
    {
        await Page.GetByRole(AriaRole.Button, new() { Name = "Theme:" }).ClickAsync();
        await Page.GetByRole(AriaRole.Menuitemcheckbox, new() { Name = theme }).ClickAsync();
    }
}
