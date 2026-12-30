using System.Net;

namespace DualView.Server.Security;

public static class LocalConnection
{
    /// <summary>
    ///   Checks that a request comes from this computer. Requests through a reverse proxy running on this computer
    ///   also have a local address, so requests that have headers added by proxies are never local.
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     The host is checked as any website can make its own domain point to this computer (DNS rebinding), after
    ///     which browsers allow that website to read everything from this server.
    ///   </para>
    /// </remarks>
    public static bool IsLocal(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;

        return address != null && IPAddress.IsLoopback(address) && IsLocalHost(context.Request.Host.Host) &&
            !ProxyHeaders.IsForwarded(context.Request.Headers);
    }

    private static bool IsLocalHost(string host)
    {
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address));
    }
}
