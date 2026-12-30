namespace DualView.Client.Tests.Fixtures;

/// <summary>
///   Common test data on the shared server. This data must not be modified by tests.
/// </summary>
public class SharedData
{
    public const string FolderPath = "/Animals/Birds & more? #1";
    public const string ManyCollectionsPath = "/Many";

    public required TestCollection Birds { get; init; }

    /// <summary>
    ///   Has 250 images
    /// </summary>
    public required TestCollection Large { get; init; }

    public required TestCollection Empty { get; init; }

    /// <summary>
    ///   Has a WebM video that can be played, an image, and an MKV video that can't
    /// </summary>
    public required TestCollection Videos { get; init; }

    /// <summary>
    ///   Import section with 5 images
    /// </summary>
    public required TestCollection Section { get; init; }

    public static async Task<SharedData> CreateAsync(TestServer server)
    {
        var data = server.Data;
        var animals = await data.CreateFolderAsync("Animals");
        var birdsFolder = await data.CreateFolderAsync("Birds & more? #1", animals);
        var many = await data.CreateFolderAsync("Many");

        // These are empty as creating images for each would be slow
        for (var i = 1; i <= 250; ++i)
            await server.Database.CreateCollection($"Item {i:000}", many);

        return new SharedData
        {
            Birds = await data.CreateCollectionAsync("Small birds", 5, birdsFolder),
            Large = await data.CreateCollectionAsync("Large collection", 250),
            Empty = await data.CreateCollectionAsync("Empty collection", 0),
            Videos = await data.CreateCollectionFromFilesAsync("Videos",
            [
                ("playable.webm", await TestImage.CreateVideoAsync()),
                ("between.png", data.CreateUniqueImage()),
                ("unplayable.mkv", await TestImage.CreateVideoAsync("video.mkv", "libx264")),
            ]),
            Section = await data.CreateSectionAsync("Test section", 5),
        };
    }
}
