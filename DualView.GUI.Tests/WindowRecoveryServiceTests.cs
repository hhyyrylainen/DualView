using Backend.Services;
using DualView.GUI.Services;
using DualView.GUI.ViewModels;
using DualView.Shared.Models.DTO;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace DualView.GUI.Tests;

public sealed class WindowRecoveryServiceTests : IDisposable
{
    private readonly string dataFolder = Directory.CreateTempSubdirectory("dualview-recovery-test").FullName;
    private readonly IClientDatabaseService database = Substitute.For<IClientDatabaseService>();

    [Fact]
    public async Task RecoverWindows_ReopensAutoTaggingForCollection()
    {
        database.GetCollectionAsync(12).Returns(new CollectionDTO("Test Collection") { Id = 12, });

        var viewModel = await RecoverAutoTaggingAsync("""[{"Kind":3,"CollectionId":12}]""");

        Assert.NotNull(viewModel);
        Assert.Equal(12, viewModel.TargetCollectionId);
        Assert.Null(viewModel.TargetMediaId);
        Assert.True(viewModel.IsCollectionMode);
    }

    [Fact]
    public async Task RecoverWindows_ReopensAutoTaggingForSingleImage()
    {
        database.GetMediaFileAsync(34).Returns(new MediaFileDTO("img.png", "h1") { Id = 34, });

        var viewModel = await RecoverAutoTaggingAsync("""[{"Kind":3,"MediaId":34}]""");

        Assert.NotNull(viewModel);
        Assert.Equal(34, viewModel.TargetMediaId);
        Assert.Null(viewModel.TargetCollectionId);
        Assert.True(viewModel.IsSingleImageMode);
    }

    [Theory]
    [InlineData("""[{"Kind":3,"CollectionId":12}]""")]
    [InlineData("""[{"Kind":3,"MediaId":34}]""")]
    public async Task RecoverWindows_SkipsAutoTaggingWhenTargetNoLongerExists(string savedState)
    {
        database.GetCollectionAsync(Arg.Any<long>()).Returns((CollectionDTO?)null);
        database.GetMediaFileAsync(Arg.Any<long>()).Returns((MediaFileDTO?)null);

        Assert.Null(await RecoverAutoTaggingAsync(savedState));
    }

    public void Dispose()
    {
        Directory.Delete(dataFolder, true);
    }

    private async Task<AutoTaggingWindowViewModel?> RecoverAutoTaggingAsync(string savedState)
    {
        await File.WriteAllTextAsync(Path.Combine(dataFolder, "open-windows.json"), savedState);

        var dataFolderService = Substitute.For<IDataFolderService>();
        dataFolderService.GetDataFolderPath().Returns(dataFolder);

        AutoTaggingWindowViewModel? opened = null;
        var windowService = Substitute.For<IWindowService>();
        windowService.When(service => service.ShowWindow(Arg.Any<Action<AutoTaggingWindowViewModel>?>()))
            .Do(call =>
            {
                opened = new AutoTaggingWindowViewModel(Substitute.For<ILogger<AutoTaggingWindowViewModel>>(),
                    database, Substitute.For<IBackendAPI>(), windowService, Substitute.For<ISignalRService>(),
                    Substitute.For<IServiceProvider>());
                call.Arg<Action<AutoTaggingWindowViewModel>?>()?.Invoke(opened);
            });

        using var recovery = new WindowRecoveryService(dataFolderService, database,
            Substitute.For<IServiceProvider>(), Substitute.For<ILogger<WindowRecoveryService>>(),
            Substitute.For<IBackgroundJobs>());
        await recovery.RecoverWindowsAsync(windowService);
        return opened;
    }
}
