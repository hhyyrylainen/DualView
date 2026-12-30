using System.Text.Json;

namespace DualView.Shared.Utils;

/// <summary>
///   Helpers for turning failed HTTP responses into exceptions with readable error messages
/// </summary>
public static class HttpResponseUtils
{
    /// <summary>
    ///   Reads a human-readable error description from a failed response
    /// </summary>
    public static async Task<string> ReadErrorDescriptionAsync(HttpResponseMessage response)
    {
        var responseBody = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(responseBody) ||
            response.Content.Headers.ContentType?.MediaType == "text/html")
        {
            return $"Server returned {(int)response.StatusCode} {response.ReasonPhrase}.";
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.String)
                return root.GetString() ?? responseBody;

            if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                return detail.GetString() ?? responseBody;

            if (root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                return title.GetString() ?? responseBody;
        }
        catch (JsonException)
        {
            // The response may be plain text.
        }

        return responseBody;
    }

    /// <summary>
    ///   Like <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/> but includes the server's error description
    ///   in the thrown exception
    /// </summary>
    public static async Task EnsureSuccessStatusCodeWithDescriptionAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return;

        var description = await ReadErrorDescriptionAsync(response);
        throw new HttpRequestException(description, null, response.StatusCode);
    }
}
