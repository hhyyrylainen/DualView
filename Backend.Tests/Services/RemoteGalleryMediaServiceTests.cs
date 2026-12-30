using Backend.Models;
using Backend.Services;
using DualView.Shared.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Backend.Tests.Services;

public sealed class RemoteGalleryMediaServiceTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("dualview-remote-media-").FullName;

    [Fact]
    public async Task SimultaneousRequests_DownloadFileOnce()
    {
        var item = new FoundMedia("https://example.com/image.png") { Id = 5 };
        var database = Substitute.For<IDatabaseService>();
        database.GetFoundMediaAsync(5).Returns(Task.FromResult<FoundMedia?>(item));
        database.GetAppSettingsAsync().Returns(Task.FromResult(new DualViewSettings
        {
            UseCurlForRemoteDownloads = true,
        }));

        var downloads = 0;
        var curl = Substitute.For<ICurlDownloadService>();
        curl.DownloadAsync(null!, null!, null, null!, CancellationToken.None).ReturnsForAnyArgs(async _ =>
        {
            Interlocked.Increment(ref downloads);
            await Task.Delay(50);
            var path = Path.Join(folder, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(path, new byte[1000]);
            return path;
        });

        var dataFolder = Substitute.For<IDataFolderService>();
        dataFolder.GetDataFolderPath().Returns(folder);
        await using var provider = new ServiceCollection()
            .AddSingleton(database)
            .AddSingleton(Substitute.For<IMediaProcessingService>())
            .BuildServiceProvider();
        var service = new RemoteGalleryMediaService(Substitute.For<ILogger<RemoteGalleryMediaService>>(),
            provider.GetRequiredService<IServiceScopeFactory>(), dataFolder, curl);

        var paths = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => Task.Run(() => service.GetFullMediaAsync(5, CancellationToken.None))));

        Assert.Equal(1, downloads);
        Assert.Single(paths.Distinct());
        Assert.Equal(1000, new FileInfo(paths[0]).Length);
    }

    public void Dispose()
    {
        Directory.Delete(folder, true);
    }
}
