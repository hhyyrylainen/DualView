namespace DualView.Shared.Requests;

/// <summary>
///   Request to submit an image to AIRunManager for automatic tagging.
/// </summary>
public class AutoTagSubmitRequest
{
    public long MediaId { get; set; }

    /// <summary>
    ///   Optional prompt override for this request. When null or empty, the default prompt from settings is used.
    /// </summary>
    public string? CustomPrompt { get; set; }

    /// <summary>
    ///   Existing tag names on the image to pass to the external service so it suggests additional tags.
    /// </summary>
    public List<string>? ExistingTags { get; set; }
}
