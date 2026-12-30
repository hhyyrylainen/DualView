using DualView.GUI.ViewModels;

namespace DualView.GUI.Tests;

public class MediaCollectionWindowViewModelTests
{
    [Fact]
    public void SearchResults_CannotBeReordered()
    {
        using var viewModel = new MediaCollectionWindowViewModel();
        Assert.True(viewModel.CanReorderItems);

        viewModel.SearchText = "cat";
        Assert.False(viewModel.CanReorderItems);

        viewModel.SearchText = string.Empty;
        Assert.True(viewModel.CanReorderItems);
    }
}
