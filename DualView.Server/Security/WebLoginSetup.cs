using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Backend.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;

namespace DualView.Server.Security;

/// <summary>
///   Configures access control: everything needs access unless it is specifically marked as allowing anonymous use
/// </summary>
public static class WebLoginSetup
{
    public const string LoginRateLimit = "login";

    private const string CookieName = "DualViewLogin";
    private const string KeysFolder = "login-keys";
    private const int LoginAttemptsPerMinute = 10;
    private const int TotalLoginAttemptsPerMinute = 100;
    private static readonly TimeSpan LoginLifetime = TimeSpan.FromDays(180);

    private static readonly string[] APIPrefixes = ["/api", "/hubs"];

    public static void AddWebLogin(this IServiceCollection services, IDataFolderService dataFolderService)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IWebLoginService, WebLoginService>();
        services.AddSingleton<IAuthorizationHandler, LocalOrLoggedInHandler>();

        // These are stored to keep logins working after a server restart
        services.AddDataProtection()
            .SetApplicationName("DualView")
            .PersistKeysToFileSystem(CreateKeysFolder(dataFolderService));

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.CookieManager = new ProxyAwareCookieManager();
            options.ExpireTimeSpan = LoginLifetime;
            options.SlidingExpiration = true;

            options.Events.OnValidatePrincipal = async context =>
            {
                var webLogin = context.HttpContext.RequestServices.GetRequiredService<IWebLoginService>();
                if (!await webLogin.IsLoginValidAsync(context.Principal))
                    context.RejectPrincipal();
            };

            // The login is a part of the Blazor app so there is no page to redirect to
            options.Events.OnRedirectToLogin = context =>
                RejectAsync(context.HttpContext, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context =>
                RejectAsync(context.HttpContext, StatusCodes.Status401Unauthorized);
        });

        var policy = new AuthorizationPolicyBuilder(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddRequirements(new LocalOrLoggedInRequirement())
            .Build();

        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(policy)
            .SetFallbackPolicy(policy);

        // The address of the browser is not reliable if a proxy is configured incorrectly, so there is also a limit for
        // everyone together
        var totalLimiter = CreateLoginLimiter(TotalLoginAttemptsPerMinute);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimit, context => RateLimitPartition.Get(
                GetRateLimitAddress(GetClientAddress(context)),
                _ => RateLimiter.CreateChained(CreateLoginLimiter(LoginAttemptsPerMinute), totalLimiter)));
        });
    }

    /// <summary>
    ///   Makes errors from APIs keep their status code and content instead of showing the not found page
    /// </summary>
    public static void UsePlainAPIErrors(this IApplicationBuilder app)
    {
        app.Use((context, next) =>
        {
            if (APIPrefixes.Any(p => context.Request.Path.StartsWithSegments(p)) &&
                context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            {
                statusCodePages.Enabled = false;
            }

            return next(context);
        });
    }

    private static Task RejectAsync(HttpContext context, int statusCode)
    {
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebLoginSetup))
            .LogWarning("Unauthorized request from {IpAddress}", GetClientAddress(context));
        context.Response.StatusCode = statusCode;
        return Task.CompletedTask;
    }

    private static FixedWindowRateLimiter CreateLoginLimiter(int attemptsPerMinute)
    {
        return new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = attemptsPerMinute,
            Window = TimeSpan.FromMinutes(1),
        });
    }

    /// <summary>
    ///   Gets the address of the browser when there is a reverse proxy on this computer. Only for limits and logging, as
    ///   the address may be made up by the client. Must not be used for giving access.
    /// </summary>
    private static IPAddress? GetClientAddress(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;

        if (address == null || !IPAddress.IsLoopback(address))
            return address;

        // The proxy adds the address that it sees as the last one
        var forwarded = context.Request.Headers["X-Forwarded-For"].LastOrDefault()?.Split(',')[^1].Trim();
        return IPEndPoint.TryParse(forwarded ?? string.Empty, out var client) ? client.Address : address;
    }

    private static string GetRateLimitAddress(IPAddress? address)
    {
        if (address == null)
            return string.Empty;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        // A single device usually has a whole /64 network of addresses to use
        return Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8));
    }

    private static DirectoryInfo CreateKeysFolder(IDataFolderService dataFolderService)
    {
        var path = Path.Join(dataFolderService.GetDataFolderPath(), KeysFolder);

        // Anyone who can read the keys can create valid login cookies
        return OperatingSystem.IsWindows()
            ? Directory.CreateDirectory(path)
            : Directory.CreateDirectory(path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
