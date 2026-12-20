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
    public void PairedMode_SplitsSequenceOfFiveIntoPairsAndLeftover()
    {
        var scores = CreateSequenceScores();

        var order = VisualSimilarityOrdering.BuildOrder(scores, VisualSimilaritySortMode.Paired);

        AssertIsPermutation(order);

        // Two pairs of the sequence are placed first and the fifth one ends up elsewhere
        Assert.All(order.Take(4), index => Assert.Contains(index, Sequence));
        Assert.DoesNotContain(order[4], Sequence);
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
