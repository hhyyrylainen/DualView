namespace Backend.Services;

/// <summary>
///   Stores browser request headers captured from a browser plugin websocket connection.
/// </summary>
public sealed class BrowserImpersonationHeaders
{
    /// <summary>
    ///   Only headers that are known to be safe are sent to other websites. Requests to the server can also have
    ///   headers with login information and headers added by reverse proxies.
    /// </summary>
    private static readonly HashSet<string> AllowedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "User-Agent",
        "Accept",
        "Accept-Charset",
        "Accept-Encoding",
        "Accept-Language",
        "DNT",
        "Sec-GPC",
    };

    /// <summary>
    ///   Information about the browser that Chrome sends in multiple headers
    /// </summary>
    private const string ClientHintPrefix = "Sec-CH-UA";

    /// <summary>
    ///   Initializes a new instance of the <see cref="BrowserImpersonationHeaders"/> class.
    /// </summary>
    /// <param name="headers">The headers to store. The ones that are not safe to send to websites are ignored.</param>
    public BrowserImpersonationHeaders(IReadOnlyDictionary<string, string> headers)
    {
        Headers = headers.Where(h => IsAllowed(h.Key))
            .ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///   Gets the captured headers that are safe to send to websites.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>
    ///   Adds captured browser headers to an HTTP request without replacing explicitly configured headers.
    ///   The captured user agent always replaces the request user agent.
    /// </summary>
    /// <param name="request">The request to configure.</param>
    /// <param name="htmlRequest">If this is a request for HTML</param>
    public void ConfigureHttpRequest(HttpRequestMessage request, bool htmlRequest)
    {
        foreach (var header in Headers)
        {
            if (header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Remove("User-Agent");
                request.Headers.TryAddWithoutValidation("User-Agent", header.Value);
                continue;
            }

            if (request.Headers.Contains(header.Key) || request.Content?.Headers.Contains(header.Key) == true)
                continue;

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        // Set some specific headers
        if (htmlRequest)
        {
            request.Headers.Accept.Clear();
            request.Headers.TryAddWithoutValidation("Accept",
                "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
            request.Headers.TryAddWithoutValidation("Priority", "u=0, i");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "none");
            request.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");
        }

        // request.Headers.Connection.ParseAdd("keep-alive");
        request.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
    }

    /// <summary>
    ///   Headers to pass to cURL download.
    /// </summary>
    /// <returns>Headers for cURL to do this impersonation</returns>
    public IEnumerable<KeyValuePair<string, string>> PassedHeaders()
    {
        foreach (var header in Headers)
            yield return header;

        yield return new KeyValuePair<string, string>("Upgrade-Insecure-Requests", "1");
    }

    private static bool IsAllowed(string header)
    {
        return AllowedHeaders.Contains(header) ||
            header.StartsWith(ClientHintPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
