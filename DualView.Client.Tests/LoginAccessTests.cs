using System.Net;
using System.Net.Http.Json;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using Microsoft.AspNetCore.SignalR.Client;

namespace DualView.Client.Tests;

/// <summary>
///   Tests which requests are allowed with and without a login
/// </summary>
[Parallelizable(ParallelScope.Self)]
[TestFixture]
public class LoginAccessTests : LoginTestBase
{
    [Test]
    public async Task PasswordCanOnlyBeSetLocally()
    {
        using var client = Server.CreateRemoteClient();
        using var rejected = await client.PutAsJsonAsync("/api/v1/Auth/password", new SetWebPasswordRequest
        {
            Password = Password,
        });
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        using var tooShort = await SetPasswordAsync("short");
        Assert.That(tooShort.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

        // Even with a login other devices can't change the password
        await LoginAsync(client, Password);
        using var forbidden = await client.PutAsJsonAsync("/api/v1/Auth/password", new SetWebPasswordRequest
        {
            Password = "something else here",
        });
        Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var forbiddenRemove = await client.DeleteAsync("/api/v1/Auth/password");
        Assert.That(forbiddenRemove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task EverythingNeedsLogin()
    {
        using var client = Server.CreateRemoteClient();
        await AssertAllRejectedAsync(client);

        await LoginAsync(client, Password);
        foreach (var address in ProtectedAddresses)
        {
            using var response = await client.GetAsync(address);
            Assert.That(response.StatusCode, Is.Not.EqualTo(HttpStatusCode.Unauthorized), address);
        }

        // The password must not be available anywhere
        var settings = await client.GetStringAsync("/api/v1/Settings");
        Assert.That(settings, Does.Not.Contain("assword"));
    }

    [Test]
    public async Task DesktopAppDoesNotNeedLogin()
    {
        // Same connections as in the desktop app
        await using var runner = new HubConnectionBuilder().WithUrl(new Uri(new Uri(Server.BaseUrl), "/hubs/runner"))
            .Build();
        await using var realtime = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(Server.BaseUrl), "/hubs/realtime")).Build();
        await runner.StartAsync();
        await realtime.StartAsync();

        var folder = await Server.Database.CreateMediaFolder("From desktop", 1);
        Assert.That(folder, Is.GreaterThan(0));
        Assert.That(runner.State, Is.EqualTo(HubConnectionState.Connected));
        Assert.That(realtime.State, Is.EqualTo(HubConnectionState.Connected));
    }

    [Test]
    [TestCase("Forwarded", "for=192.0.2.1")]
    [TestCase("X-Forwarded-For", "192.0.2.1")]
    [TestCase("X-Forwarded-Host", "example.com")]
    [TestCase("x-forwarded-proto", "https")]
    [TestCase("X-Real-IP", "127.0.0.1")]
    public async Task ProxiedRequestsAreNotLocal(string header, string value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/ping");
        request.Headers.Add(header, value);
        using var response = await Server.HttpClient.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task CookieIsProtected()
    {
        using var handler = new HttpClientHandler { UseCookies = false };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(Server.BaseUrl) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Auth/login");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Content = JsonContent.Create(new WebLoginRequest { Password = Password });
        using var response = await client.SendAsync(request);

        var cookie = response.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        Assert.That(cookie, Does.Contain("httponly").And.Contain("samesite=strict").And.Contain("secure")
            .And.Contain("expires="));
    }

    [Test]
    public async Task LoginSurvivesRestart()
    {
        using var client = Server.CreateRemoteClient();
        await LoginAsync(client, Password);
        await Server.RestartAsync();
        using var response = await client.GetAsync("/api/v1/ping");
        Assert.That(response.IsSuccessStatusCode);
    }

    [Test]
    public async Task RemovingPasswordPreventsLogin()
    {
        using var client = Server.CreateRemoteClient();
        await LoginAsync(client, Password);

        await RemovePasswordAsync();
        await AssertAllRejectedAsync(client);
    }

    [Test]
    public async Task AttemptsAreLimited()
    {
        using var client = Server.CreateRemoteClient();
        var limited = false;

        for (var i = 0; i < 15 && !limited; ++i)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/Auth/login", new WebLoginRequest
            {
                Password = "wrong",
            });
            limited = response.StatusCode == HttpStatusCode.TooManyRequests;
        }

        Assert.That(limited);
    }

    [Test]
    public async Task AttemptsBehindProxyAreLimitedByClient()
    {
        for (var i = 0; i < 10; ++i)
            Assert.That(await TryLoginAsync("198.51.100.1"), Is.EqualTo(HttpStatusCode.Unauthorized));

        // Clients can add their own addresses before the one added by the proxy
        Assert.That(await TryLoginAsync("198.51.100.1"), Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(await TryLoginAsync("192.0.2.77, 198.51.100.1"), Is.EqualTo(HttpStatusCode.TooManyRequests));

        Assert.That(await TryLoginAsync("198.51.100.2"), Is.EqualTo(HttpStatusCode.Unauthorized));

        // There is also a limit for everyone together
        var limited = false;
        for (var i = 0; i < 100 && !limited; ++i)
            limited = await TryLoginAsync($"203.0.113.{i}") == HttpStatusCode.TooManyRequests;

        Assert.That(limited);
        return;

        async Task<HttpStatusCode> TryLoginAsync(string forwardedFor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Auth/login");
            request.Headers.Add("X-Forwarded-For", forwardedFor);
            request.Content = JsonContent.Create(new WebLoginRequest { Password = "wrong" });
            using var response = await Server.HttpClient.SendAsync(request);
            return response.StatusCode;
        }
    }

    [Test]
    public async Task LoginCanAlwaysBeRequired()
    {
        Server.WriteConfiguration("AlwaysRequireLogin: true");
        await Server.RestartAsync();

        using var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() });
        client.BaseAddress = new Uri(Server.BaseUrl);
        await AssertAllRejectedAsync(client);

        // A proxy may make anyone look local, so the password can't be changed in this mode
        await LoginAsync(client, Password);
        using var change = await client.PutAsJsonAsync("/api/v1/Auth/password", new SetWebPasswordRequest
        {
            Password = Password,
        });
        Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var status = await client.GetFromJsonAsync<WebLoginStatusResponse>("/api/v1/Auth/status");
        Assert.That(status!.HasAccess);
        Assert.That(status.CanChangePassword, Is.False);
    }
}
