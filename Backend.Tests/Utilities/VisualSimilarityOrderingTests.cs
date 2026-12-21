using Backend.Utilities;
using DualView.Shared.Models.Enums;

namespace Backend.Tests.Utilities;

public class VisualSimilarityOrderingTests
{
    // Indices 0, 3, 5, 7 and 9 form a sequence of five similar images (in that sequence order), scattered among
    // unrelated images
    private static readonly int[] Sequence = [0, 3, 5, 7, 9];

    private const int ImageCount = 12;

    [Fact]
    public void GroupedMode_KeepsSequenceOfFiveSimilarImagesTogether()
    {
        var scores = CreateSequenceScores();

        var order = VisualSimilarityOrdering.BuildOrder(scores, VisualSimilaritySortMode.Grouped);

        AssertIsPermutation(order);

        var positions = Sequence.Select(i => order.IndexOf(i)).ToList();
        Assert.Equal(Sequence.Length - 1, positions.Max() - positions.Min());

        // The sequence should also be kept in its visual order (direction doesn't matter)
        var groupInOrder = order.Skip(positions.Min()).Take(Sequence.Length).ToList();
        if (groupInOrder[0] != Sequence[0])
            groupInOrder.Reverse();

        Assert.Equal(Sequence, groupInOrder);
    }

    [Fact]
    public void GroupedMode_DoesNotGroupUnrelatedImages()
    {
        var scores = CreateSequenceScores();

        var order = VisualSimilarityOrdering.BuildOrder(scores, VisualSimilaritySortMode.Grouped);

        // The most similar group is placed first and nothing unrelated gets added into it
        Assert.Equal(Sequence.OrderBy(i => i), order.Take(Sequence.Length).OrderBy(i => i));
    }

    [Fact]
    public void GroupedMode_LeavesUnrelatedImagesUngroupedInOriginalOrder()
    {
        var scores = CreateSequenceScores();

        var groups = VisualSimilarityOrdering.BuildGroups(scores, VisualSimilaritySortMode.Grouped);

        Assert.Equal(1 + ImageCount - Sequence.Length, groups.Count);
        Assert.All(groups.Skip(1), group => Assert.Single(group.Items));

        var unrelated = Enumerable.Range(0, ImageCount).Where(i => !Sequence.Contains(i)).ToList();
        Assert.Equal(unrelated, groups.Skip(1).Select(group => group.Items[0]));
        Assert.All(groups.Skip(1), group => Assert.True(group.RejectedCandidateScore > group.RejectedCandidateThreshold));
    }

    [Fact]
    public void PairedMode_SplitsSequenceOfFiveIntoPairsAndLeftover()
    {
        var scores = CreateSequenceScores();

        var order = VisualSimilarityOrdering.BuildOrder(scores, VisualSimilaritySortMode.Paired);

        AssertIsPermutation(order);

        // Two pairs of the sequence are placed first and the fifth one ends up elsewhere
        Assert.All(order.Take(4), index => Assert.Contains(index, Sequence));
        Assert.DoesNotContain(order[4], Sequence);
    }

    [Fact]
    public void GroupedMode_ReportsSequenceAsFirstGroupWithRejectedCandidate()
    {
        var scores = CreateSequenceScores();

        var groups = VisualSimilarityOrdering.BuildGroups(scores, VisualSimilaritySortMode.Grouped);

        Assert.Equal(Sequence.OrderBy(i => i), groups[0].Items.OrderBy(i => i));
        Assert.NotNull(groups[0].BiggestLinkScore);
        Assert.NotNull(groups[0].RejectedCandidateScore);
        Assert.True(groups[0].RejectedCandidateScore > groups[0].RejectedCandidateThreshold);
    }

    [Theory]
    [InlineData(VisualSimilaritySortMode.Paired)]
    [InlineData(VisualSimilaritySortMode.Grouped)]
    public void BuildGroups_ConcatenatedMatchesOrder(VisualSimilaritySortMode mode)
    {
        var scores = CreateSequenceScores();

        var groups = VisualSimilarityOrdering.BuildGroups(scores, mode);

        Assert.Equal(VisualSimilarityOrdering.BuildOrder(scores, mode), groups.SelectMany(g => g.Items));
        Assert.All(groups, group => Assert.NotEmpty(group.Items));
        if (mode == VisualSimilaritySortMode.Paired)
            Assert.All(groups, group => Assert.InRange(group.Items.Count, 1, 2));
    }

    [Theory]
    [InlineData(VisualSimilaritySortMode.Paired)]
    [InlineData(VisualSimilaritySortMode.Grouped)]
    public void BuildOrder_HandlesTinyInputs(VisualSimilaritySortMode mode)
    {
        Assert.Empty(VisualSimilarityOrdering.BuildOrder(new double[0, 0], mode));
        Assert.Equal([0], VisualSimilarityOrdering.BuildOrder(new double[1, 1], mode));
        Assert.Equal([0, 1], VisualSimilarityOrdering.BuildOrder(new double[2, 2], mode));
    }

    private static double[,] CreateSequenceScores()
    {
        var scores = new double[ImageCount, ImageCount];

        for (var first = 0; first < ImageCount; ++first)
        {
            for (var second = first + 1; second < ImageCount; ++second)
            {
                // Unrelated images are clearly different from each other, with slight variation to avoid ties
                var score = 0.5 + (first * ImageCount + second) * 0.001;

                var firstSequenceIndex = Array.IndexOf(Sequence, first);
                var secondSequenceIndex = Array.IndexOf(Sequence, second);
                if (firstSequenceIndex >= 0 && secondSequenceIndex >= 0)
                {
                    // Images further apart in the sequence are less similar
                    var distance = Math.Abs(firstSequenceIndex - secondSequenceIndex);
                    score = 0.02 * distance + firstSequenceIndex * 0.001;
                }

                scores[first, second] = score;
                scores[second, first] = score;
            }
        }

        return scores;
    }

    private static void AssertIsPermutation(List<int> order)
    {
        Assert.Equal(Enumerable.Range(0, ImageCount), order.OrderBy(i => i));
    }
}
