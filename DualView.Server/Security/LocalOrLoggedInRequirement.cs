using DualView.Server.Services;
using Microsoft.AspNetCore.Authorization;

namespace DualView.Server.Security;

/// <summary>
///   Requires that a request comes from this computer or has a valid login cookie
/// </summary>
public class LocalOrLoggedInRequirement : IAuthorizationRequirement;

public class LocalOrLoggedInHandler : AuthorizationHandler<LocalOrLoggedInRequirement>
{
    /// <summary>
    ///   Contains only the program files of the Blazor app. Blazor adds an endpoint here that ignores AllowAnonymous.
    /// </summary>
    private const string FrameworkFilesPath = "/_framework";

    /// <summary>
    ///   The debugging proxy, which only exists in development, is also under the framework path
    /// </summary>
    private const string DebugPath = "/debug";

    private readonly IServerConfigurationService configuration;
    private readonly IHttpContextAccessor contextAccessor;

    public LocalOrLoggedInHandler(IServerConfigurationService configuration, IHttpContextAccessor contextAccessor)
    {
        this.configuration = configuration;
        this.contextAccessor = contextAccessor;
    }

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        LocalOrLoggedInRequirement requirement)
    {
        // The cookie authentication has already checked that the login is still valid
        if (context.User.Identity?.IsAuthenticated == true)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var httpContext = context.Resource as HttpContext ?? contextAccessor.HttpContext;

        if (httpContext == null)
            return Task.CompletedTask;

        if (IsFrameworkFile(httpContext.Request.Path) ||
            (!configuration.AlwaysRequireLogin && LocalConnection.IsLocal(httpContext)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    private static bool IsFrameworkFile(PathString path)
    {
        return path.StartsWithSegments(FrameworkFilesPath, out var remaining) &&
            !remaining.StartsWithSegments(DebugPath);
    }
}
