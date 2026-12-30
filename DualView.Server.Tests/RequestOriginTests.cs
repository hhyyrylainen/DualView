using System.Net;
using DualView.Server.Security;
using Microsoft.AspNetCore.Http;

namespace DualView.Server.Tests;

/// <summary>
///   Tests for finding out where requests come from
/// </summary>
public class RequestOriginTests
{
    [Theory]
    [InlineData("localhost:7362", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("127.0.0.1:7362", true)]
    [InlineData("[::1]:7362", true)]
    [InlineData("attacker.example:7362", false)]
    [InlineData("localhost.attacker.example", false)]
    [InlineData("127.0.0.1.attacker.example", false)]
    [InlineData("192.168.1.2:7362", false)]
    [InlineData("", false)]
    public void Local_RequiresLocalHost(string host, bool local)
    {
        Assert.Equal(local, LocalConnection.IsLocal(CreateContext(host: host)));
    }

    [Fact]
    public void Local_RequiresLocalAddress()
    {
        var context = CreateContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.2");
        Assert.False(LocalConnection.IsLocal(context));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("same-origin", null, true)]
    [InlineData("none", null, true)]
    [InlineData("same-site", null, false)]
    [InlineData("cross-site", null, false)]
    [InlineData("cross-site", "https://dualview.example.com", false)]
    [InlineData(null, "https://dualview.example.com", true)]
    [InlineData(null, "https://DualView.example.com:443", true)]
    [InlineData(null, "https://dualview.example.com:8443", false)]
    [InlineData(null, "https://other.example.com", false)]
    [InlineData(null, "https://dualview.example.com.attacker.example", false)]
    [InlineData(null, "null", false)]
    [InlineData(null, "garbage", false)]
    // The proxy may have replaced the host
    [InlineData("same-origin", "https://public.example.com", true)]
    public void CrossOrigin_IsRejected(string? site, string? origin, bool allowed)
    {
        var request = CreateContext(host: "dualview.example.com").Request;
        if (site != null)
            request.Headers["Sec-Fetch-Site"] = site;
        if (origin != null)
            request.Headers.Origin = origin;

        Assert.Equal(allowed, CrossOriginProtection.IsAllowed(request));
    }

    [Theory]
    [InlineData("X-Forwarded-Host", "public.example.com")]
    [InlineData("Forwarded", "for=192.0.2.1;host=public.example.com")]
    public void CrossOrigin_UsesHostFromProxy(string header, string value)
    {
        var request = CreateContext(header, value).Request;
        request.Headers.Origin = "https://public.example.com";
        Assert.True(CrossOriginProtection.IsAllowed(request));

        request.Headers.Origin = "https://other.example.com";
        Assert.False(CrossOriginProtection.IsAllowed(request));
    }

    [Theory]
    [InlineData("/api/v3/browser-plugin", true)]
    [InlineData("/api/v1/Settings", false)]
    [InlineData("/api/v1/Settings/browser-plugin", false)]
    [InlineData("/hubs/realtime", false)]
    public void Extensions_CanOnlyUsePluginConnection(string path, bool allowed)
    {
        var request = CreateContext().Request;
        request.Path = path;
        request.Headers.Origin = "moz-extension://1ebb4022-1a25-47b2-9b85-023057313f45";

        // This is what Firefox sends for extensions
        request.Headers["Sec-Fetch-Site"] = "same-origin";
        Assert.Equal(allowed, CrossOriginProtection.IsAllowed(request));
    }

    [Theory]
    [InlineData("X-Forwarded-For", "192.0.2.1", "192.0.2.1")]
    [InlineData("X-Forwarded-For", "203.0.113.5, 192.0.2.1", "192.0.2.1")]
    [InlineData("X-Real-IP", "192.0.2.1", "192.0.2.1")]
    [InlineData("Forwarded", "for=192.0.2.1;proto=https", "192.0.2.1")]
    [InlineData("Forwarded", "for=203.0.113.5, proto=https;for=\"[2001:db8::1]:1234\"", "2001:db8::1")]
    [InlineData("Forwarded", "for=unknown", "127.0.0.1")]
    [InlineData("Via", "1.1 example.com", "127.0.0.1")]
    public void ClientAddress_IsReadFromAllProxyHeaders(string header, string value, string expected)
    {
        var context = CreateContext(header, value);
        Assert.Equal(IPAddress.Parse(expected), ProxyHeaders.GetClientAddress(context, true));
        Assert.Equal(IPAddress.Loopback, ProxyHeaders.GetClientAddress(context, false));

        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.2");
        Assert.Equal(context.Connection.RemoteIpAddress, ProxyHeaders.GetClientAddress(context, true));
    }

    [Fact]
    public void ClientAddress_IsNotUsedWhenHeadersDisagree()
    {
        var context = CreateContext("X-Real-IP", "192.0.2.1");
        context.Request.Headers["X-Forwarded-For"] = "192.0.2.1";
        Assert.Equal(IPAddress.Parse("192.0.2.1"), ProxyHeaders.GetClientAddress(context, true));

        // Made up by the client, and passed through by a proxy that only uses the other header
        context.Request.Headers["X-Forwarded-For"] = "203.0.113.5";
        Assert.Equal(IPAddress.Loopback, ProxyHeaders.GetClientAddress(context, true));
    }

    private static HttpContext CreateContext(string? header = null, string? value = null,
        string host = "localhost:7362")
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Host = new HostString(host);
        if (header != null)
            context.Request.Headers[header] = value;
        return context;
    }
}
