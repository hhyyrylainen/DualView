using System.Net;
using System.Net.Http.Json;
using DualView.Shared.Requests;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Tests logging in with a browser
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class LoginScreenTests : LoginTestBase
{
    [Test]
    public async Task OtherDevicesAreRejectedWithoutPassword()
    {
        await RemovePasswordAsync();
        using var client = Server.CreateRemoteClient();
        await AssertAllRejectedAsync(client);

        using var response = await client.PostAsJsonAsync("/api/v1/Auth/login", new WebLoginRequest
        {
            Password = Password,
        });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        AllowBrowserErrors = true;
        await Page.GotoAsync("/");
        await Expect(Page.GetByText("This server can only be used on the computer")).ToBeVisibleAsync(new()
        {
            Timeout = 30000,
        });
    }

    [Test]
    public async Task LoginContinuesFromSameAddress()
    {
        // Browsers log all failed requests
        AllowBrowserErrors = true;

        var address = $"/?collection={Collection.Id}";
        await Page.GotoAsync(address);
        var password = Page.GetByLabel("Password");
        await Expect(password).ToBeVisibleAsync(new() { Timeout = 30000 });
        await SaveAllScreenshotsAsync("login");

        await password.FillAsync("wrong");
        await password.PressAsync("Enter");
        await Expect(Page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Wrong password");

        await password.FillAsync(Password);
        await password.PressAsync("Enter");
        await Expect(Page.Locator(".media-item")).ToHaveCountAsync(2);
        await Expect(Page).ToHaveURLAsync(Server.BaseUrl + address);
        await WaitForConnectionAsync();

        // Images and updates work
        await Page.WaitForFunctionAsync("() => document.querySelector('img.thumbnail')?.naturalWidth > 0");

        await Page.GetByRole(AriaRole.Button, new() { Name = "Log out" }).ClickAsync();
        await Expect(password).ToBeVisibleAsync();
        await Page.ReloadAsync();
        await Expect(password).ToBeVisibleAsync(new() { Timeout = 30000 });
    }

    [Test]
    public async Task ChangingPasswordLogsOutEveryone()
    {
        AllowBrowserErrors = true;

        using var client = Server.CreateRemoteClient();
        await LoginAsync(client, Password);
        await Page.GotoAsync("/");
        await Page.GetByLabel("Password").FillAsync(Password, new() { Timeout = 30000 });
        await Page.GetByLabel("Password").PressAsync("Enter");
        await WaitForConnectionAsync();

        const string newPassword = "a completely new one";
        using var change = await SetPasswordAsync(newPassword);
        Assert.That(change.IsSuccessStatusCode);

        // Without the user doing anything, as the already open connection is closed
        await Expect(Page.GetByLabel("Password")).ToBeVisibleAsync(new() { Timeout = 10000 });
        await AssertAllRejectedAsync(client);

        using var oldPassword = await client.PostAsJsonAsync("/api/v1/Auth/login", new WebLoginRequest
        {
            Password = Password,
        });
        Assert.That(oldPassword.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        await LoginAsync(client, newPassword);
    }
}
