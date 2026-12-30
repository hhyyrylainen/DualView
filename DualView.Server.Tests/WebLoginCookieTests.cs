using System.Security.Claims;
using Backend.Services;
using DualView.Server.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;

namespace DualView.Server.Tests;

public sealed class WebLoginCookieTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("dualview-cookie-test-").FullName;
    private readonly AdjustableTime time = new();
    private readonly ServiceProvider services;

    public WebLoginCookieTests()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddWebLogin(new TemporaryFolder(folder));
        collection.AddSingleton<IWebLoginService, AcceptingLoginService>();
        collection.Configure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme,
            options => options.TimeProvider = time);
        services = collection.BuildServiceProvider();
    }

    [Theory]
    [InlineData("https", true)]
    [InlineData("http", false)]
    public async Task RenewedCookie_IsAsProtectedAsOriginal(string browserProtocol, bool secure)
    {
        var (login, _) = CreateContext(browserProtocol);
        await login.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("test", "1")], "test")),
            new AuthenticationProperties { IsPersistent = true });
        var original = login.Response.Headers.SetCookie.ToString();
        Assert.Equal(secure, original.Contains("secure", StringComparison.OrdinalIgnoreCase));

        // Logins are renewed after half of their lifetime
        time.Now += TimeSpan.FromDays(100);
        var (request, response) = CreateContext(browserProtocol);
        request.Request.Headers.Cookie = original.Split(';')[0];
        Assert.True((await request.AuthenticateAsync()).Succeeded);
        await response.StartAsync();

        var renewed = request.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("DualViewLogin=", renewed);
        Assert.NotEqual(original, renewed);
        Assert.Contains("httponly", renewed);
        Assert.Equal(secure, renewed.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("X-Forwarded-Proto", "https", true)]
    [InlineData("X-Forwarded-Proto", "http, https", true)]
    [InlineData("X-Forwarded-Proto", "https, http", false)]
    [InlineData("X-Forwarded-Proto", "httpsomething", false)]
    [InlineData("Forwarded", "for=192.0.2.1;proto=https", true)]
    [InlineData("Forwarded", "for=192.0.2.1; Proto=\"https\"", true)]
    [InlineData("Forwarded", "proto=http, for=192.0.2.1;proto=https", true)]
    [InlineData("Forwarded", "proto=https, for=192.0.2.1;proto=http", false)]
    [InlineData("Forwarded", "for=192.0.2.1", false)]
    public void Cookies_AreSecureWhenLastProxyUsesHttps(string header, string value, bool secure)
    {
        var manager = new ProxyAwareCookieManager();

        var append = new DefaultHttpContext();
        append.Request.Headers[header] = value;
        manager.AppendResponseCookie(append, "test", "1", new CookieOptions());
        Assert.Equal(secure, append.Response.Headers.SetCookie.ToString().Contains("secure"));

        var delete = new DefaultHttpContext();
        delete.Request.Headers[header] = value;
        manager.DeleteCookie(delete, "test", new CookieOptions());
        var deleted = delete.Response.Headers.SetCookie.ToString();
        Assert.Contains("expires=Thu, 01 Jan 1970", deleted);
        Assert.Equal(secure, deleted.Contains("secure"));
    }

    public void Dispose()
    {
        services.Dispose();
        Directory.Delete(folder, true);
    }

    private (HttpContext Context, StartableResponse Response) CreateContext(string browserProtocol)
    {
        var response = new StartableResponse();

        // Each request has its own scope, which has its own authentication handlers
        var context = new DefaultHttpContext { RequestServices = services.CreateScope().ServiceProvider };
        context.Features.Set<IHttpResponseFeature>(response);
        context.Request.Scheme = "http";
        context.Request.Headers["X-Forwarded-Proto"] = browserProtocol;
        return (context, response);
    }

    private class AdjustableTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }

    /// <summary>
    ///   The default one ignores the callbacks that authentication uses for renewing cookies
    /// </summary>
    private class StartableResponse : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> callbacks = [];

        public override void OnStarting(Func<object, Task> callback, object state)
        {
            callbacks.Add((callback, state));
        }

        public async Task StartAsync()
        {
            foreach (var (callback, state) in callbacks)
                await callback(state);
        }
    }

    private class AcceptingLoginService : IWebLoginService
    {
        public Task<bool> IsPasswordSetAsync()
        {
            return Task.FromResult(true);
        }

        public Task<ClaimsPrincipal?> LoginAsync(string password)
        {
            throw new NotSupportedException();
        }

        public Task<bool> IsLoginValidAsync(ClaimsPrincipal? login)
        {
            return Task.FromResult(true);
        }

        public Task SetPasswordAsync(string? password)
        {
            throw new NotSupportedException();
        }

        public CancellationToken GetRevokedToken(ClaimsPrincipal? login)
        {
            return CancellationToken.None;
        }
    }

    private class TemporaryFolder(string path) : IDataFolderService
    {
        public string GetDataFolderPath()
        {
            return path;
        }

        public string GetDatabaseFilePath()
        {
            throw new NotSupportedException();
        }

        public string GetLogsFolderPath()
        {
            throw new NotSupportedException();
        }

        public void EnsureDataFoldersExist()
        {
        }
    }
}
