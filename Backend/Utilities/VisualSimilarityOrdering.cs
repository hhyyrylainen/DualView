using DualView.Shared.Models.Enums;

namespace Backend.Utilities;

/// <summary>
///   Creates an order for items based on their pairwise visual difference scores (lower score is more similar)
/// </summary>
public static class VisualSimilarityOrdering
{
    /// <summary>
    ///   Fraction of the median pairwise score that an item always qualifies to join a group with
    /// </summary>
    public const double MedianGroupThresholdFraction = 0.5;

    /// <summary>
    ///   How much bigger than the biggest link already in a group a new link can be for an item to join the group.
    ///   This allows groups in sections where everything is quite similar to still form based on their own scale.
    /// </summary>
    public const double GroupLinkGrowthFactor = 1.25;

    /// <summary>
    ///   Fraction of the median pairwise score that a pair needs to be under to start a new group. Items that can't
    ///   start a group with anything are left as ungrouped single items.
    /// </summary>
    public const double GroupSeedThresholdFraction = 0.5;

    /// <summary>
    ///   Builds the order of item indices
    /// </summary>
    /// <param name="scores">Symmetric matrix of difference scores between items</param>
    /// <param name="mode">How to arrange the items</param>
    /// <returns>The item indices in their new order</returns>
    public static List<int> BuildOrder(double[,] scores, VisualSimilaritySortMode mode)
    {
        return BuildGroups(scores, mode).SelectMany(group => group.Items).ToList();
    }

    /// <summary>
    ///   Builds the groups of item indices. Concatenating the groups gives the same result as
    ///   <see cref="BuildOrder"/>.
    /// </summary>
    /// <param name="scores">Symmetric matrix of difference scores between items</param>
    /// <param name="mode">How to arrange the items</param>
    /// <returns>The groups in their sorted order</returns>
    public static List<SimilarityGroup> BuildGroups(double[,] scores, VisualSimilaritySortMode mode)
    {
        if (scores.GetLength(0) != scores.GetLength(1))
            throw new ArgumentException("Score matrix must be square", nameof(scores));

        return mode switch
        {
            VisualSimilaritySortMode.Paired => BuildPairedGroups(scores),
            VisualSimilaritySortMode.Grouped => BuildGroupedGroups(scores),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown visual similarity sort mode"),
        };
    }

    public static double CalculateMedianScore(double[,] scores)
    {
        var count = scores.GetLength(0);
        var allScores = new List<double>(count * (count - 1) / 2);
        for (var first = 0; first < count; ++first)
        {
            for (var second = first + 1; second < count; ++second)
                allScores.Add(scores[first, second]);
        }

        if (allScores.Count == 0)
            return 0;

        allScores.Sort();
        var middle = allScores.Count / 2;
        return allScores.Count % 2 == 1 ? allScores[middle] : (allScores[middle - 1] + allScores[middle]) / 2;
    }

    private static List<SimilarityGroup> BuildPairedGroups(double[,] scores)
    {
        var count = scores.GetLength(0);
        var remaining = new HashSet<int>(Enumerable.Range(0, count));
        var groups = new List<SimilarityGroup>(count / 2 + 1);

        while (remaining.Count >= 2)
        {
            var (bestFirst, bestSecond, bestScore) = FindMostSimilarPair(scores, remaining);

            groups.Add(new SimilarityGroup([bestFirst, bestSecond], bestScore, null, null));
            remaining.Remove(bestFirst);
            remaining.Remove(bestSecond);
        }

        if (remaining.Count == 1)
            groups.Add(new SimilarityGroup([remaining.Single()], null, null, null));

        return groups;
    }

    /// <summary>
    ///   Starts each group from the most similar remaining pair and then keeps adding the remaining item that is most
    ///   similar to any group member for as long as that item is similar enough. Each added item is inserted at the
    ///   position in the group sequence that disturbs the sequence the least, so a series of images stays in order.
    ///   Once even the most similar remaining pair is not similar enough, the rest are placed as single item groups in
    ///   their original order.
    /// </summary>
    private static List<SimilarityGroup> BuildGroupedGroups(double[,] scores)
    {
        var count = scores.GetLength(0);
        var remaining = new HashSet<int>(Enumerable.Range(0, count));
        var groups = new List<SimilarityGroup>();
        var medianScore = CalculateMedianScore(scores);
        var seedThreshold = medianScore * GroupSeedThresholdFraction;

        while (remaining.Count >= 2)
        {
            var (first, second, seedScore) = FindMostSimilarPair(scores, remaining);

            // As this is the most similar remaining pair, no other remaining pair can start a group either
            if (seedScore > seedThreshold)
                break;

            remaining.Remove(first);
            remaining.Remove(second);

            var group = new List<int> { first, second };
            var biggestLink = seedScore;
            double? rejectedScore = null;
            double? rejectedThreshold = null;

            while (remaining.Count > 0)
            {
                var bestCandidate = -1;
                var bestCandidateScore = double.PositiveInfinity;

                foreach (var candidate in remaining.OrderBy(i => i))
                {
                    foreach (var member in group)
                    {
                        var score = scores[candidate, member];
                        if (score < bestCandidateScore)
                        {
                            bestCandidate = candidate;
                            bestCandidateScore = score;
                        }
                    }
                }

                var threshold = Math.Min(medianScore,
                    Math.Max(medianScore * MedianGroupThresholdFraction, biggestLink * GroupLinkGrowthFactor));

                if (bestCandidate < 0 || bestCandidateScore > threshold)
                {
                    if (bestCandidate >= 0)
                    {
                        rejectedScore = bestCandidateScore;
                        rejectedThreshold = threshold;
                    }

                    break;
                }

                InsertIntoSequence(scores, group, bestCandidate);
                remaining.Remove(bestCandidate);
                biggestLink = Math.Max(biggestLink, bestCandidateScore);
            }

            groups.Add(new SimilarityGroup(group, biggestLink, rejectedScore, rejectedThreshold));
        }

        foreach (var single in remaining.OrderBy(i => i))
        {
            // Report the closest other ungrouped item to show why this didn't form a group
            var closestScore = remaining
                .Where(other => other != single)
                .Select(other => (double?)scores[single, other])
                .Min();

            groups.Add(new SimilarityGroup([single], null, closestScore,
                closestScore != null ? seedThreshold : null));
        }

        return groups;
    }

    private static (int First, int Second, double Score) FindMostSimilarPair(double[,] scores,
        HashSet<int> remaining)
    {
        var bestFirst = -1;
        var bestSecond = -1;
        var bestScore = double.PositiveInfinity;
        foreach (var first in remaining)
        {
            foreach (var second in remaining)
            {
                if (first >= second)
                    continue;

                var score = scores[first, second];
                if (score < bestScore || (score.Equals(bestScore) && (first < bestFirst || bestFirst < 0)))
                {
                    bestFirst = first;
                    bestSecond = second;
                    bestScore = score;
                }
            }
        }

        return (bestFirst, bestSecond, bestScore);
    }

    /// <summary>
    ///   Inserts an item at the position in the sequence that adds the least total difference between neighbours
    /// </summary>
    private static void InsertIntoSequence(double[,] scores, List<int> sequence, int item)
    {
        // Start by inserting at the front
        var bestPosition = 0;
        var bestCost = scores[item, sequence[0]];

        var endCost = scores[sequence[^1], item];
        if (endCost < bestCost)
        {
            bestPosition = sequence.Count;
            bestCost = endCost;
        }

        for (var position = 1; position < sequence.Count; ++position)
        {
            var previous = sequence[position - 1];
            var next = sequence[position];
            var cost = scores[previous, item] + scores[item, next] - scores[previous, next];
            if (cost < bestCost)
            {
                bestPosition = position;
                bestCost = cost;
            }
        }

        sequence.Insert(bestPosition, item);
    }

    /// <summary>
    ///   A group of similar items
    /// </summary>
    /// <param name="Items">Item indices in their sorted order</param>
    /// <param name="BiggestLinkScore">Biggest score an item joined the group with, null for single item groups</param>
    /// <param name="RejectedCandidateScore">Score of the best candidate that was not similar enough to join</param>
    /// <param name="RejectedCandidateThreshold">The threshold the rejected candidate exceeded</param>
    public sealed record SimilarityGroup(List<int> Items, double? BiggestLinkScore, double? RejectedCandidateScore,
        double? RejectedCandidateThreshold);
}
