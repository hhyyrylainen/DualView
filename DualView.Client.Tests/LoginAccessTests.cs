using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using DualView.Client.Tests.Fixtures;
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
    [TestCase("Via", "1.1 example.com")]
    public async Task ProxiedRequestsAreNotLocal(string header, string value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/ping");
        request.Headers.Add(header, value);
        using var response = await Server.HttpClient.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task OtherHostNamesAreNotLocal()
    {
        // Any website can make its domain point to this computer
        using var client = new HttpClient();
        client.BaseAddress = new Uri(Server.BaseUrl);
        client.DefaultRequestHeaders.Host = $"attacker.example:{client.BaseAddress.Port}";

        foreach (var address in ProtectedAddresses)
        {
            using var response = await client.GetAsync(address);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), address);
        }

        using var change = await client.PutAsJsonAsync("/api/v1/Auth/password", new SetWebPasswordRequest
        {
            Password = "something else here",
        });
        Assert.That(change.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        using var remove = await client.DeleteAsync("/api/v1/Auth/password");
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        var status = await client.GetFromJsonAsync<WebLoginStatusResponse>("/api/v1/Auth/status");
        Assert.That(status!.HasAccess, Is.False);
        Assert.That(status.CanChangePassword, Is.False);
    }

    [Test]
    public async Task OtherWebsitesAreRejected()
    {
        const string address = "/api/v1/Settings/regenerateBrowserPluginAccessKey";
        var key = await Server.API.RegenerateBrowserPluginAccessKey();

        Assert.That(await SendAsync(Server.HttpClient, "Origin", "https://attacker.example"),
            Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await SendAsync(Server.HttpClient, "Sec-Fetch-Site", "cross-site"),
            Is.EqualTo(HttpStatusCode.Forbidden));

        // A login doesn't help, as other subdomains of the same site also send the cookie
        using var client = Server.CreateRemoteClient();
        await LoginAsync(client, Password);
        Assert.That(await SendAsync(client, "Sec-Fetch-Site", "same-site"), Is.EqualTo(HttpStatusCode.Forbidden));

        var settings = await Server.HttpClient.GetStringAsync("/api/v1/Settings");
        Assert.That(settings, Does.Contain(key));

        Assert.That(await SendAsync(Server.HttpClient, "Origin", Server.BaseUrl), Is.EqualTo(HttpStatusCode.OK));
        return;

        async Task<HttpStatusCode> SendAsync(HttpClient sender, string header, string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, address);
            request.Headers.Add(header, value);
            using var response = await sender.SendAsync(request);
            return response.StatusCode;
        }
    }

    [Test]
    [TestCase("/hubs/runner", "https://attacker.example", false)]
    [TestCase("/hubs/realtime", "https://attacker.example", false)]
    [TestCase("/hubs/realtime", "null", false)]
    [TestCase("/hubs/realtime", "moz-extension://1ebb4022-1a25-47b2-9b85-023057313f45", false)]
    [TestCase("/hubs/realtime", null, true)]
    [TestCase("/api/v3/browser-plugin", "https://attacker.example", false)]
    [TestCase("/api/v3/browser-plugin", "moz-extension://1ebb4022-1a25-47b2-9b85-023057313f45", true)]
    public async Task WebSocketsCheckOrigin(string address, string? origin, bool allowed)
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", origin ?? Server.BaseUrl);
        var connect = socket.ConnectAsync(GetWebSocketAddress(address), CancellationToken.None);

        if (allowed)
        {
            await connect;
            Assert.That(socket.State, Is.EqualTo(WebSocketState.Open));
        }
        else
        {
            Assert.That(async () => await connect, Throws.InstanceOf<WebSocketException>());
        }
    }

    [Test]
    public async Task ChangingPasswordClosesAllConnections()
    {
        using var client = Server.CreateRemoteClient();
        using var login = await client.PostAsJsonAsync("/api/v1/Auth/login", new WebLoginRequest
        {
            Password = Password,
        });
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

        await using var runner = CreateConnection("/hubs/runner", true);
        await using var realtime = CreateConnection("/hubs/realtime", true);
        await using var local = CreateConnection("/hubs/realtime", false);
        var closed = new List<Task>();

        foreach (var connection in new[] { runner, realtime })
        {
            var source = new TaskCompletionSource();
            connection.Closed += _ =>
            {
                source.TrySetResult();
                return Task.CompletedTask;
            };
            closed.Add(source.Task);
        }

        await Task.WhenAll(runner.StartAsync(), realtime.StartAsync(), local.StartAsync());

        // The plugin has its own key, but it also needs the login when used from another device
        var key = await Server.API.RegenerateBrowserPluginAccessKey();
        using var plugin = new ClientWebSocket();
        plugin.Options.SetRequestHeader("X-Forwarded-For", "192.0.2.1");
        plugin.Options.SetRequestHeader("Cookie", cookie);
        await plugin.ConnectAsync(GetWebSocketAddress("/api/v3/browser-plugin"), CancellationToken.None);
        await plugin.SendAsync("HELODV3"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        await plugin.SendAsync(Encoding.UTF8.GetBytes(key), WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[100];
        var ready = await plugin.ReceiveAsync(buffer, CancellationToken.None);
        Assert.That(Encoding.UTF8.GetString(buffer, 0, ready.Count), Is.EqualTo("DVREADY"));
        closed.Add(WaitForCloseAsync());

        await Task.Delay(500);
        Assert.That(closed.Any(t => t.IsCompleted), Is.False);

        using var change = await SetPasswordAsync("a completely new one");
        Assert.That(change.IsSuccessStatusCode);
        await Task.WhenAll(closed).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(local.State, Is.EqualTo(HubConnectionState.Connected));
        return;

        HubConnection CreateConnection(string address, bool remote)
        {
            return new HubConnectionBuilder().WithUrl(Server.BaseUrl + address, options =>
            {
                if (!remote)
                    return;

                options.Headers["X-Forwarded-For"] = "192.0.2.1";
                options.Headers["Cookie"] = cookie;
            }).Build();
        }

        async Task WaitForCloseAsync()
        {
            try
            {
                var result = await plugin.ReceiveAsync(buffer, CancellationToken.None);
                Assert.That(result.MessageType, Is.EqualTo(WebSocketMessageType.Close));
            }
            catch (WebSocketException)
            {
                // Closed without the closing messages
            }
        }
    }

    [Test]
    [DevelopmentOnly]
    public async Task DebuggingNeedsLogin()
    {
        using var client = Server.CreateRemoteClient();
        using var response = await client.GetAsync("/_framework/debug/ws-proxy");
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
    }

    [Test]
    public async Task AttemptsAreLimitedByIPv6Network()
    {
        for (var i = 0; i < 10; ++i)
            Assert.That(await TryLoginAsync($"2001:db8:0:1::{i}"), Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(await TryLoginAsync("2001:db8:0:1:ffff::1"), Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(await TryLoginAsync("2001:db8:0:2::1"), Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task ProxyHeadersAreNotUsedForLimitsWhenLoginIsAlwaysRequired()
    {
        Server.WriteConfiguration("AlwaysRequireLogin: true");
        await Server.RestartAsync();

        for (var i = 0; i < 10; ++i)
            Assert.That(await TryLoginAsync($"198.51.100.{i}"), Is.EqualTo(HttpStatusCode.Unauthorized));

        Assert.That(await TryLoginAsync("198.51.100.100"), Is.EqualTo(HttpStatusCode.TooManyRequests));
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
        using var remove = await client.DeleteAsync("/api/v1/Auth/password");
        Assert.That(remove.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

        var status = await client.GetFromJsonAsync<WebLoginStatusResponse>("/api/v1/Auth/status");
        Assert.That(status!.HasAccess);
        Assert.That(status.CanChangePassword, Is.False);
        Assert.That(status.PasswordSet);
    }

    private Uri GetWebSocketAddress(string address)
    {
        return new Uri(Server.BaseUrl.Replace("http://", "ws://") + address);
    }

    private async Task<HttpStatusCode> TryLoginAsync(string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Auth/login");
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        request.Content = JsonContent.Create(new WebLoginRequest { Password = "wrong" });
        using var response = await Server.HttpClient.SendAsync(request);
        return response.StatusCode;
    }
}
