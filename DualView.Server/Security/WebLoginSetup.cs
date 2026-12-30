using Backend.Services;
using DualView.Server.Services;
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
    private const string CookieName = "DualViewLogin";
    private const string KeysFolder = "login-keys";
    private static readonly TimeSpan LoginLifetime = TimeSpan.FromDays(180);

    private static readonly string[] APIPrefixes = ["/api", "/hubs"];

    public static void AddWebLogin(this IServiceCollection services, IDataFolderService dataFolderService)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IWebLoginService, WebLoginService>();
        services.AddSingleton<IAuthorizationHandler, LocalOrLoggedInHandler>();
        services.AddSingleton<LoginRateLimiter>();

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
    }

    /// <summary>
    ///   Makes errors from APIs keep their status code and content instead of showing the not found page
    /// </summary>
    public static void UsePlainAPIErrors(this IApplicationBuilder app)
    {
        app.Use((context, next) =>
        {
            if (IsAPIPath(context.Request.Path) &&
                context.Features.Get<IStatusCodePagesFeature>() is { } statusCodePages)
            {
                statusCodePages.Enabled = false;
            }

            return next(context);
        });
    }

    public static bool IsAPIPath(PathString path)
    {
        return APIPrefixes.Any(p => path.StartsWithSegments(p));
    }

    private static Task RejectAsync(HttpContext context, int statusCode)
    {
        var configuration = context.RequestServices.GetRequiredService<IServerConfigurationService>();
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WebLoginSetup))
            .LogWarning("Unauthorized request from {IpAddress}",
                ProxyHeaders.GetClientAddress(context, !configuration.AlwaysRequireLogin));
        context.Response.StatusCode = statusCode;
        return Task.CompletedTask;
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
