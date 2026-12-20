namespace DualView.Shared.Requests;

/// <summary>
///   Acknowledges all remote scan events that have the given main and referrer URLs
/// </summary>
public class AcknowledgeRemoteScanEventsRequest
{
    public string? MainUrl { get; set; }
    public string? ReferrerUrl { get; set; }
}
