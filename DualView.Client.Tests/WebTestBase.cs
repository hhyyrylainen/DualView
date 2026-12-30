using System.Collections.Concurrent;
using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;
using NUnit.Framework.Interfaces;

namespace DualView.Client.Tests;

/// <summary>
///   Base for browser tests. By default uses the shared server. Fails tests that cause errors in the browser.
/// </summary>
public abstract class WebTestBase : PageTest
{
    private readonly ConcurrentQueue<string> browserErrors = new();

    protected virtual TestServer Server => SharedServer.Instance;
    protected static SharedData Shared => SharedServer.Data;
    protected TestData Data => Server.Data;

    /// <summary>
    ///   Set to true in tests that intentionally cause errors
    /// </summary>
    protected bool AllowBrowserErrors { get; set; }

    /// <summary>
    ///   The topmost open dialog
    /// </summary>
    protected ILocator Dialog => Page.Locator("dialog[open]").Last;

    public override BrowserNewContextOptions ContextOptions()
    {
        return new BrowserNewContextOptions
        {
            BaseURL = Server.BaseUrl,
            ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
        };
    }

    [SetUp]
    public void ListenToErrors()
    {
        AllowBrowserErrors = false;

        // The default of 30 seconds makes failing tests very slow
        Page.SetDefaultTimeout(10000);
        browserErrors.Clear();
        WatchErrors(Page);
        Context.Page += (_, page) => WatchErrors(page);
    }

    [TearDown]
    public async Task CheckErrors()
    {
        var status = TestContext.CurrentContext.Result.Outcome.Status;

        if (status == TestStatus.Failed)
        {
            await SaveScreenshotAsync("failure");
            foreach (var error in browserErrors)
                await TestContext.Out.WriteLineAsync(error);
        }
        else if (!AllowBrowserErrors)
        {
            Assert.That(browserErrors, Is.Empty, "There were errors in the browser");
        }
    }

    /// <summary>
    ///   Opens a page and waits until it is started
    /// </summary>
    protected async Task OpenAsync(string address)
    {
        await Page.GotoAsync(address, new() { Timeout = 30000 });
        await Expect(Page.Locator(".app-header")).ToBeVisibleAsync(new() { Timeout = 30000 });
    }

    /// <summary>
    ///   Opens another tab that shares cookies with the first one
    /// </summary>
    protected async Task<IPage> OpenTabAsync(string address)
    {
        var tab = await Context.NewPageAsync();
        await tab.GotoAsync(address, new() { Timeout = 30000 });
        await Expect(tab.Locator(".app-header")).ToBeVisibleAsync(new() { Timeout = 30000 });
        return tab;
    }

    /// <summary>
    ///   Waits until live updates work. Needed before making changes on the server that a page should react to.
    /// </summary>
    protected async Task WaitForConnectionAsync(IPage? page = null)
    {
        await Expect((page ?? Page).Locator(".connection-ok")).ToBeVisibleAsync(new() { Timeout = 15000 });
    }

    /// <summary>
    ///   Waits for something that isn't visible on the page, for example a change on the server
    /// </summary>
    protected static async Task WaitUntilAsync(Func<Task<bool>> condition, int seconds = 5)
    {
        for (var i = 0; i < seconds * 10; ++i)
        {
            if (await condition())
                return;

            await Task.Delay(100);
        }

        Assert.Fail("The condition didn't become true in time");
    }

    protected static Task WaitUntilAsync(Func<bool> condition, int seconds = 5)
    {
        return WaitUntilAsync(() => Task.FromResult(condition()), seconds);
    }

    /// <summary>
    ///   Saves a screenshot to the "screenshots" folder in the build output
    /// </summary>
    protected async Task SaveScreenshotAsync(string name, IPage? page = null)
    {
        var testName = Regex.Replace(TestContext.CurrentContext.Test.FullName, "[^A-Za-z0-9.]+", "_");
        var path = Path.Join(AppContext.BaseDirectory, "screenshots", $"{testName}-{name}.png");
        await (page ?? Page).ScreenshotAsync(new() { Path = path, Animations = ScreenshotAnimations.Disabled });
        await TestContext.Out.WriteLineAsync($"Screenshot: {path}");
    }

    /// <summary>
    ///   Saves screenshots of the current page as a normal and a narrow window in both themes
    /// </summary>
    protected async Task SaveAllScreenshotsAsync(string name)
    {
        foreach (var theme in new[] { ColorScheme.Light, ColorScheme.Dark })
        {
            await Page.EmulateMediaAsync(new() { ColorScheme = theme });

            foreach (var width in new[] { 1280, 400 })
            {
                await Page.SetViewportSizeAsync(width, 800);
                await SaveScreenshotAsync($"{name}-{theme}-{width}".ToLowerInvariant());
            }
        }

        await Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Light });
        await Page.SetViewportSizeAsync(1280, 800);
    }

    /// <summary>
    ///   Checks that nothing is wider than the browser window
    /// </summary>
    protected async Task AssertNoHorizontalOverflowAsync()
    {
        var overflow = await Page.EvaluateAsync<int>("""
            () => Math.max(...[document.documentElement, ...document.querySelectorAll(".app-page")]
                .map(element => element.scrollWidth - element.clientWidth))
            """);
        Assert.That(overflow, Is.LessThanOrEqualTo(0), "The page is wider than the window");
    }

    private void WatchErrors(IPage page)
    {
        page.PageError += (_, error) => browserErrors.Enqueue($"Exception on {page.Url}: {error}");
        page.Console += (_, message) =>
        {
            // Collections without images don't have a thumbnail
            if (message.Type == "error" &&
                !(message.Text.Contains("404") && message.Location.Contains("/thumbnail")))
            {
                browserErrors.Enqueue($"Error on {page.Url}: {message.Text} ({message.Location})");
            }
        };
    }
}
