using Backend.Models;
using Backend.Services;
using DualView.Shared.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Backend.Tests.Database.Tests;

public class DeletedItemTests
{
    [Fact]
    public async Task RestoreMediaFolder_WorksWhenFolderIsNotLoadedYet()
    {
        using var context = SqliteTestHelpers.CreateContext(true);
        var folder = new MediaFolder("Deleted") { IsDeleted = true };
        context.MediaFolders.Add(folder);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Each request has its own context, which doesn't know about the folder
        context.ChangeTracker.Clear();

        await SqliteTestHelpers.CreateService(context).RestoreMediaFolderAsync(folder.Id);

        context.ChangeTracker.Clear();
        Assert.True(await context.MediaFolders.AnyAsync(f => f.Id == folder.Id,
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PurgeMediaFolder_MovesContentsWithoutOtherFoldersToRoot()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var context = SqliteTestHelpers.CreateContext(true);
        var purged = new MediaFolder("Purged") { IsDeleted = true };
        var other = new MediaFolder("Other");
        var subFolder = new MediaFolder("Sub") { Parents = [purged] };
        var onlyInPurged = new Collection("Only here") { Folders = [purged] };
        var alsoInOther = new Collection("Elsewhere too") { Folders = [purged, other] };
        var deleted = new Collection("Deleted") { IsDeleted = true, Folders = [purged] };
        context.AddRange(purged, other, subFolder, onlyInPurged, alsoInOther, deleted);
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        await SqliteTestHelpers.CreateService(context).PurgeMediaFolderAsync(purged.Id);

        context.ChangeTracker.Clear();
        Assert.False(await context.MediaFolders.IgnoreQueryFilters().AnyAsync(f => f.Id == purged.Id,
            cancellationToken));
        Assert.Equal([MediaFolder.RootFolderId], await GetCollectionFoldersAsync(onlyInPurged.Id));
        Assert.Equal([other.Id], await GetCollectionFoldersAsync(alsoInOther.Id));
        Assert.Equal([MediaFolder.RootFolderId], await GetCollectionFoldersAsync(deleted.Id));
        Assert.Equal([MediaFolder.RootFolderId], await context.MediaFolders.Where(f => f.Id == subFolder.Id)
            .SelectMany(f => f.Parents).Select(f => f.Id).ToListAsync(cancellationToken));
        return;

        Task<List<long>> GetCollectionFoldersAsync(long collectionId)
        {
            return context.Collections.IgnoreQueryFilters().Where(c => c.Id == collectionId)
                .SelectMany(c => c.Folders).Select(f => f.Id).ToListAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task PurgeMediaFolder_RejectsFoldersThatAreNotDeleted()
    {
        using var context = SqliteTestHelpers.CreateContext(true);
        var folder = new MediaFolder("In use");
        context.MediaFolders.Add(folder);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var service = SqliteTestHelpers.CreateService(context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PurgeMediaFolderAsync(folder.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PurgeMediaFolderAsync(MediaFolder.RootFolderId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PurgeCollection_NotifiesAboutChangedCollections(bool hasMedia)
    {
        using var context = SqliteTestHelpers.CreateContext(true);
        var collection = new Collection("Deleted") { IsDeleted = true };
        context.Add(collection);

        if (hasMedia)
        {
            context.Add(new CollectionItem
            {
                Collection = collection,
                MediaFile = new MediaFile("image.jpg", "purge-hash"),
            });
        }

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
        var notifier = Substitute.For<IEntityUpdateNotifier>();

        await SqliteTestHelpers.CreateService(context, notifier).PurgeCollectionAsync(collection.Id);

        await notifier.Received(1).NotifyCollectionUpdated(collection.Id);
        await notifier.Received(hasMedia ? 1 : 0)
            .NotifyCollectionContentsUpdated(Collection.UncategorizedCollectionId);
    }
}
