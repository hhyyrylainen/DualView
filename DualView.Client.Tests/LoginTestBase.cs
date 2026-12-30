using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using DualView.Client.Tests.Fixtures;
using DualView.Shared.Requests;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Playwright;

namespace DualView.Client.Tests;

/// <summary>
///   Base for access control tests. These have their own server as these change the password and restart it.
/// </summary>
public abstract class LoginTestBase : WebTestBase
{
    protected const string Password = "correct horse battery";

    private TestServer server = null!;
    protected TestCollection Collection = null!;

    protected override TestServer Server => server;

    protected string[] ProtectedAddresses =>
    [
        "/api/v1/Settings", "/api/v1/ping", "/api/v1/MediaFolder", $"/api/v1/Collection/{Collection.Id}/thumbnail",
        $"/api/v1/MediaContent/{Collection.MediaIds[0]}/thumbnail",
        $"/api/v1/MediaContent/{Collection.MediaIds[0]}/content", "/api/v1/doesNotExist", "/hubs/runner",
        "/hubs/realtime", "/api/1/browser-plugin",
    ];

    // Not a set up method as this needs to run before the page of the base class is created
    [OneTimeSetUp]
    public async Task StartServer()
    {
        server = await TestServer.StartNewAsync();
        Collection = await server.Data.CreateCollectionAsync("Private", 2);
    }

    [OneTimeTearDown]
    public async Task StopServer()
    {
        if (server != null!)
            await server.DisposeAsync();
    }

    /// <summary>
    ///   Restarting also resets the limit for login attempts
    /// </summary>
    [SetUp]
    public async Task ResetServer()
    {
        server.WriteConfiguration(string.Empty);
        await server.RestartAsync();
        using var response = await SetPasswordAsync(Password);
        Assert.That(response.IsSuccessStatusCode);
    }

    public override BrowserNewContextOptions ContextOptions()
    {
        var options = base.ContextOptions();
        options.ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Forwarded-For"] = "192.0.2.1" };
        return options;
    }

    protected static async Task LoginAsync(HttpClient client, string password)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/Auth/login", new WebLoginRequest
        {
            Password = password,
        });
        Assert.That(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    protected Task<HttpResponseMessage> SetPasswordAsync(string password)
    {
        return server.HttpClient.PutAsJsonAsync("/api/v1/Auth/password", new SetWebPasswordRequest
        {
            Password = password,
        });
    }

    protected async Task RemovePasswordAsync()
    {
        using var response = await server.HttpClient.DeleteAsync("/api/v1/Auth/password");
        Assert.That(response.IsSuccessStatusCode);
    }

    protected async Task AssertAllRejectedAsync(HttpClient client)
    {
        foreach (var address in ProtectedAddresses)
        {
            using var response = await client.GetAsync(address);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), address);
            Assert.That(await response.Content.ReadAsStringAsync(), Is.Empty, address);
        }

        var forwarded = client.DefaultRequestHeaders.Contains("X-Forwarded-For");

        foreach (var hub in new[] { "/hubs/runner", "/hubs/realtime" })
        {
            await using var connection = new HubConnectionBuilder().WithUrl(server.BaseUrl + hub, options =>
            {
                if (forwarded)
                    options.Headers["X-Forwarded-For"] = "192.0.2.1";
            }).Build();
            await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        }

        using var socket = new ClientWebSocket();
        if (forwarded)
            socket.Options.SetRequestHeader("X-Forwarded-For", "192.0.2.1");
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(
            new Uri(server.BaseUrl.Replace("http://", "ws://") + "/api/1/browser-plugin"), CancellationToken.None));
    }
}
