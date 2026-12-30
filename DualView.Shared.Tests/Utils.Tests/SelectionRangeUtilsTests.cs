using DualView.Shared.Utils;

namespace DualView.Shared.Tests.Utils.Tests;

public class SelectionRangeUtilsTests
{
    [Theory]
    [InlineData(5, new[] { 2 }, 3, 5)]
    [InlineData(5, new[] { 0, 2, 4 }, 5, 5)]
    [InlineData(5, new int[0], 0, 5)]
    [InlineData(5, new[] { 8 }, 0, 5)]
    [InlineData(0, new[] { 8 }, 0, 0)]
    public void SelectionRangeUtils_BackwardsRange_Works(int clicked, int[] selected, int first, int last)
    {
        Assert.Equal((first, last), SelectionRangeUtils.GetBackwardsRange(10, clicked, selected.Contains));
    }

    [Theory]
    [InlineData(5, new[] { 2 }, 3, 5)]
    [InlineData(5, new[] { 2, 8 }, 3, 5)]
    [InlineData(5, new int[0], 0, 5)]
    [InlineData(5, new[] { 8, 9 }, 5, 8)]
    [InlineData(0, new[] { 9 }, 0, 9)]
    public void SelectionRangeUtils_BidirectionalRange_Works(int clicked, int[] selected, int first, int last)
    {
        Assert.Equal((first, last), SelectionRangeUtils.GetBidirectionalRange(10, clicked, selected.Contains));
    }
}
