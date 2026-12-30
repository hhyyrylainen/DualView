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
}
