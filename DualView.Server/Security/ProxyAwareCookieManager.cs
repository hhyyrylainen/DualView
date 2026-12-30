using Microsoft.AspNetCore.Authentication.Cookies;

namespace DualView.Server.Security;

/// <summary>
///   Makes cookies only work with HTTPS when the browser uses that for connecting to a reverse proxy, even though the
///   proxy doesn't use it for connecting to this server. Used for all cookie writes, including when a login is renewed.
/// </summary>
public class ProxyAwareCookieManager : ICookieManager
{
    private readonly ChunkingCookieManager cookieManager = new();

    public string? GetRequestCookie(HttpContext context, string key)
    {
        return cookieManager.GetRequestCookie(context, key);
    }

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
    {
        SetSecure(context, options);
        cookieManager.AppendResponseCookie(context, key, value, options);
    }

    public void DeleteCookie(HttpContext context, string key, CookieOptions options)
    {
        SetSecure(context, options);
        cookieManager.DeleteCookie(context, key, options);
    }

    private static void SetSecure(HttpContext context, CookieOptions options)
    {
        // This is used no matter where the request is from, as the proxy may be on another computer. Making up the
        // header only affects the cookie of the one doing it.
        if (ProxyHeaders.IsHttps(context.Request.Headers))
            options.Secure = true;
    }
}
