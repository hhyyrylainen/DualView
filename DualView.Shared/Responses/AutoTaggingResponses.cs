using DualView.Shared.Models.DTO;

namespace DualView.Shared.Responses;

/// <summary>
///   Returned when an automatic tagging job is accepted by AIRunManager.
/// </summary>
public class AutoTagJobSubmissionResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

/// <summary>
///   Returned when polling an automatic tagging job's status and parsed tag results.
/// </summary>
public class AutoTagJobStatusResponse
{
    public string JobId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public bool IsFailed { get; set; }
    public string? RawResult { get; set; }
    public string? ErrorMessage { get; set; }
    public float? ProcessingTimeSeconds { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    ///   Tags successfully parsed from the AI model output using DualView's tag database.
    /// </summary>
    public List<AppliedTagDTO> ParsedTags { get; set; } = new();

    /// <summary>
    ///   Raw tag tokens returned by the AI model that could not be parsed.
    /// </summary>
    public List<string> UnparseableTags { get; set; } = new();
}
