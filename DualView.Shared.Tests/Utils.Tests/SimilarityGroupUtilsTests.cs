using System.Globalization;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Utils;

namespace DualView.Shared.Tests.Utils.Tests;

public class SimilarityGroupUtilsTests
{
    private readonly VisualSimilarityGroupsDTO groups = new()
    {
        Mode = VisualSimilaritySortMode.Grouped,
        MedianScore = 0.5,
        Groups =
        [
            new VisualSimilarityGroupDTO
            {
                MediaIds = [1, 2, 3],
                BiggestLinkScore = 0.1,
                RejectedCandidateScore = 0.3,
                RejectedCandidateThreshold = 0.2,
            },
            new VisualSimilarityGroupDTO
            {
                MediaIds = [4],
                RejectedCandidateScore = 0.4,
                RejectedCandidateThreshold = 0.25,
            },
            new VisualSimilarityGroupDTO { MediaIds = [5] },
        ],
    };

    public SimilarityGroupUtilsTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    [Theory]
    [InlineData(new long[] { 1, 2, 3, 4, 5 }, new[] { false, false, true, true, false })]
    [InlineData(new long[] { 1, 4, 2, 3 }, new[] { true, true, false, false })]
    [InlineData(new long[] { 1, 90, 91, 2 }, new[] { true, true, true, false })]
    [InlineData(new long[0], new bool[0])]
    public void SimilarityGroupUtils_Markers_FollowCurrentOrder(long[] order, bool[] expected)
    {
        Assert.Equal(expected, SimilarityGroupUtils.GetMarkers(groups, order).Select(m => m.IsGroupEnd));
    }

    [Fact]
    public void SimilarityGroupUtils_Markers_DescribeUnknownMedia()
    {
        var marker = Assert.Single(SimilarityGroupUtils.GetMarkers(groups, [90]));
        Assert.Equal("Not part of any similarity group", marker.GroupInfo);
    }

    [Fact]
    public void SimilarityGroupUtils_Summary_ListsSizes()
    {
        Assert.Equal("Similarity groups (Grouped): 3 groups, sizes 3×1, 1×2, median score 0.5",
            SimilarityGroupUtils.FormatSummary(groups));
    }

    [Fact]
    public void SimilarityGroupUtils_GroupInfo_HasScores()
    {
        Assert.Equal(string.Join(Environment.NewLine, "Group 1 of 3: 3 image(s)", "Biggest link score: 0.1",
                "Stopped by next candidate: 0.3 > threshold 0.2", "Median score: 0.5"),
            SimilarityGroupUtils.FormatGroupInfo(groups, 0));

        Assert.Contains("Ungrouped, closest other ungrouped image: 0.4 > group start threshold 0.25",
            SimilarityGroupUtils.FormatGroupInfo(groups, 1));
    }
}
