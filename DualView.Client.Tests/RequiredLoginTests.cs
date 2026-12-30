using System.Net;
using DualView.Client.Tests.Fixtures;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests that everything works in a browser when a login is always required
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class RequiredLoginTests : LoginTestBase
{
    private static readonly string[] Pages =
    [
        "/import", "/import?tab=scan", "/import?tab=status", "/import?tab=missing-tags", "/upload", "/tags",
        "/settings", "/maintenance", "/deleted", "/about",
    ];

    [Test]
    public async Task EverythingWorksAfterLogin()
    {
        // The status of the login is checked before logging in, and browsers log all failed requests
        AllowBrowserErrors = true;

        var video = await Server.Data.CreateCollectionFromFilesAsync(TestData.UniqueName("Login video"),
            [("video.webm", await TestImage.CreateVideoAsync())]);
        var section = await Server.Data.CreateSectionAsync(TestData.UniqueName("Login"), 2);
        Server.WriteConfiguration("AlwaysRequireLogin: true");
        await Server.RestartAsync();

        await Page.GotoAsync($"/collection/{Collection.Id}");
        await Page.GetByLabel("Password").FillAsync(Password, new() { Timeout = 30000 });
        await Page.GetByLabel("Password").PressAsync("Enter");
        await Expect(Page.Locator(".media-item")).ToHaveCountAsync(2);
        await WaitForConnectionAsync();
        await WaitForImageAsync("img.thumbnail");

        var rejected = new List<string>();
        Page.Response += (_, response) =>
        {
            if (response.Status is (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden)
                rejected.Add(response.Url);
        };

        await OpenAsync($"/view/{Collection.MediaIds[0]}?collection={Collection.Id}");
        await WaitForImageAsync(".viewer img");

        await OpenAsync($"/view/{video.MediaIds[0]}");
        await Page.WaitForFunctionAsync("() => document.querySelector('.viewer video')?.currentTime > 0");

        await OpenAsync("/upload");
        await Page.Locator("input[type=file]").SetInputFilesAsync(new FilePayload
        {
            Name = "after login.png",
            MimeType = "image/png",
            Buffer = Server.Data.CreateUniqueImage(),
        });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload", Exact = true }).ClickAsync();
        await Expect(Page.GetByText("Uploaded 1 file")).ToBeVisibleAsync();

        await OpenAsync($"/edit/{Collection.MediaIds[0]}");
        await WaitForConnectionAsync();

        foreach (var address in Pages)
        {
            await OpenAsync(address);
            await WaitForConnectionAsync();
            await Expect(Page.Locator("dialog[open]")).ToHaveCountAsync(0);
        }

        // Live updates between tabs
        await OpenAsync($"/import/section/{section.Id}");
        var name = Page.GetByLabel("Collection name");
        await Expect(name).ToHaveValueAsync(section.Name);
        await WaitForConnectionAsync();
        var other = await OpenTabAsync($"/import/section/{section.Id}");
        await other.GetByLabel("Collection name").FillAsync("Changed elsewhere");
        await Expect(name).ToHaveValueAsync("Changed elsewhere");

        Assert.That(rejected, Is.Empty);
    }

    private Task WaitForImageAsync(string selector)
    {
        return Page.WaitForFunctionAsync("selector => document.querySelector(selector)?.naturalWidth > 0", selector);
    }
}
