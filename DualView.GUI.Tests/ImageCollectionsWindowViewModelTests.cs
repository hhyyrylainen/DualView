using DualView.GUI.Services;
using DualView.GUI.ViewModels;
using DualView.Shared.Models.DTO;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DualView.GUI.Tests;

public class ImageCollectionsWindowViewModelTests
{
    [Fact]
    public async Task InitializeAsync_LoadsCollectionsAndDoubleClickOpensCollectionWindow()
    {
        var database = Substitute.For<IClientDatabaseService>();
        var windowService = Substitute.For<IWindowService>();
        var signalR = Substitute.For<ISignalRService>();

        database.GetCollectionsContainingMediaAsync(42).Returns([
            new CollectionDTO("Alpha") { Id = 10, },
            new CollectionDTO("Beta") { Id = 20, },
        ]);

        using var viewModel = new ImageCollectionsWindowViewModel(
            Substitute.For<ILogger<ImageCollectionsWindowViewModel>>(), database, windowService, signalR,
            Substitute.For<IServiceProvider>());

        await viewModel.InitializeAsync(42, "photo.png");

        Assert.Equal(42, viewModel.MediaId);
        Assert.Equal("DualView - Collections for photo.png", viewModel.Title);
        Assert.Equal("Collections containing photo.png", viewModel.HeaderText);
        Assert.False(viewModel.IsLoading);
        Assert.False(viewModel.IsEmpty);
        Assert.Equal(["Alpha", "Beta",], viewModel.Collections.Select(c => c.Name).ToList());

        Assert.True(viewModel.Collections[1].OnDoubleClick());

        windowService.Received(1).ShowWindow(Arg.Any<Action<MediaCollectionWindowViewModel>?>());
    }

    [Fact]
    public async Task InitializeAsync_ShowsEmptyStateWhenImageIsNotInAnyCollection()
    {
        var database = Substitute.For<IClientDatabaseService>();
        var windowService = Substitute.For<IWindowService>();
        var signalR = Substitute.For<ISignalRService>();

        database.GetCollectionsContainingMediaAsync(77).Returns(new List<CollectionDTO>());

        using var viewModel = new ImageCollectionsWindowViewModel(
            Substitute.For<ILogger<ImageCollectionsWindowViewModel>>(), database, windowService, signalR,
            Substitute.For<IServiceProvider>());

        await viewModel.InitializeAsync(77);

        Assert.Empty(viewModel.Collections);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.IsEmpty);
        Assert.Contains("not in any collection", viewModel.StatusMessage);
    }

    [Fact]
    public void ImageViewer_FindCollectionsThisIsIn_ShowsNoticeWithoutServerMedia()
    {
        var windowService = Substitute.For<IWindowService>();
        using var viewer = new ImageViewerWindowViewModel(
            Substitute.For<ILogger<ImageViewerWindowViewModel>>(), windowService,
            Substitute.For<IBackendStatusService>(), Substitute.For<IClientDatabaseService>(),
            Substitute.For<ISignalRService>(), Substitute.For<IBackendAPI>());

        viewer.FindCollectionsThisIsIn();

        windowService.Received(1).ShowNoticeWindow(Arg.Any<string>(), Arg.Any<string?>());
        windowService.DidNotReceive().ShowWindow(Arg.Any<Action<ImageCollectionsWindowViewModel>?>());
    }
}
