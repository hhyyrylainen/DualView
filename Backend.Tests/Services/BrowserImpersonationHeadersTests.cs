using Backend.Services;

namespace Backend.Tests.Services;

public class BrowserImpersonationHeadersTests
{
    [Fact]
    public void OnlyBrowserHeaders_AreSentToWebsites()
    {
        var safe = new Dictionary<string, string>
        {
            ["user-agent"] = "Test browser",
            ["Accept"] = "*/*",
            ["Accept-Language"] = "en",
            ["Sec-CH-UA"] = "\"Test\"",
            ["Sec-CH-UA-Platform"] = "\"Linux\"",
            ["DNT"] = "1",
        };

        var headers = new BrowserImpersonationHeaders(new Dictionary<string, string>(safe)
        {
            ["Cookie"] = "DualViewLogin=secret",
            ["Authorization"] = "Basic secret",
            ["Proxy-Authorization"] = "Basic secret",
            ["X-Forwarded-For"] = "192.0.2.1",
            ["X-Forwarded-Proto"] = "https",
            ["Forwarded"] = "for=192.0.2.1",
            ["X-Real-IP"] = "192.0.2.1",
            ["Via"] = "1.1 example.com",
            ["Cf-Access-Jwt-Assertion"] = "secret",
            ["X-Auth-Request-Email"] = "user@example.com",
            ["Origin"] = "moz-extension://test",
            ["Host"] = "dualview.example.com",
        });

        // The stored headers are also saved in the database
        Assert.Equal(safe.Keys.Order(), headers.Headers.Keys.Order());
        Assert.Equal(safe.Keys.Append("Upgrade-Insecure-Requests").Order(),
            headers.PassedHeaders().Select(h => h.Key).Order());

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com");
        headers.ConfigureHttpRequest(request, false);
        Assert.Equal(safe.Keys.Append("Upgrade-Insecure-Requests").Order(StringComparer.OrdinalIgnoreCase),
            request.Headers.Select(h => h.Key).Order(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
    }
}
