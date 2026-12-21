using DualView.Shared.Models.Enums;

namespace DualView.Shared.Models.DTO;

/// <summary>
///   The groups the last visual similarity sort of an import section created, in sorted order
/// </summary>
public class VisualSimilarityGroupsDTO
{
    public VisualSimilaritySortMode Mode { get; set; }

    /// <summary>
    ///   Median of all pairwise difference scores, the grouped mode thresholds are based on this
    /// </summary>
    public double MedianScore { get; set; }

    public List<VisualSimilarityGroupDTO> Groups { get; set; } = new();
}

public class VisualSimilarityGroupDTO
{
    public List<long> MediaIds { get; set; } = new();

    /// <summary>
    ///   The biggest difference score between an item and the group it was added to (null for single item groups)
    /// </summary>
    public double? BiggestLinkScore { get; set; }

    /// <summary>
    ///   Score of the best remaining candidate that was not similar enough to join this group (grouped mode only)
    /// </summary>
    public double? RejectedCandidateScore { get; set; }

    /// <summary>
    ///   The threshold the rejected candidate was compared against
    /// </summary>
    public double? RejectedCandidateThreshold { get; set; }
}
