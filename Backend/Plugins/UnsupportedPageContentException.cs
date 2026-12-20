namespace Backend.Plugins;

/// <summary>
///   Thrown by a plugin when a page was successfully loaded, but its content is of a type that can't be downloaded
///   (for example, a video hosted on a service that isn't supported). Scanning such a page is not retried, and
///   gallery scans skip the page and continue with the next one.
/// </summary>
public class UnsupportedPageContentException : Exception
{
    public UnsupportedPageContentException(string message) : base(message)
    {
    }
}
