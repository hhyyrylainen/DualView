using System.Net;

namespace DualView.Server.Security;

public static class LocalConnection
{
    private const string ForwardedHeaderPrefix = "X-Forwarded-";
    private static readonly string[] ProxyHeaders = ["Forwarded", "X-Real-IP", "Via"];

    /// <summary>
    ///   Checks that a request comes from this computer. Requests through a reverse proxy running on this computer
    ///   also have a local address, so requests that have headers added by proxies are never local.
    /// </summary>
    public static bool IsLocal(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;

        return address != null && IPAddress.IsLoopback(address) && !IsForwarded(context.Request.Headers);
    }

    private static bool IsForwarded(IHeaderDictionary headers)
    {
        foreach (var name in headers.Keys)
        {
            if (name.StartsWith(ForwardedHeaderPrefix, StringComparison.OrdinalIgnoreCase) ||
                ProxyHeaders.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
