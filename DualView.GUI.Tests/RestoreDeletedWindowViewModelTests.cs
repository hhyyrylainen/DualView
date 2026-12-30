using DualView.GUI.Services;
using DualView.GUI.ViewModels;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DualView.GUI.Tests;

public class RestoreDeletedWindowViewModelTests
{
    [Fact]
    public void Tabs_LoadTheirOwnItems()
    {
        var database = Substitute.For<IClientDatabaseService>();
        using var viewModel = new RestoreDeletedWindowViewModel(
            Substitute.For<ILogger<RestoreDeletedWindowViewModel>>(), database, Substitute.For<IBackendAPI>(),
            Substitute.For<IWindowService>(), Substitute.For<IBackendStatusService>(),
            Substitute.For<IServiceProvider>());

        // The tabs are in the order: folders, collections, media
        AssertLoaded(1, 0, 0);
        viewModel.TabIndex = 1;
        AssertLoaded(1, 1, 0);
        viewModel.TabIndex = 2;
        AssertLoaded(1, 1, 1);
        return;

        void AssertLoaded(int folders, int collections, int media)
        {
            database.Received(folders).GetDeletedMediaFoldersAsync(Arg.Any<int>());
            database.Received(collections).GetDeletedCollectionsAsync(Arg.Any<int>());
            database.Received(media).GetDeletedMediaAsync(Arg.Any<int>(), Arg.Any<int>());
        }
    }
}
