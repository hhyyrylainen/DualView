using System.Net;
using System.Net.Http.Json;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Models;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests the settings and about pages. Has its own server as the settings are common for everything on it.
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class SettingsTests : WebTestBase
{
    private const string Password = "correct horse battery";

    private TestServer server = null!;

    protected override TestServer Server => server;

    private ILocator SaveButton => Button("Save Changes");
    private ILocator Alert => Page.GetByRole(AriaRole.Alert);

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
    public async Task ResetSettings()
    {
        await server.Database.SaveAppSettingsAsync(new DualViewSettings
        {
            LocalMediaStorageLocation = string.Empty,
            AIRunManagerUrl = string.Empty,
            AIRunManagerAccessKey = string.Empty,
        });

        using var response = await server.HttpClient.DeleteAsync("/api/v1/Auth/password");
        Assert.That(response.IsSuccessStatusCode);
    }

    [Test]
    public async Task AllFieldsAreSaved()
    {
        var folder = Path.Join(server.DataFolder, "custom media");
        await OpenAsync("/settings");
        await Page.GetByLabel("Media storage folder").FillAsync(folder);
        await Expect(Page.GetByText("This is a path on the computer running the server")).ToBeVisibleAsync();

        // Changing the tab doesn't lose the changes or ask anything
        await OpenTabOfPageAsync("Misc.");
        await Page.GetByLabel("AIRunManager URL").FillAsync("http://localhost:5000");
        await Page.GetByLabel("AIRunManager API Key").FillAsync("secret key");
        await Page.GetByLabel("Image tagging prompt").FillAsync("Describe this");
        await Page.GetByLabel("Audio buffering (ms), desktop app only").FillAsync("85");
        await Page.GetByLabel("Hold purge").CheckAsync();
        await Page.GetByLabel("Use curl for remote downloads").CheckAsync();

        Assert.That((await server.Database.GetAppSettingsAsync()).AIRunManagerUrl, Is.Empty);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);

        var settings = await server.Database.GetAppSettingsAsync();
        Assert.That(settings.LocalMediaStorageLocation, Is.EqualTo(folder));
        Assert.That(settings.AIRunManagerUrl, Is.EqualTo("http://localhost:5000"));
        Assert.That(settings.AIRunManagerAccessKey, Is.EqualTo("secret key"));
        Assert.That(settings.AIRunManagerImageTaggingPrompt, Is.EqualTo("Describe this"));
        Assert.That(settings.AudioBufferingMs, Is.EqualTo(85));
        Assert.That(settings.HoldPurge);
        Assert.That(settings.UseCurlForRemoteDownloads);

        await Page.ReloadAsync();
        await Expect(Page.GetByLabel("AIRunManager URL")).ToHaveValueAsync("http://localhost:5000",
            new() { Timeout = 30000 });
        await Expect(Page.GetByLabel("Audio buffering")).ToHaveValueAsync("85");
        await Expect(Page.GetByLabel("Hold purge")).ToBeCheckedAsync();

        // Texts can also be emptied
        await Page.GetByLabel("AIRunManager API Key").FillAsync(string.Empty);
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        Assert.That((await server.Database.GetAppSettingsAsync()).AIRunManagerAccessKey, Is.Empty);
    }

    [Test]
    public async Task ChangesCanBeCanceled()
    {
        await OpenAsync("/settings?tab=misc");
        var url = Page.GetByLabel("AIRunManager URL");
        var prompt = Page.GetByLabel("Image tagging prompt");
        await url.FillAsync("http://example.com");
        await prompt.FillAsync("Something");
        await Button("Reset prompt to default").ClickAsync();
        await Expect(prompt).ToHaveValueAsync(DualViewSettings.DefaultAIRunManagerImageTaggingPrompt);

        await Button("Cancel").ClickAsync();
        await Expect(url).ToHaveValueAsync(string.Empty);
        await Expect(SaveButton).ToHaveCountAsync(0);

        // Returning to the original value isn't a change either
        await url.FillAsync("a");
        await Expect(SaveButton).ToBeVisibleAsync();
        await url.FillAsync(string.Empty);
        await Expect(SaveButton).ToHaveCountAsync(0);
        Assert.That((await server.Database.GetAppSettingsAsync()).AIRunManagerUrl, Is.Empty);
    }

    [Test]
    public async Task InvalidNumbersAreCorrected()
    {
        await OpenAsync("/settings?tab=misc");
        var buffering = Page.GetByLabel("Audio buffering");
        await Expect(buffering).ToHaveValueAsync("60");
        await buffering.FillAsync(string.Empty);
        await buffering.BlurAsync();
        await Expect(buffering).ToHaveValueAsync("60");
        await buffering.FillAsync("-5");
        await buffering.BlurAsync();
        await Expect(buffering).ToHaveValueAsync("0");
        await buffering.PressAsync("ArrowUp");
        await Expect(buffering).ToHaveValueAsync("5");
    }

    [Test]
    public async Task ChangesElsewhereKeepUnsavedOnes()
    {
        await OpenAsync("/settings?tab=misc");
        await WaitForConnectionAsync();
        var url = Page.GetByLabel("AIRunManager URL");
        await url.FillAsync("http://mine");

        await ChangeOnServerAsync(s =>
        {
            s.HoldPurge = true;
            s.AudioBufferingMs = 100;
        });
        await Expect(Page.GetByLabel("Hold purge")).ToBeCheckedAsync();
        await Expect(url).ToHaveValueAsync("http://mine");
        var conflict = Page.GetByText("were also changed elsewhere");
        await Expect(conflict).ToHaveCountAsync(0);

        await ChangeOnServerAsync(s => s.AIRunManagerUrl = "http://theirs");
        await Expect(conflict).ToBeVisibleAsync();
        await Expect(url).ToHaveValueAsync("http://mine");

        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        var settings = await server.Database.GetAppSettingsAsync();
        Assert.That(settings.AIRunManagerUrl, Is.EqualTo("http://mine"));
        Assert.That(settings.HoldPurge);
        Assert.That(settings.AudioBufferingMs, Is.EqualTo(100));
    }

    [Test]
    public async Task LeavingWithChangesAsks()
    {
        await OpenAsync("/settings");
        await Page.GetByLabel("Media storage folder").FillAsync("/somewhere");

        var about = Page.GetByRole(AriaRole.Link, new() { Name = "About" });
        await about.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Discard unsaved changes?");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(Page.GetByLabel("Media storage folder")).ToHaveValueAsync("/somewhere");

        await about.ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Page.GetByText("DualView is licensed under the MIT license")).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("about");
    }

    [Test]
    public async Task SecretsAreHidden()
    {
        await ChangeOnServerAsync(s => s.AIRunManagerAccessKey = "secret key");
        await OpenAsync("/settings?tab=misc");
        var key = Page.GetByLabel("AIRunManager API Key");
        var pluginKey = Page.GetByLabel("Browser plugin access key");
        await Expect(key).ToHaveValueAsync("secret key");
        await Expect(key).ToHaveAttributeAsync("type", "password");
        await Expect(pluginKey).ToHaveAttributeAsync("type", "password");

        await Page.GetByLabel("Show Key").First.CheckAsync();
        await Expect(key).ToHaveAttributeAsync("type", "text");
        await Expect(pluginKey).ToHaveAttributeAsync("type", "password");
        await Page.GetByLabel("Show Key").Last.CheckAsync();
        await Expect(pluginKey).ToHaveAttributeAsync("type", "text");
        await Page.GetByLabel("Show Key").First.UncheckAsync();
        await Expect(key).ToHaveAttributeAsync("type", "password");
    }

    [Test]
    public async Task PluginKeyCanBeRegeneratedAndCopied()
    {
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        var oldKey = await server.API.RegenerateBrowserPluginAccessKey();
        await OpenAsync("/settings?tab=misc");
        var pluginKey = Page.GetByLabel("Browser plugin access key");
        await Expect(pluginKey).ToHaveValueAsync(oldKey);
        await Expect(pluginKey).Not.ToBeEditableAsync();

        // Unlike in the desktop app this doesn't lose other changes
        await Page.GetByLabel("AIRunManager URL").FillAsync("http://mine");
        await Button("Regenerate key").ClickAsync();
        await Expect(pluginKey).Not.ToHaveValueAsync(oldKey);
        await Expect(Page.GetByLabel("AIRunManager URL")).ToHaveValueAsync("http://mine");

        var newKey = (await server.Database.GetAppSettingsAsync()).BrowserPluginAccessKey;
        await Expect(pluginKey).ToHaveValueAsync(newKey!);
        await Button("Copy key").ClickAsync();
        await Page.WaitForFunctionAsync("async key => await navigator.clipboard.readText() === key", newKey);
    }

    [Test]
    public async Task FailedSaveKeepsChanges()
    {
        AllowBrowserErrors = true;
        await OpenAsync("/settings");
        var folder = Page.GetByLabel("Media storage folder");
        await folder.FillAsync("/somewhere");
        await Page.RouteAsync("**/api/v1/settings", route =>
            route.Request.Method == "PUT" ? route.AbortAsync() : route.ContinueAsync());
        await SaveButton.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Failed to save settings");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(folder).ToHaveValueAsync("/somewhere");

        await Page.UnrouteAllAsync();
        await SaveButton.ClickAsync();
        await Expect(SaveButton).ToHaveCountAsync(0);
        Assert.That((await server.Database.GetAppSettingsAsync()).LocalMediaStorageLocation,
            Is.EqualTo("/somewhere"));
    }

    [Test]
    public async Task PasswordCanBeSetChangedAndRemoved()
    {
        await OpenAsync("/settings?tab=login");
        await Expect(Page.GetByText("No login password is set")).ToBeVisibleAsync();
        await Expect(Button("Remove password")).ToHaveCountAsync(0);

        await FillPasswordAsync("short", "short");
        await Button("Set password").ClickAsync();
        await Expect(Alert).ToContainTextAsync("at least 10 characters");
        await FillPasswordAsync(Password, Password + "x");
        await Button("Set password").ClickAsync();
        await Expect(Alert).ToHaveTextAsync("The passwords are not the same");
        Assert.That((await GetLoginStatusAsync()).PasswordSet, Is.False);

        await FillPasswordAsync(Password, Password);
        await Button("Set password").ClickAsync();
        await Expect(Page.GetByText("Password saved")).ToBeVisibleAsync();
        await AssertPasswordNotShownAsync(Password);
        Assert.That(await CanLoginAsync(Password));

        // Not available after loading the page again, or in the settings
        await Page.ReloadAsync();
        await Expect(Button("Change password")).ToBeVisibleAsync(new() { Timeout = 30000 });
        await AssertPasswordNotShownAsync(Password);
        Assert.That(await server.HttpClient.GetStringAsync("/api/v1/Settings"), Does.Not.Contain(Password));

        const string newPassword = "a completely new one";
        await FillPasswordAsync(newPassword, newPassword);
        await Page.GetByLabel("Repeat the password").PressAsync("Enter");
        await Expect(Page.GetByText("Password saved")).ToBeVisibleAsync();
        Assert.That(await CanLoginAsync(Password), Is.False);
        Assert.That(await CanLoginAsync(newPassword));

        await Button("Remove password").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Remove the login password?");
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "No" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        Assert.That((await GetLoginStatusAsync()).PasswordSet);

        await Button("Remove password").ClickAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Yes" }).ClickAsync();
        await Expect(Page.GetByText("Password removed")).ToBeVisibleAsync();
        await Expect(Page.GetByText("No login password is set")).ToBeVisibleAsync();
        Assert.That((await GetLoginStatusAsync()).PasswordSet, Is.False);
    }

    [Test]
    public async Task PasswordFieldsAreOnlyShownLocally()
    {
        // The browser logs the requests rejected before logging in
        AllowBrowserErrors = true;
        using var response = await server.HttpClient.PutAsJsonAsync("/api/v1/Auth/password",
            new SetWebPasswordRequest { Password = Password });
        Assert.That(response.IsSuccessStatusCode);

        await Context.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { ["X-Forwarded-For"] = "192.0.2.1" });
        await Page.GotoAsync("/settings?tab=login");
        await Page.GetByLabel("Password").FillAsync(Password, new() { Timeout = 30000 });
        await Page.GetByLabel("Password").PressAsync("Enter");

        await Expect(Page.GetByText("The password can only be changed on the computer running the server"))
            .ToBeVisibleAsync();
        await Expect(Page.Locator("input[type=password]")).ToHaveCountAsync(0);
        await Expect(Button("Change password")).ToHaveCountAsync(0);
        await Expect(Button("Remove password")).ToHaveCountAsync(0);
        await SaveScreenshotAsync("remote");
    }

    [Test]
    public async Task LooksRight()
    {
        await server.API.RegenerateBrowserPluginAccessKey();
        await OpenAsync("/settings");
        await Page.GetByLabel("Media storage folder").FillAsync("/mnt/images");
        await SaveAllScreenshotsAsync("general");

        await OpenTabOfPageAsync("Misc.");
        await Page.GetByLabel("Hold purge").CheckAsync();
        await SaveAllScreenshotsAsync("misc");
        await Page.GetByLabel("Hold purge").ScrollIntoViewIfNeededAsync();
        await SaveAllScreenshotsAsync("misc-end");
        await AssertFitsNarrowWindowAsync();

        await OpenTabOfPageAsync("Web Login");
        await Expect(Page.GetByLabel("New password")).ToBeVisibleAsync();
        await SaveAllScreenshotsAsync("login");
        await AssertFitsNarrowWindowAsync();
    }

    private async Task AssertFitsNarrowWindowAsync()
    {
        await Page.SetViewportSizeAsync(400, 800);
        await AssertNoHorizontalOverflowAsync();
        await Page.SetViewportSizeAsync(1280, 800);
    }

    private async Task AssertPasswordNotShownAsync(string password)
    {
        await Expect(Page.GetByLabel("New password")).ToHaveValueAsync(string.Empty);
        await Expect(Page.GetByLabel("Repeat the password")).ToHaveValueAsync(string.Empty);
        Assert.That(await Page.ContentAsync(), Does.Not.Contain(password));
    }

    private ILocator Button(string name)
    {
        return Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
    }

    private Task OpenTabOfPageAsync(string name)
    {
        return Page.GetByRole(AriaRole.Navigation, new() { Name = "Settings" })
            .GetByRole(AriaRole.Link, new() { Name = name }).ClickAsync();
    }

    private async Task FillPasswordAsync(string password, string repeated)
    {
        await Page.GetByLabel("New password").FillAsync(password);
        await Page.GetByLabel("Repeat the password").FillAsync(repeated);
    }

    private async Task ChangeOnServerAsync(Action<DualViewSettings> change)
    {
        var settings = await server.Database.GetAppSettingsAsync();
        change(settings);
        await server.Database.SaveAppSettingsAsync(settings);
    }

    private async Task<WebLoginStatusResponse> GetLoginStatusAsync()
    {
        return (await server.HttpClient.GetFromJsonAsync<WebLoginStatusResponse>("/api/v1/Auth/status"))!;
    }

    private async Task<bool> CanLoginAsync(string password)
    {
        using var client = server.CreateRemoteClient();
        using var response = await client.PostAsJsonAsync("/api/v1/Auth/login",
            new WebLoginRequest { Password = password });
        Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.TooManyRequests));
        return response.IsSuccessStatusCode;
    }
}
