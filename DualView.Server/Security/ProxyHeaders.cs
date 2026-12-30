using System.Net;

namespace DualView.Server.Security;

/// <summary>
///   Reads the headers that reverse proxies add to requests. Clients can also send these themselves, so these must
///   never be used for giving access.
/// </summary>
public static class ProxyHeaders
{
    private const string Forwarded = "Forwarded";
    private const string ForwardedFor = "X-Forwarded-For";
    private const string ForwardedHost = "X-Forwarded-Host";
    private const string ForwardedProtocol = "X-Forwarded-Proto";
    private const string RealAddress = "X-Real-IP";
    private const string Via = "Via";

    private const string ForwardedHeaderPrefix = "X-Forwarded-";

    /// <summary>
    ///   Checks if a request has any header that shows that it came through a proxy
    /// </summary>
    public static bool IsForwarded(IHeaderDictionary headers)
    {
        foreach (var name in headers.Keys)
        {
            if (name.StartsWith(ForwardedHeaderPrefix, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(Forwarded, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(RealAddress, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(Via, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///   Checks if the browser used HTTPS for connecting to the proxy
    /// </summary>
    public static bool IsHttps(IHeaderDictionary headers)
    {
        return IsHttpsProtocol(GetLastEntry(headers, ForwardedProtocol)) ||
            IsHttpsProtocol(GetForwardedParameter(headers, "proto"));
    }

    /// <summary>
    ///   Gets the host the browser used, for proxies that replace the Host header
    /// </summary>
    public static string? GetHost(IHeaderDictionary headers)
    {
        return GetLastEntry(headers, ForwardedHost) ?? GetForwardedParameter(headers, "host");
    }

    /// <summary>
    ///   Gets the address of the browser when there is a reverse proxy on this computer. Only for limits and logging,
    ///   as the address may be made up by the client.
    /// </summary>
    /// <param name="context">The request to check</param>
    /// <param name="proxyAddsHeaders">
    ///   False if the proxy is known to not add headers, in which case all the headers are from the client
    /// </param>
    public static IPAddress? GetClientAddress(HttpContext context, bool proxyAddsHeaders)
    {
        var connectionAddress = context.Connection.RemoteIpAddress;

        if (!proxyAddsHeaders || connectionAddress == null || !IPAddress.IsLoopback(connectionAddress))
            return connectionAddress;

        var headers = context.Request.Headers;
        IPAddress? result = null;

        // Proxies pass through the headers they don't use, so if the headers disagree, some of them are made up by the
        // client and there is no way to know which
        foreach (var value in new[]
                 {
                     GetLastEntry(headers, ForwardedFor), GetLastEntry(headers, RealAddress),
                     GetForwardedParameter(headers, "for"),
                 })
        {
            if (value == null)
                continue;

            if (!IPEndPoint.TryParse(value, out var parsed) || (result != null && !result.Equals(parsed.Address)))
                return connectionAddress;

            result = parsed.Address;
        }

        return result ?? connectionAddress;
    }

    /// <summary>
    ///   Each proxy adds its data last, so only the last entry is from the proxy closest to this server
    /// </summary>
    private static string? GetLastEntry(IHeaderDictionary headers, string name)
    {
        var entry = headers[name].LastOrDefault()?.Split(',')[^1].Trim();
        return string.IsNullOrEmpty(entry) ? null : entry;
    }

    /// <summary>
    ///   Reads the standard header, for example: <c>for="[2001:db8::1]:1234";proto=https;host=example.com</c>
    /// </summary>
    private static string? GetForwardedParameter(IHeaderDictionary headers, string parameter)
    {
        foreach (var pair in GetLastEntry(headers, Forwarded)?.Split(';') ?? [])
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals(parameter, StringComparison.OrdinalIgnoreCase))
                return parts[1].Trim().Trim('"');
        }

        return null;
    }

    private static bool IsHttpsProtocol(string? protocol)
    {
        return string.Equals(protocol, "https", StringComparison.OrdinalIgnoreCase);
    }
}
