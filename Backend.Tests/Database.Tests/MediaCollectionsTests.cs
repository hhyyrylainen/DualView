using Backend.Models;
using DualView.Shared.Services;

namespace Backend.Tests.Database.Tests;

public class MediaCollectionsTests
{
    [Fact]
    public async Task GetCollectionsContainingMedia_ReturnsOrderedNonDeletedCollectionsEvenForDeletedMedia()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);

        var rootFolder = await context.MediaFolders.FindAsync([MediaFolder.RootFolderId,],
            TestContext.Current.CancellationToken);
        Assert.NotNull(rootFolder);

        var beta = new Collection("Beta") { Folders = [rootFolder,], };
        var alpha = new Collection("alpha") { Folders = [rootFolder,], };
        var deleted = new Collection("Deleted") { IsDeleted = true, Folders = [rootFolder,], };
        var other = new Collection("Other") { Folders = [rootFolder,], };

        var sharedMedia = new MediaFile("shared.png", "hash-shared") { Id = 10, };
        var otherMedia = new MediaFile("other.png", "hash-other") { Id = 20, };
        var standaloneMedia = new MediaFile("standalone.png", "hash-standalone") { Id = 30, };

        await context.Collections.AddRangeAsync([beta, alpha, deleted, other,],
            TestContext.Current.CancellationToken);
        await context.MediaFiles.AddRangeAsync([sharedMedia, otherMedia, standaloneMedia,],
            TestContext.Current.CancellationToken);

        beta.Items.Add(new CollectionItem { Collection = beta, MediaFile = sharedMedia, SequenceNumber = 1, });
        alpha.Items.Add(new CollectionItem { Collection = alpha, MediaFile = sharedMedia, SequenceNumber = 1, });
        deleted.Items.Add(new CollectionItem { Collection = deleted, MediaFile = sharedMedia, SequenceNumber = 1, });
        other.Items.Add(new CollectionItem { Collection = other, MediaFile = otherMedia, SequenceNumber = 1, });

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var clientService = (IClientDatabaseService)service;
        var results = await clientService.GetCollectionsContainingMediaAsync(sharedMedia.Id);

        Assert.Equal(["alpha", "Beta",], results.Select(c => c.Name).ToList());
        Assert.All(results, c => Assert.Contains(MediaFolder.RootFolderId, c.FolderIds));

        // Soft-deleted media still reports the non-deleted collections it belongs to
        sharedMedia.IsDeleted = true;
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var resultsWhileDeleted = await service.GetCollectionsContainingMediaAsync(sharedMedia.Id);
        Assert.Equal(["alpha", "Beta",], resultsWhileDeleted.Select(c => c.Name).ToList());

        Assert.Empty(await service.GetCollectionsContainingMediaAsync(standaloneMedia.Id));
    }
}
