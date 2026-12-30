using DualView.Shared.Models.DTO;

namespace DualView.Client.Tests.Fixtures;

/// <summary>
///   Creates data on a test server. Tests that change things should create their own data with this instead of changing
///   the data of <see cref="SharedServer"/>.
/// </summary>
public class TestData
{
    // Each image needs a unique content, otherwise the server detects it as an already existing one
    private static int nextImageSeed;

    private readonly TestServer server;

    public TestData(TestServer server)
    {
        this.server = server;
    }

    /// <summary>
    ///   Creates a name that no other test uses
    /// </summary>
    public static string UniqueName(string start)
    {
        return $"{start} {Guid.NewGuid().ToString("N")[..8]}";
    }

    public Task<long> CreateFolderAsync(string name, long parentId = MediaFolderInfo.RootFolderId)
    {
        return server.Database.CreateMediaFolder(name, parentId);
    }

    /// <summary>
    ///   Creates a collection with new images that are named "{name} 1.png", "{name} 2.png" and so on
    /// </summary>
    public async Task<TestCollection> CreateCollectionAsync(string name, int imageCount,
        long folderId = MediaFolderInfo.RootFolderId)
    {
        var id = await server.Database.CreateCollection(name, folderId);
        var mediaIds = new List<long>();

        if (imageCount > 0)
        {
            var section = await CreateSectionAsync($"Images of {name}", imageCount, name);
            mediaIds = section.MediaIds;
            await server.Database.AddMediaToCollection(mediaIds, id, 1);
            await server.Database.DeleteUploadSectionAsync(section.Id);

            foreach (var mediaId in mediaIds)
                await server.Database.SetMediaTemporaryStatusAsync(mediaId, false);
        }

        return new TestCollection(id, name, mediaIds);
    }

    /// <summary>
    ///   Creates an import section with new images
    /// </summary>
    /// <param name="name">Name of the section</param>
    /// <param name="imageCount">Number of images to create</param>
    /// <param name="imageName">Start of the image names, if not set then this is the section name</param>
    public async Task<TestCollection> CreateSectionAsync(string name, int imageCount, string? imageName = null)
    {
        var section = await server.Database.GetOrCreateUploadSectionAsync(name);
        var mediaIds = new List<long>();

        for (var i = 1; i <= imageCount; ++i)
            mediaIds.Add((await UploadAsync($"{imageName ?? name} {i}.png", CreateUniqueImage(), name)).Id);

        return new TestCollection(section.Id, name, mediaIds);
    }

    public byte[] CreateUniqueImage(int width = 64, int height = 48)
    {
        return TestImage.CreatePng(Interlocked.Increment(ref nextImageSeed), width, height);
    }

    public async Task<MediaFileDTO> UploadAsync(string fileName, byte[] content, string sectionName)
    {
        using var stream = new MemoryStream(content);
        return await server.API.ImportMedia(fileName, stream, sectionName, fileName);
    }

    /// <summary>
    ///   Creates a collection with specific files
    /// </summary>
    public async Task<TestCollection> CreateCollectionFromFilesAsync(string name,
        IEnumerable<(string FileName, byte[] Content)> files, long folderId = MediaFolderInfo.RootFolderId)
    {
        var id = await server.Database.CreateCollection(name, folderId);
        var sectionName = $"Files of {name}";
        var mediaIds = new List<long>();

        foreach (var (fileName, content) in files)
            mediaIds.Add((await UploadAsync(fileName, content, sectionName)).Id);

        await server.Database.AddMediaToCollection(mediaIds, id, 1);
        var section = await server.Database.GetOrCreateUploadSectionAsync(sectionName);
        await server.Database.DeleteUploadSectionAsync(section.Id);

        foreach (var mediaId in mediaIds)
            await server.Database.SetMediaTemporaryStatusAsync(mediaId, false);

        return new TestCollection(id, name, mediaIds);
    }
}

/// <summary>
///   A collection or an import section that was created for tests
/// </summary>
public record TestCollection(long Id, string Name, List<long> MediaIds);
