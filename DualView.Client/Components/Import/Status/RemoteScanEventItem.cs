using DualView.Shared.Models.DTO;

namespace DualView.Client.Components.Import.Status;

/// <summary>
///   An event in the status tab
/// </summary>
public sealed class RemoteScanEventItem
{
    private static readonly string[] WarningWords = ["fail", "retry", "warning", "error"];

    public RemoteScanEventItem(RemoteScanEventDTO scanEvent)
    {
        Event = scanEvent;
        IsWarningOrError = WarningWords.Any(w => scanEvent.EventType.Contains(w, StringComparison.OrdinalIgnoreCase));
        IsAcknowledged = IsWarningOrError && scanEvent.Acknowledged;
        MainLink = GetWebLink(scanEvent.MainUrl);
        ReferrerLink = GetWebLink(scanEvent.ReferrerUrl);
    }

    public RemoteScanEventDTO Event { get; }
    public bool IsWarningOrError { get; }

    /// <summary>
    ///   Only warnings and errors can be acknowledged
    /// </summary>
    public bool IsAcknowledged { get; private set; }

    public bool NeedsAttention => IsWarningOrError && !IsAcknowledged;

    /// <summary>
    ///   Main address if it is safe to open, otherwise null
    /// </summary>
    public string? MainLink { get; }

    /// <summary>
    ///   Referrer address if it is safe to open, otherwise null
    /// </summary>
    public string? ReferrerLink { get; }

    public bool HasAddresses(string? mainUrl, string? referrerUrl)
    {
        return Event.MainUrl == mainUrl && Event.ReferrerUrl == referrerUrl;
    }

    public void MarkAcknowledged()
    {
        if (IsWarningOrError)
            IsAcknowledged = true;
    }

    /// <summary>
    ///   The events don't have an ID, so this compares everything that doesn't change afterward
    /// </summary>
    public bool IsSameEvent(RemoteScanEventItem other)
    {
        return Event.CreatedAt == other.Event.CreatedAt && Event.EventType == other.Event.EventType &&
            HasAddresses(other.Event.MainUrl, other.Event.ReferrerUrl) && Event.Detail == other.Event.Detail &&
            Event.Attempt == other.Event.Attempt;
    }

    /// <summary>
    ///   The addresses come from web pages, so for example "javascript:" ones must not be made into links
    /// </summary>
    private static string? GetWebLink(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                ? uri.AbsoluteUri
                : null;
    }
}
