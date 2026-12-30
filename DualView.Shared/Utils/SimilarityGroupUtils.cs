using DualView.Shared.Models.DTO;

namespace DualView.Shared.Utils;

/// <summary>
///   Marker shown next to an item in an import section that has been sorted by visual similarity
/// </summary>
/// <param name="IsGroupEnd">True when a separator should be shown after the item</param>
/// <param name="GroupInfo">Description of the group the item is in</param>
public readonly record struct SimilarityGroupMarker(bool IsGroupEnd, string GroupInfo);

public static class SimilarityGroupUtils
{
    /// <summary>
    ///   Finds the items after which a similarity group ends. This is based on the current item order so the markers
    ///   stay correct even if items are moved after sorting.
    /// </summary>
    /// <param name="groups">Groups the sorting created</param>
    /// <param name="mediaIds">Media in their current order</param>
    /// <returns>A marker for each media in the same order</returns>
    public static List<SimilarityGroupMarker> GetMarkers(VisualSimilarityGroupsDTO groups,
        IReadOnlyList<long> mediaIds)
    {
        var groupOfMedia = new Dictionary<long, int>();
        for (var groupIndex = 0; groupIndex < groups.Groups.Count; ++groupIndex)
        {
            foreach (var mediaId in groups.Groups[groupIndex].MediaIds)
                groupOfMedia[mediaId] = groupIndex;
        }

        var result = new List<SimilarityGroupMarker>(mediaIds.Count);

        for (var index = 0; index < mediaIds.Count; ++index)
        {
            var group = groupOfMedia.GetValueOrDefault(mediaIds[index], -1);

            // Items not part of any group (for example added after sorting) are separated from everything
            var isLast = index == mediaIds.Count - 1;
            var groupEnds = !isLast &&
                (group < 0 || group != groupOfMedia.GetValueOrDefault(mediaIds[index + 1], -1));

            result.Add(new SimilarityGroupMarker(groupEnds,
                group >= 0 ? FormatGroupInfo(groups, group) : "Not part of any similarity group"));
        }

        return result;
    }

    public static string FormatSummary(VisualSimilarityGroupsDTO groups)
    {
        var sizes = groups.Groups
            .GroupBy(g => g.MediaIds.Count)
            .OrderByDescending(g => g.Key)
            .Select(g => $"{g.Key}×{g.Count()}");

        return $"Similarity groups ({groups.Mode}): {groups.Groups.Count} groups, sizes {string.Join(", ", sizes)}, " +
            $"median score {groups.MedianScore:0.#####}";
    }

    public static string FormatGroupInfo(VisualSimilarityGroupsDTO groups, int groupIndex)
    {
        var group = groups.Groups[groupIndex];
        var lines = new List<string>
        {
            $"Group {groupIndex + 1} of {groups.Groups.Count}: {group.MediaIds.Count} image(s)",
        };

        if (group.BiggestLinkScore != null)
            lines.Add($"Biggest link score: {group.BiggestLinkScore:0.#####}");

        if (group.RejectedCandidateScore != null)
        {
            lines.Add(group.MediaIds.Count == 1
                ? $"Ungrouped, closest other ungrouped image: {group.RejectedCandidateScore:0.#####} > " +
                $"group start threshold {group.RejectedCandidateThreshold:0.#####}"
                : $"Stopped by next candidate: {group.RejectedCandidateScore:0.#####} > threshold " +
                $"{group.RejectedCandidateThreshold:0.#####}");
        }

        lines.Add($"Median score: {groups.MedianScore:0.#####}");
        return string.Join(Environment.NewLine, lines);
    }
}
