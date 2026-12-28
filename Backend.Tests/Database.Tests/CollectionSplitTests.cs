using Backend.Database;
using Backend.Models;
using DualView.Shared.Requests;
using Microsoft.EntityFrameworkCore;

namespace Backend.Tests.Database.Tests;

public class CollectionSplitTests
{
    [Fact]
    public async Task SplitCollection_AppendsToExistingAndNewCollections()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var source = await CreateCollectionAsync(context, "Source", 1, [10, 20, 30, 40, 50]);
        var left = await CreateCollectionAsync(context, "Left", 1, [60, 20]);

        await service.SplitCollectionAsync(source.Id, new CollectionSplitRequest
        {
            Targets =
            [
                new CollectionSplitTarget { CollectionId = left.Id, MediaIds = [10, 20, 40] },
                new CollectionSplitTarget { CollectionName = " Right ", MediaIds = [50] },
            ],
        });

        var right = await context.Collections.Include(c => c.Folders)
            .SingleAsync(c => c.NameLowerCase == "right", TestContext.Current.CancellationToken);
        Assert.Equal([30], await GetOrderAsync(context, source.Id));

        // Already contained media (20) keeps its place and is just removed from the source
        Assert.Equal([60, 20, 10, 40], await GetOrderAsync(context, left.Id));
        Assert.Equal([50], await GetOrderAsync(context, right.Id));
        Assert.Equal(MediaFolder.RootFolderId, Assert.Single(right.Folders).Id);
    }

    [Theory]
    [InlineData(2, 1, new long[] { 10, 20 })]
    [InlineData(1, 2, new long[] { 10 })]
    [InlineData(2, 2, new long[] { 10, 20, 30 })]
    public async Task SplitCollection_RejectsBrokenGroupsWithoutChangingAnything(int sourceGroup, int targetGroup,
        long[] moved)
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var source = await CreateCollectionAsync(context, "Source", sourceGroup, [10, 20, 30, 40]);
        var target = await CreateCollectionAsync(context, "Target", targetGroup, [60, 70]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SplitCollectionAsync(source.Id,
            new CollectionSplitRequest
            {
                Targets =
                [
                    // The first target is valid by itself, but it must not be created when a later one fails
                    new CollectionSplitTarget { CollectionName = "New", MediaIds = [40] },
                    new CollectionSplitTarget { CollectionId = target.Id, MediaIds = moved.ToList() },
                ],
            }));

        Assert.Equal([10, 20, 30, 40], await GetOrderAsync(context, source.Id));
        Assert.Equal([60, 70], await GetOrderAsync(context, target.Id));
        Assert.False(await context.Collections.AnyAsync(c => c.NameLowerCase == "new",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SplitCollection_RejectsInvalidTargets()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var source = await CreateCollectionAsync(context, "Source", 1, [10, 20]);
        var deleted = await CreateCollectionAsync(context, "Deleted", 1, []);
        deleted.IsDeleted = true;
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        async Task AssertRejected<TException>(params CollectionSplitTarget[] targets)
            where TException : Exception
        {
            await Assert.ThrowsAsync<TException>(() => service.SplitCollectionAsync(source.Id,
                new CollectionSplitRequest { Targets = targets.ToList() }));
        }

        await AssertRejected<ArgumentException>();
        await AssertRejected<ArgumentException>(
            new CollectionSplitTarget { CollectionId = source.Id, MediaIds = [10] });
        await AssertRejected<ArgumentException>(new CollectionSplitTarget
            { CollectionId = Collection.UncategorizedCollectionId, MediaIds = [10] });
        await AssertRejected<ArgumentException>(
            new CollectionSplitTarget { CollectionName = "A", MediaIds = [10] },
            new CollectionSplitTarget { CollectionName = "B", MediaIds = [10] });
        await AssertRejected<InvalidOperationException>(
            new CollectionSplitTarget { CollectionName = "deleted", MediaIds = [10] });
        await AssertRejected<InvalidOperationException>(
            new CollectionSplitTarget { CollectionName = "A", MediaIds = [999] });

        Assert.Equal([10, 20], await GetOrderAsync(context, source.Id));
    }

    [Fact]
    public async Task SplitTargetInfo_ReportsCountsAndOverlap()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var source = await CreateCollectionAsync(context, "Source", 1, [10, 20]);
        var target = await CreateCollectionAsync(context, "Target", 2, [20, 30]);

        var info = await service.GetCollectionSplitTargetInfoAsync(source.Id, "target");
        Assert.Equal(target.Id, info.CollectionId);
        Assert.Equal(2, info.ItemCount);
        Assert.Equal(2, info.ImageGroupSize);
        Assert.Equal([20], info.AlreadyContainedMediaIds);

        Assert.Null((await service.GetCollectionSplitTargetInfoAsync(source.Id, "Missing")).CollectionId);
        Assert.Equal(["Target"], await service.SearchCollectionNamesAsync("targ"));
    }

    private static async Task<Collection> CreateCollectionAsync(AppDbContext context, string name, int groupSize,
        long[] mediaIds)
    {
        var collection = new Collection(name) { ImageGroupSize = groupSize };
        await context.Collections.AddAsync(collection);
        for (var index = 0; index < mediaIds.Length; ++index)
        {
            var id = mediaIds[index];
            var media = await context.MediaFiles.FindAsync(id);
            if (media == null)
            {
                media = new MediaFile($"p{id}", $"h{id}") { Id = id };
                await context.MediaFiles.AddAsync(media);
            }

            collection.Items.Add(new CollectionItem
            {
                Collection = collection,
                MediaFile = media,
                SequenceNumber = index,
            });
        }

        await context.SaveChangesAsync();
        return collection;
    }

    private static Task<List<long>> GetOrderAsync(AppDbContext context, long collectionId)
    {
        return context.Set<CollectionItem>().AsNoTracking()
            .Where(item => item.CollectionId == collectionId)
            .OrderBy(item => item.SequenceNumber)
            .Select(item => item.MediaFileId)
            .ToListAsync();
    }
}
