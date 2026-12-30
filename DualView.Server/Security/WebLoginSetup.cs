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
            options.ExpireTimeSpan = LoginLifetime;
            options.SlidingExpiration = true;

            options.Events.OnValidatePrincipal = async context =>
            {
                var webLogin = context.HttpContext.RequestServices.GetRequiredService<IWebLoginService>();
                if (!await webLogin.IsLoginValidAsync(context.Principal))
                    context.RejectPrincipal();
            };

            options.Events.OnSigningIn = context =>
            {
                // The connection to a reverse proxy doesn't use HTTPS even when the browser does
                if (context.Request.Headers["X-Forwarded-Proto"].ToString()
                    .StartsWith("https", StringComparison.OrdinalIgnoreCase))
                {
                    context.CookieOptions.Secure = true;
                }

                return Task.CompletedTask;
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

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                GetRateLimitAddress(context.Connection.RemoteIpAddress), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = LoginAttemptsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                }));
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
            .LogWarning("Unauthorized request from {IpAddress}", context.Connection.RemoteIpAddress);
        context.Response.StatusCode = statusCode;
        return Task.CompletedTask;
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
