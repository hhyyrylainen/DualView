using System.Collections.ObjectModel;
using DualView.Shared.Utils;

namespace DualView.Shared.Tests.Utils.Tests;

public class ListOrderUtilsTests
{
    [Theory]
    [InlineData("1,2,3,4,5", "1", 3, "2,3,1,4,5")]
    [InlineData("1,2,3,4,5", "5", 0, "5,1,2,3,4")]
    [InlineData("1,2,3,4,5", "1", 5, "2,3,4,5,1")]
    [InlineData("1,2,3,4,5", "1,3,5", 1, "1,3,5,2,4")]
    [InlineData("1,2,3,4,5", "4,2", 3, "1,3,2,4,5")]
    [InlineData("1,2,3,4,5", "2", 100, "1,3,4,5,2")]
    [InlineData("1,2,3,4,5", "2", -1, "2,1,3,4,5")]
    [InlineData("1,2,3,4,5", "1,2,3,4,5", 2, "1,2,3,4,5")]
    [InlineData("1,2,3,4,5", "", 2, "1,2,3,4,5")]
    public void ListOrderUtils_MoveItems_Works(string items, string moved, int index, string expected)
    {
        var movedItems = Parse(moved);
        Assert.Equal(Parse(expected), ListOrderUtils.MoveItems(Parse(items), movedItems.Contains, index));
    }

    [Theory]
    [InlineData("1,2,3,4,5", "", "5,4,3,2,1")]
    [InlineData("1,2,3,4,5", "1,2,3,4,5", "5,4,3,2,1")]
    [InlineData("1,2,3,4,5", "1,3,4", "4,2,3,1,5")]
    [InlineData("1,2,3,4,5", "3", "1,2,3,4,5")]
    [InlineData("", "", "")]
    public void ListOrderUtils_ReverseItems_Works(string items, string selected, string expected)
    {
        var selectedItems = Parse(selected);
        Assert.Equal(Parse(expected), ListOrderUtils.ReverseItems(Parse(items), selectedItems.Contains));
    }

    [Fact]
    public void ListOrderUtils_ApplyOrder_OnlyMovesItems()
    {
        var collection = new ObservableCollection<int>([1, 2, 3, 4]);
        var onlyMoves = true;
        collection.CollectionChanged += (_, e) =>
            onlyMoves &= e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move;

        ListOrderUtils.ApplyOrder(collection, [4, 2, 1, 3]);

        Assert.Equal([4, 2, 1, 3], collection);
        Assert.True(onlyMoves);
    }

    [Fact]
    public void ListOrderUtils_ApplyOrder_WorksWhenItemsHaveChanged()
    {
        // 2 has been removed and 5 added after the order was calculated
        var collection = new ObservableCollection<int>([1, 3, 5, 4]);
        ListOrderUtils.ApplyOrder(collection, [4, 2, 3, 1]);
        Assert.Equal([4, 3, 1, 5], collection);
    }

    private static List<int> Parse(string text)
    {
        return text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
    }
}
