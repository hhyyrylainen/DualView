namespace DualView.Server.Security;

/// <summary>
///   Prevents other websites from using this server through the browser of the user. Needed as local requests have
///   access without a cookie, and as the login cookie is also sent for requests from other subdomains of the same site.
/// </summary>
public static class CrossOriginProtection
{
    private static readonly string[] ExtensionSchemes = ["moz-extension", "chrome-extension"];

    public static void UseCrossOriginProtection(this IApplicationBuilder app)
    {
        app.Use((context, next) =>
        {
            if (!WebLoginSetup.IsAPIPath(context.Request.Path) || IsAllowed(context.Request))
                return next(context);

            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CrossOriginProtection))
                .LogWarning("Rejected a request from another website ({Origin}) to {Path}",
                    context.Request.Headers.Origin.ToString(), context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        });
    }

    /// <summary>
    ///   Checks that a request is not sent by another website. Programs other than browsers don't send the headers this
    ///   uses, so those are always allowed.
    /// </summary>
    public static bool IsAllowed(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        var hasOrigin = Uri.TryCreate(origin, UriKind.Absolute, out var originAddress);

        if (hasOrigin && ExtensionSchemes.Contains(originAddress!.Scheme))
            return IsBrowserPluginPath(request.Path);

        // Websites can't change this header. This is preferred as it also works with proxies that replace the host, but
        // browsers don't send this for all WebSocket connections, or without HTTPS (except to localhost).
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0)
            return site is "same-origin" or "none";

        if (origin.Length < 1)
            return true;

        // The origin can also be the text "null", for example in sandboxed frames
        return hasOrigin && (IsSameHost(originAddress!, request.Host.Value) ||
            IsSameHost(originAddress!, ProxyHeaders.GetHost(request.Headers)));
    }

    /// <summary>
    ///   The protocol is not compared as a proxy may not tell which one the browser uses
    /// </summary>
    private static bool IsSameHost(Uri origin, string? host)
    {
        return !string.IsNullOrEmpty(host) &&
            Uri.TryCreate($"{origin.Scheme}://{host}", UriKind.Absolute, out var hostAddress) &&
            origin.Authority.Equals(hostAddress.Authority, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBrowserPluginPath(PathString path)
    {
        return path.Value?.Split('/') is ["", var api, _, var plugin] &&
            api.Equals("api", StringComparison.OrdinalIgnoreCase) &&
            plugin.Equals("browser-plugin", StringComparison.OrdinalIgnoreCase);
    }
}
