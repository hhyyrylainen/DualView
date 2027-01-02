using System.Diagnostics;
using System.Data;
using System.Text;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Services;
using DualView.Shared.Utils;
using Backend.Database;
using Backend.Models;
using Backend.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Services;

public class DatabaseService : IDatabaseService, IClientDatabaseService
{
    private static readonly SemaphoreSlim uncategorizedCollectionLock = new(1, 1);

    private readonly ILogger<DatabaseService> logger;
    private readonly AppDbContext dbContext;
    private readonly IEntityUpdateNotifier updateNotifier;
    private readonly IAppEvents appEvents;
    private readonly IDataFolderService dataFolderService;
    private readonly IMediaProcessingService mediaProcessingService;
    private readonly IMissingTagService? missingTagService;

    private bool disposed;

    public DatabaseService(ILogger<DatabaseService> logger, AppDbContext dbContext,
        IEntityUpdateNotifier updateNotifier, IAppEvents appEvents, IDataFolderService dataFolderService,
        IMediaProcessingService mediaProcessingService, IMissingTagService? missingTagService = null)
    {
        this.logger = logger;
        this.dbContext = dbContext;
        this.updateNotifier = updateNotifier;
        this.appEvents = appEvents;
        this.dataFolderService = dataFolderService;
        this.mediaProcessingService = mediaProcessingService;
        this.missingTagService = missingTagService;
    }

    public async Task InitializeDatabaseAsync()
    {
        try
        {
            logger.LogInformation("Initializing database...");
            await dbContext.Database.MigrateAsync();
            logger.LogInformation("Database migration completed successfully");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize database");
            throw;
        }

        // Initialize settings if missing
        var settings = await dbContext.AppSettings.FindAsync(1);

        if (settings == null)
        {
            logger.LogInformation("Settings not found, initializing...");

            // Initialize settings
            settings = new DualViewSettings
            {
                Id = 1,
            };

            await dbContext.AppSettings.AddAsync(settings);
            await dbContext.SaveChangesAsync();
        }
        else if (string.IsNullOrWhiteSpace(settings.BrowserPluginAccessKey))
        {
            logger.LogInformation("Generating a browser plugin access key for the existing settings");
            settings.BrowserPluginAccessKey = Guid.NewGuid().ToString();
            await dbContext.SaveChangesAsync();
        }
    }

    public async Task<DualViewSettings> GetAppSettingsAsync()
    {
        return await dbContext.AppSettings.FindAsync(1) ?? throw new InvalidOperationException("Settings not found");
    }

    public async Task<WebLogin?> GetWebLoginAsync()
    {
        return await dbContext.WebLogins.AsNoTracking().FirstOrDefaultAsync(l => l.Id == WebLogin.SingletonId);
    }

    public async Task SetWebLoginAsync(string? passwordHash, string securityStamp)
    {
        var existing = await dbContext.WebLogins.FirstOrDefaultAsync(l => l.Id == WebLogin.SingletonId);

        if (passwordHash == null)
        {
            if (existing != null)
                dbContext.WebLogins.Remove(existing);
        }
        else if (existing != null)
        {
            existing.PasswordHash = passwordHash;
            existing.SecurityStamp = securityStamp;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            dbContext.WebLogins.Add(new WebLogin
            {
                PasswordHash = passwordHash,
                SecurityStamp = securityStamp,
            });
        }

        await dbContext.SaveChangesAsync();
    }

    /// <summary>
    ///   Save all changes to the database for modified entities.
    /// </summary>
    /// <returns></returns>
    public Task SaveAsync()
    {
        logger.LogDebug("Saving changes to database (without notifications)");
        return dbContext.SaveChangesAsync();
    }

    public async Task SaveViewTimestampsAsync(IReadOnlyDictionary<long, DateTime> mediaViews,
        IReadOnlyDictionary<long, DateTime> collectionViews, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        foreach (var (id, viewedAt) in mediaViews)
        {
            await dbContext.MediaFiles.IgnoreQueryFilters()
                .Where(m => m.Id == id && (m.LastViewed == null || m.LastViewed < viewedAt))
                .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.LastViewed, viewedAt), cancellationToken);
        }

        foreach (var (id, viewedAt) in collectionViews)
        {
            await dbContext.Collections
                .Where(c => c.Id == id && (c.LastViewed == null || c.LastViewed < viewedAt))
                .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.LastViewed, viewedAt), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveAppSettingsAsync(DualViewSettings settings)
    {
        await SaveAsync();
        await updateNotifier.NotifyAppSettingsUpdated();
        logger.LogInformation("Updated application settings");
    }

    public async Task<long> CreateMediaFolder(string folderName, long parentId)
    {
        var trimmedName = folderName.TrimOrThrowIfEmpty();
        if (trimmedName.Length > 200)
            throw new ArgumentException("Folder name is too long");

        var folder = new MediaFolder(trimmedName);

        var parent = await dbContext.MediaFolders.FindAsync(parentId);
        if (parent == null)
            throw new Exception("Parent folder ID not found");

        if (await dbContext.MediaFolders.AnyAsync(existing =>
                existing.NameLowerCase == folder.NameLowerCase &&
                existing.Parents.Any(parentFolder => parentFolder.Id == parentId)))
        {
            throw new InvalidOperationException("A folder with that name already exists here");
        }

        folder.Parents.Add(parent);

        await dbContext.MediaFolders.AddAsync(folder);
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation(
            "Created media folder '{FolderName}' ({FolderId}) with parent '{ParentName}' ({ParentId})",
            folder.Name, folder.Id, parent.Name, parent.Id);

        return folder.Id;
    }

    public async Task RenameMediaFolder(long folderId, string folderName)
    {
        var trimmedName = folderName.TrimOrThrowIfEmpty();
        if (trimmedName.Length > 200)
            throw new ArgumentException("Folder name is too long");

        var folder = await dbContext.MediaFolders.Include(item => item.Parents)
            .FirstOrDefaultAsync(item => item.Id == folderId);
        if (folder == null)
            throw new Exception("Folder not found");

        var oldName = folder.Name;

        var lowerName = trimmedName.ToLowerInvariant();
        if (folder.Parents.Any(parent => dbContext.MediaFolders.Any(other =>
                other.Id != folderId && other.NameLowerCase == lowerName &&
                other.Parents.Any(parentFolder => parentFolder.Id == parent.Id))))
        {
            throw new Exception("A folder with that name already exists here");
        }

        folder.Name = trimmedName;
        folder.NameLowerCase = lowerName;
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation("Renamed media folder '{OldName}' ({OldFolderId}) to '{FolderName}' ({FolderId})",
            oldName,
            folderId, folder.Name, folder.Id);
    }

    public async Task<long> CreateCollection(string collectionName, long folderId)
    {
        var trimmedName = collectionName.TrimOrThrowIfEmpty();
        if (trimmedName.Length > 200)
            throw new ArgumentException("Collection name is too long");

        var collection = new Collection(trimmedName);

        if (await dbContext.Collections.AnyAsync(existing => existing.NameLowerCase == collection.NameLowerCase))
            throw new InvalidOperationException("A collection with that name already exists");

        var folder = await dbContext.MediaFolders.FindAsync(folderId);
        if (folder != null)
        {
            collection.Folders.Add(folder);
        }
        else
        {
            throw new Exception("Folder ID not found");
        }

        await dbContext.Collections.AddAsync(collection);
        await SaveAsync();
        await updateNotifier.NotifyMediaFolderContentsUpdated(folderId);
        logger.LogInformation(
            "Created collection '{CollectionName}' ({CollectionId}) in folder '{FolderName}' ({FolderId})",
            collection.Name, collection.Id, folder.Name, folder.Id);
        return collection.Id;
    }

    public async Task RenameCollection(long collectionId, string collectionName)
    {
        var trimmedName = collectionName.TrimOrThrowIfEmpty();
        if (trimmedName.Length > 200)
            throw new ArgumentException("Collection name is too long");
        if (trimmedName.Contains('/'))
            throw new ArgumentException("Collection name cannot contain '/'");

        var collection = await dbContext.Collections.FirstOrDefaultAsync(item => item.Id == collectionId);
        if (collection == null)
            throw new Exception("Collection not found");

        var lowerName = trimmedName.ToLowerInvariant();
        if (await dbContext.Collections.AnyAsync(existing =>
                existing.Id != collectionId && existing.NameLowerCase == lowerName))
        {
            throw new InvalidOperationException("A collection with that name already exists");
        }

        var oldName = collection.Name;

        collection.Name = trimmedName;
        collection.NameLowerCase = lowerName;
        await SaveAsync();
        await updateNotifier.NotifyCollectionUpdated(collectionId);
        logger.LogInformation(
            "Renamed collection '{OldName}' ({OldCollectionId}) to '{CollectionName}' ({CollectionId})",
            oldName, collectionId, collection.Name, collection.Id);
    }

    public async Task AddCollectionToFolder(long collectionId, long folderId)
    {
        var collection = await dbContext.Collections.Include(c => c.Folders)
            .FirstOrDefaultAsync(c => c.Id == collectionId);
        if (collection == null)
            throw new Exception("Collection not found");

        var folder = await dbContext.MediaFolders.FindAsync(folderId);
        if (folder == null)
            throw new Exception("Folder not found");

        var rootFolder = folderId == MediaFolder.RootFolderId
            ? null
            : collection.Folders.FirstOrDefault(f => f.Id == MediaFolder.RootFolderId);
        var removedFromRoot = rootFolder != null;
        if (rootFolder != null)
            collection.Folders.Remove(rootFolder);

        if (collection.Folders.Any(f => f.Id == folderId))
        {
            if (removedFromRoot)
            {
                await SaveAsync();
                await updateNotifier.NotifyMediaFolderContentsUpdated(MediaFolder.RootFolderId);
                logger.LogInformation("Moved collection '{CollectionName}' ({CollectionId}) out of the root folder",
                    collection.Name, collection.Id);
            }

            return;
        }

        collection.Folders.Add(folder);
        await SaveAsync();
        await updateNotifier.NotifyMediaFolderContentsUpdated(folderId);
        if (removedFromRoot)
            await updateNotifier.NotifyMediaFolderContentsUpdated(MediaFolder.RootFolderId);
        logger.LogInformation(
            "Added collection '{CollectionName}' ({CollectionId}) to folder {FolderName} ({FolderId})",
            collection.Name, collection.Id, folder.Name, folder.Id);
    }

    public async Task AddFolderToFolder(long folderId, long parentFolderId)
    {
        if (folderId == parentFolderId)
            throw new Exception("Cannot add a folder to itself");

        var folder = await dbContext.MediaFolders.Include(f => f.Parents)
            .FirstOrDefaultAsync(f => f.Id == folderId);
        if (folder == null)
            throw new Exception("Folder not found");

        var parent = await dbContext.MediaFolders.FindAsync(parentFolderId);
        if (parent == null)
            throw new Exception("Parent folder not found");

        if (folder.Parents.Any(p => p.Id == parentFolderId))
            return;

        if (await dbContext.MediaFolders.AnyAsync(existing =>
                existing.Id != folderId &&
                existing.NameLowerCase == folder.NameLowerCase &&
                existing.Parents.Any(existingParent => existingParent.Id == parentFolderId)))
        {
            throw new InvalidOperationException("A folder with that name already exists in the parent folder");
        }

        folder.Parents.Add(parent);
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation(
            "Added folder '{FolderName}' ({FolderId}) to parent folder '{ParentFolderName}' ({ParentFolderId})",
            folder.Name, folder.Id, parent.Name, parent.Id);
    }

    public async Task RemoveCollectionFromFolder(long collectionId, long folderId)
    {
        var collection = await dbContext.Collections.Include(c => c.Folders)
            .FirstOrDefaultAsync(c => c.Id == collectionId);
        if (collection == null)
            throw new Exception("Collection not found");

        var folder = collection.Folders.FirstOrDefault(f => f.Id == folderId);
        if (folder == null)
            return;

        collection.Folders.Remove(folder);

        bool addedToRoot = false;
        if (collection.Folders.Count == 0)
        {
            var root = await dbContext.MediaFolders.FindAsync(MediaFolder.RootFolderId);
            if (root != null)
            {
                collection.Folders.Add(root);
                addedToRoot = true;
            }
        }

        await SaveAsync();
        await updateNotifier.NotifyMediaFolderContentsUpdated(folderId);

        if (addedToRoot && folderId != MediaFolder.RootFolderId)
            await updateNotifier.NotifyMediaFolderContentsUpdated(MediaFolder.RootFolderId);
        logger.LogInformation(
            "Removed collection '{CollectionName}' ({CollectionId}) from folder '{FolderName}' ({FolderId})",
            collection.Name, collection.Id, folder.Name, folder.Id);
    }

    public async Task RemoveFolderFromFolder(long folderId, long parentFolderId)
    {
        var folder = await dbContext.MediaFolders.Include(f => f.Parents)
            .FirstOrDefaultAsync(f => f.Id == folderId);
        if (folder == null)
            throw new Exception("Folder not found");

        var parent = folder.Parents.FirstOrDefault(p => p.Id == parentFolderId);
        if (parent == null)
            return;

        folder.Parents.Remove(parent);

        if (folder.Parents.Count == 0 && folder.Id != MediaFolder.RootFolderId)
        {
            var root = await dbContext.MediaFolders.FindAsync(MediaFolder.RootFolderId);
            if (root != null)
                folder.Parents.Add(root);
        }

        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation(
            "Removed folder '{FolderName}' ({FolderId}) from parent folder '{ParentFolderName}' ({ParentFolderId})",
            folder.Name, folder.Id, parent.Name, parent.Id);
    }

    public async Task AddMediaToCollection(List<long> mediaIds, long collectionId, int firstSequenceNumber,
        List<int>? sequenceNumbers = null)
    {
        if (sequenceNumbers != null && sequenceNumbers.Count != mediaIds.Count)
            throw new ArgumentException("The sequence number list must match the media ID list length.");

        var collection = await dbContext.Collections.FindAsync(collectionId) ??
                         throw new ArgumentException("Collection not found");

        if (mediaIds.Count == 0)
            return;

        var existingMediaIds = await dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId && mediaIds.Contains(ci.MediaFileId))
            .Select(ci => ci.MediaFileId)
            .ToHashSetAsync();
        var newMediaIds = new List<long>();
        var sequenceNumbersByMediaId = new Dictionary<long, int>();
        for (var index = 0; index < mediaIds.Count; ++index)
        {
            var mediaId = mediaIds[index];
            if (existingMediaIds.Contains(mediaId) || !sequenceNumbersByMediaId.TryAdd(mediaId,
                    sequenceNumbers == null ? firstSequenceNumber + index : sequenceNumbers[index]))
            {
                continue;
            }

            newMediaIds.Add(mediaId);
        }

        if (newMediaIds.Count == 0)
            return;

        var mediaFiles = await dbContext.MediaFiles
            .Where(media => newMediaIds.Contains(media.Id))
            .ToDictionaryAsync(media => media.Id);
        if (mediaFiles.Count != newMediaIds.Count)
            throw new ArgumentException("One or more media files were not found.");

        var activeItemCount = await dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId && !ci.MediaFile.IsDeleted)
            .CountAsync();
        var activeNewItemCount = newMediaIds.Count(mediaId => !mediaFiles[mediaId].IsDeleted);
        if ((activeItemCount + activeNewItemCount) % collection.ImageGroupSize != 0)
        {
            throw new InvalidOperationException(
                $"The collection requires images to be added in groups of {collection.ImageGroupSize}.");
        }

        List<CollectionItem> uncategorizedItems = new();
        var temporaryMediaIds = new List<long>();
        if (collectionId != Collection.UncategorizedCollectionId)
        {
            foreach (var mediaFile in mediaFiles.Values)
            {
                if (mediaFile.IsTemporary)
                {
                    mediaFile.IsTemporary = false;
                    temporaryMediaIds.Add(mediaFile.Id);
                }
            }

            uncategorizedItems = await dbContext.Set<CollectionItem>()
                .Where(item => item.CollectionId == Collection.UncategorizedCollectionId &&
                               newMediaIds.Contains(item.MediaFileId))
                .ToListAsync();
            dbContext.Set<CollectionItem>().RemoveRange(uncategorizedItems);
        }

        var items = newMediaIds.Select(mediaId => new CollectionItem
        {
            CollectionId = collectionId,
            MediaFileId = mediaId,
            SequenceNumber = sequenceNumbersByMediaId[mediaId],
        }).ToList();

        await dbContext.Set<CollectionItem>().AddRangeAsync(items);
        await SaveAsync();
        await updateNotifier.NotifyCollectionContentsUpdated(collectionId);
        if (uncategorizedItems.Count > 0)
            await updateNotifier.NotifyCollectionContentsUpdated(Collection.UncategorizedCollectionId);
        foreach (var mediaId in temporaryMediaIds)
            await updateNotifier.NotifyMediaUpdated(mediaId);
        logger.LogInformation("Added {MediaCount} media items to collection '{CollectionName}' ({CollectionId})",
            newMediaIds.Count, collection.Name, collection.Id);
    }

    public async Task SetCollectionImageGroupSizeAsync(long collectionId, int imageGroupSize)
    {
        if (imageGroupSize < 1)
            throw new ArgumentOutOfRangeException(nameof(imageGroupSize));

        var collection = await dbContext.Collections.FindAsync(collectionId) ??
                         throw new ArgumentException("Collection not found");
        var activeItemCount = await dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId && !ci.MediaFile.IsDeleted)
            .CountAsync();
        if (activeItemCount % imageGroupSize != 0)
        {
            throw new InvalidOperationException(
                $"The collection has {activeItemCount} active images, which is not divisible by {imageGroupSize}.");
        }

        collection.ImageGroupSize = imageGroupSize;
        await SaveAsync();
        await updateNotifier.NotifyCollectionUpdated(collectionId);
        logger.LogInformation("Set collection '{CollectionName}' ({CollectionId}) image group size to {ImageGroupSize}",
            collection.Name, collection.Id, imageGroupSize);
    }

    public async Task ReorderCollection(long collectionId, List<long> newImageOrderIds)
    {
        var collection = await dbContext.Collections
            .IgnoreQueryFilters()
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.Id == collectionId);

        if (collection == null)
            throw new ArgumentException("Collection not found");

        var itemsByMediaId = collection.Items.ToDictionary(ci => ci.MediaFileId);
        var originalOrder = collection.Items.OrderBy(ci => ci.SequenceNumber).ToList();

        // SQLite enforces the unique (collection, sequence) index during each update,
        // so clear the old positions before assigning the new order.
        var temporarySequence = -1;
        foreach (var item in collection.Items)
        {
            item.SequenceNumber = temporarySequence--;
        }

        await SaveAsync();

        int nextSequence = 0;

        // Assign sequence numbers to items in the new order
        foreach (var mediaId in newImageOrderIds)
        {
            if (itemsByMediaId.Remove(mediaId, out var item))
            {
                item.SequenceNumber = nextSequence++;
            }
        }

        // Assign sequence numbers to items NOT in the new order (move to end)
        // The old order is used to preserve their relative order
        foreach (var item in originalOrder.Where(ci => itemsByMediaId.ContainsKey(ci.MediaFileId)))
        {
            item.SequenceNumber = nextSequence++;
        }

        collection.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyCollectionUpdated(collectionId);
        logger.LogInformation("Reordered {ItemCount} items in collection '{CollectionName}' ({CollectionId})",
            newImageOrderIds.Count, collection.Name, collection.Id);
    }

    public async Task ReorderCollectionPageAsync(long collectionId, CollectionReorderRequest request)
    {
        if (request.MediaIds.Count == 0)
            return;

        var collection = await dbContext.Collections
            .IgnoreQueryFilters()
            .Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.Id == collectionId);
        if (collection == null)
            throw new ArgumentException("Collection not found");

        var itemsByMediaId = collection.Items.ToDictionary(item => item.MediaFileId);
        var orderedIds = request.MediaIds.Where(itemsByMediaId.ContainsKey).Distinct().ToList();
        if (orderedIds.Count == 0)
            return;

        if (request.SortColumn == CollectionSortColumn.CollectionOrder &&
            request.SortDirection == SortDirection.Descending)
        {
            orderedIds.Reverse();
        }

        var orderedItems = collection.Items.OrderBy(item => item.SequenceNumber).ToList();
        var movedItems = orderedIds.Select(mediaId => itemsByMediaId[mediaId]).ToHashSet();
        var anchorIndex = orderedItems.FindIndex(movedItems.Contains);
        if (anchorIndex < 0)
            anchorIndex = orderedItems.Count;

        orderedItems.RemoveAll(movedItems.Contains);
        anchorIndex = Math.Clamp(anchorIndex, 0, orderedItems.Count);
        orderedItems.InsertRange(anchorIndex, orderedIds.Select(mediaId => itemsByMediaId[mediaId]));

        var temporarySequence = -1;
        foreach (var item in collection.Items)
            item.SequenceNumber = temporarySequence--;

        await SaveAsync();
        for (var index = 0; index < orderedItems.Count; ++index)
            orderedItems[index].SequenceNumber = index;

        collection.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyCollectionUpdated(collectionId);
        logger.LogInformation("Reordered page of collection '{CollectionName}' ({CollectionId})", collection.Name,
            collection.Id);
    }

    public async Task RemoveMediaFromCollection(long mediaId, long collectionId)
    {
        var item = await dbContext.Set<CollectionItem>().FirstOrDefaultAsync(ci =>
            ci.CollectionId == collectionId && ci.MediaFileId == mediaId);

        if (item == null)
            return;

        await ValidateCollectionRemovalAsync(collectionId, [mediaId]);
        dbContext.Set<CollectionItem>().Remove(item);
        await SaveAsync();
        await updateNotifier.NotifyCollectionContentsUpdated(collectionId);
        logger.LogInformation("Removed media {MediaId} from collection {CollectionId}", mediaId, collectionId);
    }

    public async Task<CollectionMediaRemovalPreview> PreviewCollectionMediaRemovalAsync(long collectionId,
        List<long> mediaIds)
    {
        var selectedIds = mediaIds.Distinct().ToList();
        var collectionMediaIds = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId && selectedIds.Contains(item.MediaFileId))
            .Select(item => item.MediaFileId)
            .ToListAsync();

        var orphanedMediaIds = await dbContext.Set<CollectionItem>()
            .Where(item => collectionMediaIds.Contains(item.MediaFileId) && item.CollectionId != collectionId)
            .Select(item => item.MediaFileId)
            .Distinct()
            .ToListAsync();

        return new CollectionMediaRemovalPreview
        {
            OrphanedMediaIds = collectionMediaIds.Except(orphanedMediaIds).ToList(),
        };
    }

    public async Task<CollectionMediaRemovalResult> RemoveMediaFromCollectionAsync(long collectionId,
        List<long> mediaIds)
    {
        if (collectionId == Collection.UncategorizedCollectionId)
            return await RemoveMediaFromCollectionInternalAsync(collectionId, mediaIds);

        await uncategorizedCollectionLock.WaitAsync();
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var result = await RemoveMediaFromCollectionInternalAsync(collectionId, mediaIds);
            await transaction.CommitAsync();
            return result;
        }
        finally
        {
            uncategorizedCollectionLock.Release();
        }
    }

    private async Task<CollectionMediaRemovalResult> RemoveMediaFromCollectionInternalAsync(long collectionId,
        List<long> mediaIds)
    {
        var collection = await dbContext.Collections.FindAsync(collectionId) ??
                         throw new ArgumentException("Collection not found");
        var selectedIds = mediaIds.Distinct().ToHashSet();
        var items = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId && selectedIds.Contains(item.MediaFileId))
            .ToListAsync();

        var result = new CollectionMediaRemovalResult
        {
            CollectionId = collectionId,
            RemovedItems = items.Select(item => new CollectionMediaRemovalItem
            {
                MediaId = item.MediaFileId,
                SequenceNumber = item.SequenceNumber,
            }).ToList(),
        };

        if (items.Count == 0)
            return result;

        await ValidateCollectionRemovalAsync(collectionId, selectedIds);
        dbContext.Set<CollectionItem>().RemoveRange(items);
        var removedMediaIds = items.Select(item => item.MediaFileId).ToList();
        var nonOrphanedMediaIds = await dbContext.Set<CollectionItem>()
            .Where(item => removedMediaIds.Contains(item.MediaFileId) && item.CollectionId != collectionId)
            .Select(item => item.MediaFileId)
            .Distinct()
            .ToListAsync();
        var uncategorizedIds = removedMediaIds.Except(nonOrphanedMediaIds).ToList();
        if (collectionId == Collection.UncategorizedCollectionId)
            uncategorizedIds.Clear();

        if (uncategorizedIds.Count > 0)
        {
            var sequenceNumbers = await GetAvailableCollectionSequenceNumbersAsync(
                Collection.UncategorizedCollectionId, uncategorizedIds.Count);
            var newUncategorizedItems = uncategorizedIds.Select((mediaId, index) => new CollectionItem
            {
                CollectionId = Collection.UncategorizedCollectionId,
                MediaFileId = mediaId,
                SequenceNumber = sequenceNumbers[index],
            }).ToList();
            dbContext.Set<CollectionItem>().AddRange(newUncategorizedItems);
            result.AddedToUncategorizedMediaIds = uncategorizedIds;
        }

        await SaveAsync();
        await updateNotifier.NotifyCollectionContentsUpdated(collectionId);
        if (result.AddedToUncategorizedMediaIds.Count > 0)
            await updateNotifier.NotifyCollectionContentsUpdated(Collection.UncategorizedCollectionId);
        logger.LogInformation("Removed {ItemCount} media items from collection '{CollectionName}' ({CollectionId})",
            items.Count, collection.Name, collection.Id);
        return result;
    }

    public async Task UndoCollectionMediaRemovalAsync(CollectionMediaRemovalResult removal)
    {
        var collection = await dbContext.Collections.IgnoreQueryFilters().Include(item => item.Folders)
                             .FirstOrDefaultAsync(item => item.Id == removal.CollectionId) ??
                         throw new ArgumentException("Collection not found");
        var mediaIds = removal.RemovedItems.Select(item => item.MediaId).ToList();
        var existingItems = await dbContext.Set<CollectionItem>()
            .IgnoreQueryFilters()
            .Where(item => item.CollectionId == removal.CollectionId && mediaIds.Contains(item.MediaFileId))
            .Select(item => item.MediaFileId)
            .ToHashSetAsync();
        var addedToUncategorized = removal.AddedToUncategorizedMediaIds.ToHashSet();
        var uncategorizedItems = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == Collection.UncategorizedCollectionId &&
                           addedToUncategorized.Contains(item.MediaFileId))
            .ToListAsync();
        dbContext.Set<CollectionItem>().RemoveRange(uncategorizedItems);

        var itemsToRestore = removal.RemovedItems
            .Where(item => !existingItems.Contains(item.MediaId))
            .Select(item => new CollectionItem
            {
                CollectionId = removal.CollectionId,
                MediaFileId = item.MediaId,
                SequenceNumber = item.SequenceNumber,
            })
            .ToList();
        dbContext.Set<CollectionItem>().AddRange(itemsToRestore);
        if (removal.CollectionWasDeleted)
        {
            collection.IsDeleted = false;
            collection.UpdatedAt = DateTime.UtcNow;
            var deletedMedia = await dbContext.MediaFiles
                .IgnoreQueryFilters()
                .Where(media => removal.DeletedMediaIds.Contains(media.Id))
                .ToListAsync();
            foreach (var media in deletedMedia)
            {
                media.IsDeleted = false;
                media.UpdatedAt = DateTime.UtcNow;
            }
        }

        await SaveAsync();
        await updateNotifier.NotifyCollectionContentsUpdated(collection.Id);
        if (removal.CollectionWasDeleted)
        {
            foreach (var folder in collection.Folders)
                await updateNotifier.NotifyMediaFolderContentsUpdated(folder.Id);
            foreach (var mediaId in removal.DeletedMediaIds)
                await updateNotifier.NotifyMediaUpdated(mediaId);
        }

        if (uncategorizedItems.Count > 0)
            await updateNotifier.NotifyCollectionContentsUpdated(Collection.UncategorizedCollectionId);
        logger.LogInformation("Restored {ItemCount} items in collection '{CollectionName}' ({CollectionId})",
            itemsToRestore.Count, collection.Name, collection.Id);
    }

    public async Task SplitCollectionAsync(long collectionId, CollectionSplitRequest request)
    {
        var targets = request.Targets.Where(target => target.MediaIds.Count > 0).ToList();
        if (targets.Count == 0)
            throw new ArgumentException("No media was selected to be moved.");

        var allMediaIds = targets.SelectMany(target => target.MediaIds).ToList();
        if (allMediaIds.Distinct().Count() != allMediaIds.Count)
            throw new ArgumentException("The same media cannot be moved more than once in a split.");

        var createdCollections = new List<Collection>();
        var updatedCollectionIds = new HashSet<long> { collectionId };
        var temporaryMediaIds = new List<long>();

        // Everything is verified and moved in one transaction so that a failure can't leave a partial split
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var source = await dbContext.Collections.Include(c => c.Folders)
                             .FirstOrDefaultAsync(c => c.Id == collectionId) ??
                         throw new ArgumentException("Collection not found");

            var sourceItems = await dbContext.Set<CollectionItem>()
                .Include(item => item.MediaFile)
                .Where(item => item.CollectionId == collectionId && allMediaIds.Contains(item.MediaFileId))
                .ToDictionaryAsync(item => item.MediaFileId);
            if (sourceItems.Count != allMediaIds.Count)
            {
                throw new InvalidOperationException(
                    "Some of the images to move are no longer in the collection being split.");
            }

            await ValidateCollectionRemovalAsync(collectionId, allMediaIds);

            var newItems = new List<CollectionItem>();
            foreach (var target in targets)
            {
                var (collection, created) = await GetOrCreateSplitTargetAsync(target, source);
                if (collection.Id == Collection.UncategorizedCollectionId)
                    throw new ArgumentException("Images cannot be split into the uncategorized collection.");

                if (!updatedCollectionIds.Add(collection.Id))
                {
                    throw new ArgumentException(
                        $"The collection '{collection.Name}' cannot be used multiple times in a split.");
                }

                if (created)
                    createdCollections.Add(collection);

                var existingMediaIds = await dbContext.Set<CollectionItem>()
                    .Where(item => item.CollectionId == collection.Id && target.MediaIds.Contains(item.MediaFileId))
                    .Select(item => item.MediaFileId)
                    .ToHashSetAsync();
                var mediaIdsToAdd = target.MediaIds.Where(id => !existingMediaIds.Contains(id)).ToList();
                if (mediaIdsToAdd.Count == 0)
                    continue;

                var finalItemCount = mediaIdsToAdd.Count + await dbContext.Set<CollectionItem>()
                    .CountAsync(item => item.CollectionId == collection.Id);
                if (finalItemCount % collection.ImageGroupSize != 0)
                {
                    throw new InvalidOperationException(
                        $"The collection '{collection.Name}' requires images to be in groups of " +
                        $"{collection.ImageGroupSize}. This split would result in it having {finalItemCount} images.");
                }

                var sequenceNumbers =
                    await GetAvailableCollectionSequenceNumbersAsync(collection.Id, mediaIdsToAdd.Count);
                newItems.AddRange(mediaIdsToAdd.Select((mediaId, index) => new CollectionItem
                {
                    CollectionId = collection.Id,
                    MediaFileId = mediaId,
                    SequenceNumber = sequenceNumbers[index],
                }));
            }

            foreach (var media in sourceItems.Values.Select(item => item.MediaFile).Where(media => media.IsTemporary))
            {
                media.IsTemporary = false;
                temporaryMediaIds.Add(media.Id);
            }

            dbContext.Set<CollectionItem>().RemoveRange(sourceItems.Values);
            dbContext.Set<CollectionItem>().AddRange(newItems);
            await SaveAsync();
            await transaction.CommitAsync();

            logger.LogInformation(
                "Split {MediaCount} media items from collection '{CollectionName}' ({CollectionId}) to " +
                "{TargetCount} collections", allMediaIds.Count, source.Name, source.Id, targets.Count);
        }

        foreach (var folderId in createdCollections.SelectMany(c => c.Folders).Select(f => f.Id).Distinct())
            await updateNotifier.NotifyMediaFolderContentsUpdated(folderId);
        foreach (var updatedId in updatedCollectionIds)
            await updateNotifier.NotifyCollectionContentsUpdated(updatedId);
        foreach (var mediaId in temporaryMediaIds)
            await updateNotifier.NotifyMediaUpdated(mediaId);
    }

    public async Task<CollectionSplitTargetInfoDTO> GetCollectionSplitTargetInfoAsync(long sourceCollectionId,
        string targetName)
    {
        var trimmedName = targetName.Trim();
        var lowerName = trimmedName.ToLowerInvariant();
        var collection = await dbContext.Collections.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.NameLowerCase == lowerName);
        if (collection == null)
            return new CollectionSplitTargetInfoDTO { Name = trimmedName };

        var targetItems = dbContext.Set<CollectionItem>().Where(item => item.CollectionId == collection.Id);
        var sourceMediaIds = dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == sourceCollectionId)
            .Select(item => item.MediaFileId);

        return new CollectionSplitTargetInfoDTO
        {
            CollectionId = collection.Id,
            Name = collection.Name,
            ImageGroupSize = collection.ImageGroupSize,
            IsDeleted = collection.IsDeleted,
            ItemCount = await targetItems.CountAsync(),
            AlreadyContainedMediaIds = await targetItems
                .Where(item => sourceMediaIds.Contains(item.MediaFileId))
                .Select(item => item.MediaFileId)
                .ToListAsync(),
        };
    }

    public async Task<List<long>> GetMediaCollectionsAsync(long mediaId)
    {
        return await dbContext.Set<CollectionItem>()
            .Where(ci => ci.MediaFileId == mediaId)
            .Select(ci => ci.CollectionId)
            .ToListAsync();
    }

    public async Task<List<Collection>> GetCollectionsContainingMediaAsync(long mediaId)
    {
        var collectionIds = await dbContext.Set<CollectionItem>()
            .IgnoreQueryFilters()
            .Where(ci => ci.MediaFileId == mediaId && !ci.Collection.IsDeleted)
            .Select(ci => ci.CollectionId)
            .ToListAsync();

        if (collectionIds.Count == 0)
            return new List<Collection>();

        return await dbContext.Collections
            .Include(c => c.Folders)
            .Where(c => collectionIds.Contains(c.Id))
            .OrderBy(c => c.NameLowerCase)
            .ToListAsync();
    }

    async Task<List<CollectionDTO>> IClientDatabaseService.GetCollectionsContainingMediaAsync(long mediaId)
    {
        return (await GetCollectionsContainingMediaAsync(mediaId)).ConvertToDTO<Collection, CollectionDTO>();
    }

    public async Task<string> GetMediaFolderPath(MediaFolder? folder)
    {
        if (folder == null)
            throw new ArgumentException("Initial folder must be specified");

        if (folder.Id == MediaFolder.RootFolderId)
            return "/";

        var builder = new StringBuilder();

        while (folder != null && folder.Id != MediaFolder.RootFolderId)
        {
            builder.Insert(0, folder.Name);
            builder.Insert(0, '/');

            var currentFolder = folder;
            folder = await dbContext.MediaFolders
                .Where(f => f.SubFolders.Any(sf => sf.Id == currentFolder.Id))
                .FirstOrDefaultAsync();
        }

        return builder.ToString();
    }

    public async Task<List<FolderPathDTO>> GetCollectionFolderPaths(long collectionId)
    {
        var collection = await dbContext.Collections.Include(c => c.Folders)
            .FirstOrDefaultAsync(c => c.Id == collectionId);
        if (collection == null)
            throw new Exception("Collection not found");

        var result = new List<FolderPathDTO>();
        foreach (var folder in collection.Folders)
        {
            result.Add(new FolderPathDTO
            {
                Id = folder.Id,
                Path = await GetMediaFolderPath(folder)
            });
        }

        return result;
    }

    public async Task<List<FolderPathDTO>> GetFolderParentFolderPaths(long folderId)
    {
        var folder = await dbContext.MediaFolders.Include(f => f.Parents)
            .FirstOrDefaultAsync(f => f.Id == folderId);
        if (folder == null)
            throw new Exception("Folder not found");

        var result = new List<FolderPathDTO>();
        foreach (var parent in folder.Parents)
        {
            result.Add(new FolderPathDTO
            {
                Id = parent.Id,
                Path = await GetMediaFolderPath(parent)
            });
        }

        return result;
    }

    public async Task<string> GetMediaFolderPath(long folderId)
    {
        var folder = await dbContext.MediaFolders.FindAsync(folderId);
        return await GetMediaFolderPath(folder);
    }

    public async Task<MediaFolder> CreateMediaFolderAsync(string folderName, long parentId)
    {
        var trimmedName = folderName.TrimOrThrowIfEmpty();
        if (trimmedName.Length > 200)
            throw new ArgumentException("Folder name is too long");

        var folder = new MediaFolder(trimmedName);

        var parent = await dbContext.MediaFolders.FindAsync(parentId);
        if (parent == null)
            throw new Exception("Parent folder ID not found");

        if (await dbContext.MediaFolders.AnyAsync(existing =>
                existing.NameLowerCase == folder.NameLowerCase &&
                existing.Parents.Any(parentFolder => parentFolder.Id == parentId)))
        {
            throw new InvalidOperationException("A folder with that name already exists here");
        }

        folder.Parents.Add(parent);

        await dbContext.MediaFolders.AddAsync(folder);
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation("Created media folder '{FolderName}' ({FolderId}) with parent folder ID {ParentFolderId}",
            folder.Name, folder.Id, parentId);
        return folder;
    }

    public async Task<bool> IsMediaSafeToDeleteAsync(long mediaId)
    {
        var media = await dbContext.MediaFiles
            .Include(m => m.InCollections)
            .FirstOrDefaultAsync(m => m.Id == mediaId);

        if (media == null)
            return false;

        // For now, if it's in any collection, it's not safe to delete

        return true;
    }

    public async Task DeleteMediaAsync(long mediaId)
    {
        var media = await dbContext.MediaFiles.FirstOrDefaultAsync(m => m.Id == mediaId);
        if (media == null || media.IsDeleted)
            return;

        media.IsDeleted = true;
        media.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyMediaUpdated(mediaId);
        logger.LogInformation("Deleted media file {MediaId}", mediaId);
    }

    public async Task RestoreMediaAsync(long mediaId)
    {
        var media = await dbContext.MediaFiles
                        .IgnoreQueryFilters()
                        .FirstOrDefaultAsync(m => m.Id == mediaId) ??
                    throw new ArgumentException("Media file not found");

        if (!media.IsDeleted)
            return;

        logger.LogInformation("Restoring media file {Id}", mediaId);
        media.IsDeleted = false;
        media.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyMediaUpdated(mediaId);
    }

    public async Task PurgeMediaAsync(long mediaId)
    {
        var media = await dbContext.MediaFiles.FindAsync(mediaId) ?? throw new ArgumentException("Media not found");
        if (!media.IsDeleted)
            throw new InvalidOperationException("Cannot purge non-deleted media");

        var settings = await GetAppSettingsAsync();
        var baseStorage = await MediaImportHandler.GetBaseMediaFolder(this, dataFolderService, settings);

        // Delete physical files
        mediaProcessingService.NotifyMediaFileChanged(media, baseStorage);

        var originalPath = Path.Join(baseStorage, media.PathRelativeToStorage());
        if (File.Exists(originalPath))
        {
            try
            {
                File.Delete(originalPath);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Failed to delete original media file during purge");
            }
        }
        else
        {
            logger.LogWarning("Original media file {Path} does not exist (when purging)", originalPath);
        }

        var croppedPath = Path.Join(baseStorage, media.CroppedPathRelativeToStorage());
        if (File.Exists(croppedPath))
        {
            try
            {
                File.Delete(croppedPath);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Failed to delete physical cropped media file {Path}", croppedPath);
            }
        }

        dbContext.MediaFiles.Remove(media);
        await SaveAsync();
        await updateNotifier.NotifyMediaUpdated(mediaId);
        logger.LogInformation("Purged media file {MediaId}", mediaId);
    }

    public async Task<List<MediaFile>> GetDeletedMediaAsync(int limit, int offset = 0)
    {
        return await dbContext.MediaFiles
            .IgnoreQueryFilters()
            .Where(m => m.IsDeleted)
            .OrderByDescending(m => m.UpdatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<List<MediaFolder>> GetDeletedMediaFoldersAsync(int limit)
    {
        return await dbContext.MediaFolders
            .IgnoreQueryFilters()
            .Where(f => f.IsDeleted)
            .OrderByDescending(f => f.UpdatedAt)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<List<Collection>> GetDeletedCollectionsAsync(int limit)
    {
        return await dbContext.Collections
            .IgnoreQueryFilters()
            .Where(c => c.IsDeleted)
            .OrderByDescending(c => c.UpdatedAt)
            .Take(limit)
            .ToListAsync();
    }

    async Task<List<MediaFileDTO>> IClientDatabaseService.GetDeletedMediaAsync(int limit, int offset)
    {
        var media = await GetDeletedMediaAsync(limit, offset);
        return media.ConvertToDTO<MediaFile, MediaFileDTO>();
    }

    async Task<List<MediaFolderDTO>> IClientDatabaseService.GetDeletedMediaFoldersAsync(int limit)
    {
        var folders = await GetDeletedMediaFoldersAsync(limit);
        return folders.ConvertToDTO<MediaFolder, MediaFolderDTO>();
    }

    async Task<List<CollectionDTO>> IClientDatabaseService.GetDeletedCollectionsAsync(int limit)
    {
        var collections = await GetDeletedCollectionsAsync(limit);
        return collections.ConvertToDTO<Collection, CollectionDTO>();
    }

    public async Task<List<MediaFile>> GetMediaFileSiblingsAsync(long mediaId)
    {
        var collectionIds = await GetMediaCollectionsAsync(mediaId);

        return await dbContext.Set<CollectionItem>()
            .Where(ci => collectionIds.Contains(ci.CollectionId) && ci.MediaFileId != mediaId)
            .Select(ci => ci.MediaFile)
            .Distinct()
            .ToListAsync();
    }

    async Task<List<MediaFileDTO>> IClientDatabaseService.GetMediaFileSiblingsAsync(long mediaId)
    {
        return (await GetMediaFileSiblingsAsync(mediaId)).ConvertToDTO<MediaFile, MediaFileDTO>();
    }

    public async Task<MediaFileDTO> CreateMediaFileAsync(MediaFileDTO mediaFile, long collectionId)
    {
        var newMedia = new MediaFile(mediaFile.OriginalFileName, mediaFile.Hash)
        {
            MediaType = mediaFile.MediaType,
            Width = mediaFile.Width,
            Height = mediaFile.Height,
            FrameCount = mediaFile.FrameCount,
            FramesPerSecond = mediaFile.FramesPerSecond,
            ParentMediaId = mediaFile.ParentMediaId
        };

        var result = await CreateMediaAsync(newMedia, collectionId);
        return result.GetDTO();
    }

    public async Task SaveMediaFileAsync(MediaFileDTO media)
    {
        var existing = await dbContext.MediaFiles.FindAsync(media.Id) ??
                       throw new ArgumentException("Media not found");

        existing.IsDeleted = media.IsDeleted;
        existing.CropLeft = media.CropLeft;
        existing.CropTop = media.CropTop;
        existing.CropRight = media.CropRight;
        existing.CropBottom = media.CropBottom;
        existing.UpdatedAt = DateTime.UtcNow;

        await SaveAsync();
        logger.LogInformation("Updated media file {MediaId}", media.Id);
    }

    public async Task<List<MediaFolder>> GetMediaFoldersAsync(long? limitToParent)
    {
        if (limitToParent != null)
        {
            return await dbContext.MediaFolders.Where(f => f.Parents.Any(p => p.Id == limitToParent)).ToListAsync();
        }

        return await dbContext.MediaFolders.Where(f => !f.Parents.Any()).ToListAsync();
    }

    public async Task<MediaFolder?> GetMediaFolderAsync(long id)
    {
        return await dbContext.MediaFolders.Include(f => f.Parents).FirstOrDefaultAsync(f => f.Id == id);
    }

    public async Task<MediaFolder?> GetMediaFolderAsync(string name, long? parentFolderId)
    {
        if (parentFolderId == null)
        {
            // Note this is not even in the root folder, so this is kind of invalid data if this finds anything
            return await dbContext.MediaFolders.FirstOrDefaultAsync(f =>
                f.Name == name && !f.Parents.Any());
        }

        return await dbContext.MediaFolders.FirstOrDefaultAsync(f =>
            f.Name == name && f.Parents.Any(p => p.Id == parentFolderId));
    }

    public async Task SaveMediaFolderAsync(MediaFolder folder)
    {
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
    }

    public async Task<MediaFolder?> GetMediaFolderFromPathAsync(string path)
    {
        return await MediaFolder.GetOrCreateAtPath(path.TrimEnd(), this, false);
    }

    public async Task<Tuple<List<CollectionDTO>, int>> GetFolderCollections(long folderId, int page, int pageSize)
    {
        var query = dbContext.Collections.Where(c => c.Folders.Any(f => f.Id == folderId));
        var total = await query.CountAsync();
        var items = await query.OrderBy(c => c.Name)
            .Skip(page * pageSize)
            .Take(pageSize)
            .Include(c => c.Folders)
            .Select(c => c.GetDTO())
            .ToListAsync();

        return new Tuple<List<CollectionDTO>, int>(items, total);
    }

    public async Task<List<string>> SearchUploadTargetNamesAsync(string search, int limit = 100)
    {
        var searchLower = search.Trim().ToLowerInvariant();

        var sectionNames = dbContext.UploadSections
            .Where(section => section.NameLowercase.Contains(searchLower))
            .Select(section => section.Name);
        var collectionNames = dbContext.Collections
            .Where(collection => collection.NameLowerCase.Contains(searchLower))
            .Select(collection => collection.Name);

        // TODO: investigate if this builds a single DB query or not
        return await GetBestNameMatchesAsync(sectionNames.Concat(collectionNames).Distinct(), search, limit);
    }

    public async Task<List<string>> SearchCollectionNamesAsync(string search, int limit = 100)
    {
        var searchLower = search.Trim().ToLowerInvariant();

        return await GetBestNameMatchesAsync(dbContext.Collections
            .Where(collection => collection.NameLowerCase.Contains(searchLower))
            .Select(collection => collection.Name), search, limit);
    }

    public async Task<Tuple<List<MediaFileDTO>, int>> GetCollectionContents(long collectionId, int page, int pageSize,
        CollectionSortColumn sortColumn = CollectionSortColumn.CollectionOrder,
        SortDirection sortDirection = SortDirection.Ascending, string? search = null)
    {
        var query = dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var searchLower = search.ToLowerInvariant();
            query = query.Where(ci => ci.MediaFile.NameLowerCase.Contains(searchLower));
        }

        var total = await query.CountAsync();

        IQueryable<CollectionItem> sortedQuery = sortColumn switch
        {
            CollectionSortColumn.Name => sortDirection == SortDirection.Ascending
                ? query.OrderBy(ci => ci.MediaFile.NameLowerCase)
                : query.OrderByDescending(ci => ci.MediaFile.NameLowerCase),
            CollectionSortColumn.ImportedAt => sortDirection == SortDirection.Ascending
                ? query.OrderBy(ci => ci.MediaFile.ImportedAt)
                : query.OrderByDescending(ci => ci.MediaFile.ImportedAt),
            CollectionSortColumn.LastViewed => sortDirection == SortDirection.Ascending
                ? query.OrderBy(ci => ci.MediaFile.LastViewed)
                : query.OrderByDescending(ci => ci.MediaFile.LastViewed),
            _ => sortDirection == SortDirection.Ascending
                ? query.OrderBy(ci => ci.SequenceNumber)
                : query.OrderByDescending(ci => ci.SequenceNumber),
        };

        var items = await sortedQuery
            .Skip(page * pageSize)
            .Take(pageSize)
            .Select(ci => ci.MediaFile.GetDTO())
            .ToListAsync();

        return new Tuple<List<MediaFileDTO>, int>(items, total);
    }

    public async Task<List<MediaFile>> GetCollectionContents(long collectionId)
    {
        return await dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId)
            .OrderBy(ci => ci.SequenceNumber)
            .Select(ci => ci.MediaFile)
            .ToListAsync();
    }

    public async Task<CollectionBrowseInfoDTO> GetCollectionBrowseInfoAsync(long collectionId, long? mediaId = null)
    {
        var query = dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId);
        var count = await query.CountAsync();
        int? index = null;

        if (mediaId.HasValue)
        {
            var currentItem = await query
                .Where(item => item.MediaFileId == mediaId.Value)
                .Select(item => new
                {
                    item.SequenceNumber,
                    item.MediaFileId,
                })
                .FirstOrDefaultAsync();
            if (currentItem != null)
            {
                // Count actual rows before this item. Sequence numbers can have gaps after deletions.
                index = await query.CountAsync(item =>
                    item.SequenceNumber < currentItem.SequenceNumber ||
                    item.SequenceNumber == currentItem.SequenceNumber && item.MediaFileId < currentItem.MediaFileId);
            }
        }

        return new CollectionBrowseInfoDTO
        {
            Count = count,
            Index = index,
        };
    }

    public async Task<MediaFileDTO?> GetCollectionMediaAtIndexAsync(long collectionId, int index)
    {
        if (index < 0)
            return null;

        return await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId)
            .OrderBy(item => item.SequenceNumber)
            .ThenBy(item => item.MediaFileId)
            .Skip(index)
            .Select(item => item.MediaFile.GetDTO())
            .FirstOrDefaultAsync();
    }

    async Task<List<MediaFileDTO>> IClientDatabaseService.GetCollectionContents(long collectionId)
    {
        return (await GetCollectionContents(collectionId)).ConvertToDTO<MediaFile, MediaFileDTO>();
    }

    Task<CollectionBrowseInfoDTO> IClientDatabaseService.GetCollectionBrowseInfoAsync(long collectionId,
        long? mediaId) => GetCollectionBrowseInfoAsync(collectionId, mediaId);

    Task<MediaFileDTO?> IClientDatabaseService.GetCollectionMediaAtIndexAsync(long collectionId, int index) =>
        GetCollectionMediaAtIndexAsync(collectionId, index);

    public async Task<List<Collection>> GetCollectionsInFolderAsync(long folderId)
    {
        return await dbContext.Collections.Where(c => c.Folders.Any(f => f.Id == folderId)).ToListAsync();
    }

    public async Task<Collection?> GetCollectionByNameAsync(string name)
    {
        var lowercaseName = name.Trim().ToLowerInvariant();
        return await dbContext.Collections.FirstOrDefaultAsync(c => c.NameLowerCase == lowercaseName);
    }

    public async Task<Collection?> GetCollectionAsync(long id)
    {
        return await dbContext.Collections.Include(c => c.Folders).FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<MediaFile?> GetCollectionPreviewMediaAsync(long collectionId)
    {
        var collection = await dbContext.Collections.FirstOrDefaultAsync(c => c.Id == collectionId);
        if (collection == null)
            return null;

        if (collection.PreviewMediaId is { } previewMediaId)
        {
            return await dbContext.MediaFiles.FirstOrDefaultAsync(m => m.Id == previewMediaId);
        }

        return await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId)
            .OrderBy(item => item.SequenceNumber)
            .Select(item => item.MediaFile)
            .FirstOrDefaultAsync();
    }

    public async Task SaveCollectionAsync(Collection collection)
    {
        await SaveAsync();
        await updateNotifier.NotifyCollectionUpdated(collection.Id);
        logger.LogInformation("Updated collection '{CollectionName}' ({CollectionId})", collection.Name,
            collection.Id);
    }

    public async Task DeleteMediaFolderAsync(long folderId)
    {
        var folder = await dbContext.MediaFolders.FindAsync(folderId) ??
                     throw new ArgumentException("Folder not found");
        folder.IsDeleted = true;
        folder.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation("Deleted media folder '{FolderName}' ({FolderId})", folder.Name, folder.Id);
    }

    public async Task RestoreMediaFolderAsync(long folderId)
    {
        var folder = await dbContext.MediaFolders
                         .IgnoreQueryFilters()
                         .FirstOrDefaultAsync(f => f.Id == folderId) ??
                     throw new ArgumentException("Folder not found");
        folder.IsDeleted = false;
        folder.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();
        logger.LogInformation("Restored media folder '{FolderName}' ({FolderId})", folder.Name, folder.Id);
    }

    public async Task PurgeMediaFolderAsync(long folderId)
    {
        if (folderId == MediaFolder.RootFolderId)
            throw new InvalidOperationException("The root folder cannot be purged");

        var folder = await dbContext.MediaFolders
                         .IgnoreQueryFilters()
                         .FirstOrDefaultAsync(f => f.Id == folderId) ??
                     throw new ArgumentException("Folder not found");
        if (!folder.IsDeleted)
            throw new InvalidOperationException("Cannot purge non-deleted folder");

        // Things that are only in this folder would otherwise not be in any folder
        var collectionsToMove = await dbContext.Collections
            .IgnoreQueryFilters()
            .Where(c => c.Folders.Any(f => f.Id == folderId) && c.Folders.All(f => f.Id == folderId))
            .ToListAsync();
        var foldersToMove = await dbContext.MediaFolders
            .IgnoreQueryFilters()
            .Where(s => s.Parents.Any(f => f.Id == folderId) && s.Parents.All(f => f.Id == folderId))
            .ToListAsync();

        if (collectionsToMove.Count > 0 || foldersToMove.Count > 0)
        {
            var root = await dbContext.MediaFolders.FindAsync(MediaFolder.RootFolderId) ??
                       throw new InvalidOperationException("Root folder not found");

            foreach (var collection in collectionsToMove)
                collection.Folders.Add(root);

            foreach (var subFolder in foldersToMove)
                subFolder.Parents.Add(root);
        }

        dbContext.MediaFolders.Remove(folder);
        await SaveAsync();
        await updateNotifier.NotifyMediaFoldersUpdated();

        if (collectionsToMove.Count > 0)
            await updateNotifier.NotifyMediaFolderContentsUpdated(MediaFolder.RootFolderId);

        logger.LogInformation("Purged media folder '{FolderName}' ({FolderId})", folder.Name, folder.Id);
    }

    public async Task DeleteCollectionAsync(long collectionId)
    {
        if (collectionId == Collection.UncategorizedCollectionId)
            throw new InvalidOperationException("The Uncategorized collection cannot be deleted");

        var collection =
            await dbContext.Collections.IgnoreQueryFilters().Include(c => c.Folders)
                .FirstOrDefaultAsync(c => c.Id == collectionId) ??
            throw new ArgumentException("Collection not found");
        collection.IsDeleted = true;
        collection.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        foreach (var folder in collection.Folders)
        {
            await updateNotifier.NotifyMediaFolderContentsUpdated(folder.Id);
        }

        await updateNotifier.NotifyCollectionUpdated(collection.Id);
        logger.LogInformation("Deleted collection '{CollectionName}' ({CollectionId})", collection.Name,
            collection.Id);
    }

    public async Task<int> GetCollectionOrphanedMediaCountAsync(long collectionId)
    {
        if (collectionId == Collection.UncategorizedCollectionId)
            return 0;

        var mediaIds = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId)
            .Select(item => item.MediaFileId)
            .Distinct()
            .ToListAsync();
        var mediaInOtherCollections = await dbContext.Set<CollectionItem>()
            .Where(item => mediaIds.Contains(item.MediaFileId) && item.CollectionId != collectionId)
            .Select(item => item.MediaFileId)
            .Distinct()
            .ToListAsync();
        return mediaIds.Except(mediaInOtherCollections).Count();
    }

    public async Task<CollectionMediaRemovalResult> DeleteCollectionAndImagesAsync(long collectionId)
    {
        if (collectionId == Collection.UncategorizedCollectionId)
            throw new InvalidOperationException("The Uncategorized collection cannot be deleted");

        var collection = await dbContext.Collections.Include(item => item.Folders)
                             .FirstOrDefaultAsync(item => item.Id == collectionId) ??
                         throw new ArgumentException("Collection not found");
        var items = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId)
            .ToListAsync();
        var mediaIds = items.Select(item => item.MediaFileId).Distinct().ToList();
        var mediaFiles = await dbContext.MediaFiles
            .Where(media => mediaIds.Contains(media.Id) && !media.IsDeleted)
            .ToListAsync();
        collection.IsDeleted = true;
        collection.UpdatedAt = DateTime.UtcNow;
        foreach (var media in mediaFiles)
        {
            media.IsDeleted = true;
            media.UpdatedAt = DateTime.UtcNow;
        }

        await SaveAsync();
        foreach (var folder in collection.Folders)
            await updateNotifier.NotifyMediaFolderContentsUpdated(folder.Id);
        foreach (var media in mediaFiles)
            await updateNotifier.NotifyMediaUpdated(media.Id);

        await updateNotifier.NotifyCollectionUpdated(collection.Id);
        logger.LogInformation("Deleted collection '{CollectionName}' ({CollectionId}) and {MediaCount} media files",
            collection.Name, collection.Id, mediaFiles.Count);

        return new CollectionMediaRemovalResult
        {
            CollectionId = collectionId,
            RemovedItems = items.Select(item => new CollectionMediaRemovalItem
            {
                MediaId = item.MediaFileId,
                SequenceNumber = item.SequenceNumber,
            }).ToList(),
            DeletedMediaIds = mediaFiles.Select(media => media.Id).ToList(),
            CollectionWasDeleted = true,
        };
    }

    public async Task DeleteCollectionAsync(Collection collection)
    {
        await DeleteCollectionAsync(collection.Id);
    }

    public async Task RestoreCollectionAsync(long collectionId)
    {
        var collection =
            await dbContext.Collections.IgnoreQueryFilters().Include(c => c.Folders)
                .FirstOrDefaultAsync(c => c.Id == collectionId) ??
            throw new ArgumentException("Collection not found");
        collection.IsDeleted = false;
        collection.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        foreach (var folder in collection.Folders)
        {
            await updateNotifier.NotifyMediaFolderContentsUpdated(folder.Id);
        }

        await updateNotifier.NotifyCollectionUpdated(collection.Id);
        logger.LogInformation("Restored collection '{CollectionName}' ({CollectionId})", collection.Name,
            collection.Id);
    }

    public async Task PurgeCollectionAsync(long collectionId)
    {
        var collection =
            await dbContext.Collections.IgnoreQueryFilters().Include(c => c.Folders)
                .FirstOrDefaultAsync(c => c.Id == collectionId) ??
            throw new ArgumentException("Collection not found");
        if (!collection.IsDeleted)
            throw new InvalidOperationException("Cannot purge non-deleted collection");

        var folderIds = collection.Folders.Select(f => f.Id).ToList();
        var activeMediaIds = await dbContext.Set<CollectionItem>()
            .IgnoreQueryFilters()
            .Where(item => item.CollectionId == collectionId && !item.MediaFile.IsDeleted)
            .Select(item => item.MediaFileId)
            .ToListAsync();
        var existingUncategorizedMediaIds = await dbContext.Set<CollectionItem>()
            .Where(item => activeMediaIds.Contains(item.MediaFileId) &&
                           item.CollectionId == Collection.UncategorizedCollectionId)
            .Select(item => item.MediaFileId)
            .ToHashSetAsync();
        var mediaToCategorize = activeMediaIds.Except(existingUncategorizedMediaIds).ToList();
        if (mediaToCategorize.Count > 0)
        {
            var sequenceNumbers = await GetAvailableCollectionSequenceNumbersAsync(
                Collection.UncategorizedCollectionId, mediaToCategorize.Count);
            dbContext.Set<CollectionItem>().AddRange(mediaToCategorize.Select((mediaId, index) => new CollectionItem
            {
                CollectionId = Collection.UncategorizedCollectionId,
                MediaFileId = mediaId,
                SequenceNumber = sequenceNumbers[index],
            }));
        }

        dbContext.Collections.Remove(collection);
        await SaveAsync();

        foreach (var folderId in folderIds)
        {
            await updateNotifier.NotifyMediaFolderContentsUpdated(folderId);
        }

        await updateNotifier.NotifyCollectionUpdated(collection.Id);

        if (mediaToCategorize.Count > 0)
            await updateNotifier.NotifyCollectionContentsUpdated(Collection.UncategorizedCollectionId);

        logger.LogInformation(
            "Purged collection '{CollectionName}' ({CollectionId}) and re-categorized {MediaCount} media files",
            collection.Name, collection.Id, mediaToCategorize.Count);
    }

    public async Task<MediaFile?> GetMediaByHashAsync(string hash)
    {
        return await dbContext.MediaFiles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(m => m.Hash == hash);
    }

    public async Task<MediaFile?> GetMediaByIdAsync(long id)
    {
        return await dbContext.MediaFiles.FindAsync(id);
    }

    public async Task<MediaFile?> GetMediaByIdIncludingDeletedAsync(long id)
    {
        return await dbContext.MediaFiles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(media => media.Id == id);
    }

    public async Task<List<long>> GetAllMediaFileIdsAsync()
    {
        return await dbContext.MediaFiles.Select(m => m.Id).ToListAsync();
    }

    public async Task<List<long>> GetOrphanedMediaFilesAsync()
    {
        return await dbContext.MediaFiles
            .Where(m => !m.InCollections.Any() && !m.InUploadSections.Any())
            .Select(m => m.Id)
            .ToListAsync();
    }

    public async Task<List<Collection>> GetOrphanedCollectionsAsync()
    {
        return await dbContext.Collections
            .Include(c => c.Folders)
            .Where(c => !c.Folders.Any())
            .ToListAsync();
    }

    public async Task<List<MediaFolder>> GetOrphanedMediaFoldersAsync()
    {
        return await dbContext.MediaFolders
            .Include(f => f.Parents)
            .Where(f => f.Id != MediaFolder.RootFolderId && !f.Parents.Any())
            .ToListAsync();
    }

    public async Task<int> GetNextCollectionSequenceNumberAsync(long collectionId)
    {
        // Important to ignore query filters as we use soft-delete in this app!
        return await dbContext.Set<CollectionItem>()
            .IgnoreQueryFilters()
            .Where(ci => ci.CollectionId == collectionId)
            .OrderByDescending(ci => ci.SequenceNumber)
            .Select(ci => ci.SequenceNumber)
            .FirstOrDefaultAsync() + 1;
    }

    public async Task SaveMediaFileAsync(MediaFile mediaFile)
    {
        await SaveAsync();
        await updateNotifier.NotifyMediaUpdated(mediaFile.Id);
        logger.LogInformation("Updated media file {MediaId}", mediaFile.Id);
    }

    public async Task<UploadSection> GetOrCreateUploadSectionAsync(string? sectionName)
    {
        if (string.IsNullOrWhiteSpace(sectionName))
        {
            var selected = await dbContext.UploadSections.FirstOrDefaultAsync(s => s.Selected);
            if (selected != null)
                return selected;

            // An empty section name means "the active section". If there is no active section,
            // always create a new section so media sent after unselecting an import cannot be
            // mixed into an older unnamed section.
            sectionName = "";
        }
        else
        {
            sectionName = sectionName.Trim();
            var lowercase = sectionName.ToLowerInvariant();
            var existing = await dbContext.UploadSections.FirstOrDefaultAsync(s => s.NameLowercase == lowercase);

            if (existing != null)
                return existing;
        }

        // Insert at the start
        var minIndex = await dbContext.UploadSections
            .OrderBy(s => s.DisplayIndex)
            .Select(s => s.DisplayIndex)
            .FirstOrDefaultAsync();

        var newSection = new UploadSection(sectionName)
        {
            DisplayIndex = minIndex - 1,

            // And auto-select if nothing is selected
            Selected = !await dbContext.UploadSections.AnyAsync(s => s.Selected),
        };

        await dbContext.UploadSections.AddAsync(newSection);
        await SaveAsync();
        await updateNotifier.NotifyUploadSectionsUpdated();
        _ = NotifyUploadSectionContentsUpdatedAfterDelayAsync(newSection.Id);
        logger.LogInformation("Created upload section '{SectionName}' ({SectionId})", newSection.Name,
            newSection.Id);

        return newSection;
    }

    public async Task<List<UploadSection>> GetUploadSectionsAsync()
    {
        return await dbContext.UploadSections
            .Include(section => section.Items)
            .ThenInclude(item => item.MediaFile)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.Tag)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.Modifiers)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.CombinedWith)
            .ThenInclude(tag => tag!.Tag)
            .OrderBy(section => section.DisplayIndex)
            .AsSplitQuery()
            .ToListAsync();
    }

    public async Task<List<RecentImportSectionDTO>> GetRecentImportSectionsAsync()
    {
        var activeNames = await dbContext.UploadSections
            .OrderBy(section => section.DisplayIndex)
            .Select(section => section.Name)
            .ToListAsync();
        var historicalSections = await dbContext.RecentImportSections
            .OrderByDescending(section => section.LastUsed)
            .ToListAsync();

        var result = new List<RecentImportSectionDTO>(activeNames.Count + historicalSections.Count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in activeNames)
        {
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
                continue;

            result.Add(new RecentImportSectionDTO
            {
                Name = name,
                IsActive = true,
            });
        }

        foreach (var section in historicalSections)
        {
            if (!names.Add(section.Name))
                continue;

            result.Add(new RecentImportSectionDTO
            {
                Name = section.Name,
                LastUsed = section.LastUsed,
            });
        }

        return result;
    }

    public async Task DeleteUploadSectionAsync(long sectionId)
    {
        var section = await dbContext.UploadSections.FindAsync(sectionId)
                      ?? throw new ArgumentException("Section not found");
        var wasActive = section.Selected;

        dbContext.UploadSections.Remove(section);
        await SaveAsync();

        if (wasActive)
            await updateNotifier.NotifyUploadSectionActiveChanged(null);
        await updateNotifier.NotifyUploadSectionsUpdated();
        logger.LogInformation("Deleted upload section '{Name}' ({SectionId})", section.Name, sectionId);
    }

    public async Task<UploadSection?> GetUploadSectionAsync(long sectionId)
    {
        return await dbContext.UploadSections
            .Include(section => section.Items)
            .ThenInclude(item => item.MediaFile)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.Tag)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.Modifiers)
            .Include(section => section.AppliedTags)
            .ThenInclude(tag => tag.CombinedWith)
            .ThenInclude(tag => tag!.Tag)
            .AsSplitQuery()
            .FirstOrDefaultAsync(section => section.Id == sectionId);
    }

    public async Task<UploadSection> CloneUploadSectionAsync(long sectionId)
    {
        var section = await GetUploadSectionAsync(sectionId) ?? throw new ArgumentException("Section not found");
        var minimumDisplayIndex = await dbContext.UploadSections
            .Select(uploadSection => uploadSection.DisplayIndex)
            .DefaultIfEmpty()
            .MinAsync();
        var clonedSection = new UploadSection(section.Name)
        {
            KeepTarget = section.KeepTarget,
            DisplayIndex = minimumDisplayIndex - 1,
            Selected = section.Selected,
            TargetFolderId = section.TargetFolderId,
            RemoveAfterImport = section.RemoveAfterImport,
            PreventFullImport = section.PreventFullImport,
            AppliedTags = section.AppliedTags.ToList(),
            Items = section.Items.Select(item => new UploadSectionItem
            {
                MediaFileId = item.MediaFileId,
                MediaFile = item.MediaFile,
                Index = item.Index,
            }).ToList(),
        };

        if (section.Selected)
            section.Selected = false;

        await dbContext.UploadSections.AddAsync(clonedSection);
        await SaveAsync();
        await updateNotifier.NotifyUploadSectionsUpdated();
        if (clonedSection.Selected)
            await updateNotifier.NotifyUploadSectionActiveChanged(clonedSection.Id);

        logger.LogInformation("Cloned upload section '{SourceName}' ({SourceId}) to '{Name}' ({Id})",
            section.Name, section.Id, clonedSection.Name, clonedSection.Id);
        return clonedSection;
    }

    public async Task SaveUploadSectionAsync(UploadSection section)
    {
        section.Name = section.Name.Trim();
        var targetCollection = await GetCollectionByNameAsync(section.Name);
        if (targetCollection != null)
            section.Name = targetCollection.Name;
        section.UpdatedAt = DateTime.UtcNow;

        await SaveAsync();
        await updateNotifier.NotifyUploadSectionUpdated(section.Id);
        logger.LogDebug("Updated upload section '{SectionName}' ({SectionId})", section.Name, section.Id);
    }

    public async Task RemoveMediaFromUploadSectionAsync(long sectionId, List<long> mediaIds)
    {
        var items = await dbContext.UploadSectionItems
            .Where(item => item.UploadSectionId == sectionId && mediaIds.Contains(item.MediaFileId))
            .ToListAsync();
        dbContext.UploadSectionItems.RemoveRange(items);

        await SaveAsync();
        await updateNotifier.NotifyUploadSectionContentsUpdated(sectionId);
        logger.LogInformation("Removed {ItemCount} items from upload section {SectionId}", items.Count, sectionId);
    }

    public async Task ReorderUploadSectionAsync(long sectionId, List<long> mediaIds)
    {
        var items = await dbContext.UploadSectionItems
            .Where(item => item.UploadSectionId == sectionId)
            .IgnoreQueryFilters()
            .ToListAsync();
        var itemsById = items.ToDictionary(item => item.MediaFileId);

        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        // Move every item to a temporary range first so the unique index constraint cannot collide
        // while the final order is being applied. Keep the original relative order for leftovers.
        foreach (var item in items)
            item.Index += items.Count;
        await SaveAsync();

        var nextIndex = 0;
        foreach (var mediaId in mediaIds.Distinct())
        {
            if (itemsById.Remove(mediaId, out var item))
                item.Index = nextIndex++;
        }

        foreach (var item in itemsById.Values.OrderBy(item => item.Index))
            item.Index = nextIndex++;

        await SaveAsync();
        await transaction.CommitAsync();
        await updateNotifier.NotifyUploadSectionContentsUpdated(sectionId);
        logger.LogInformation("Reordered {ItemCount} items in upload section {SectionId}", items.Count, sectionId);
    }

    public async Task SetUploadSectionActiveAsync(long? sectionId)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        var sections = await dbContext.UploadSections.ToListAsync();
        var previousActiveSection = sections.FirstOrDefault(section => section.Selected);
        var activeSection = sectionId.HasValue
            ? sections.FirstOrDefault(section => section.Id == sectionId.Value)
            : null;
        if (sectionId.HasValue && activeSection == null)
            throw new ArgumentException("Upload section not found", nameof(sectionId));

        // SQLite checks the unique partial index after each UPDATE. Clear the old active
        // section in a separate statement before activating the new one, while keeping both
        // statements in one transaction so clients never observe the intermediate state.
        foreach (var section in sections)
            section.Selected = false;
        await SaveAsync();

        if (activeSection != null)
        {
            activeSection.Selected = true;
            await SaveAsync();
        }

        await transaction.CommitAsync();

        if (previousActiveSection?.Id != activeSection?.Id)
        {
            await updateNotifier.NotifyUploadSectionActiveChanged(activeSection?.Id);
            logger.LogInformation(
                "Changed active upload section from '{PreviousSectionName}' ({PreviousSectionId}) to " +
                "'{SectionName}' ({SectionId})", previousActiveSection?.Name ?? "<none>",
                previousActiveSection?.Id, activeSection?.Name ?? "<none>", activeSection?.Id);
        }
    }

    public async Task<UploadSectionImportResultDTO> ImportUploadSectionAsync(long sectionId, List<long>? mediaIds)
    {
        var section = await dbContext.UploadSections
            .Include(item => item.Items)
            .Include(item => item.AppliedTags)
            .ThenInclude(tag => tag.Modifiers)
            .Include(item => item.AppliedTags)
            .ThenInclude(tag => tag.Tag)
            .Include(item => item.AppliedTags)
            .ThenInclude(tag => tag.CombinedWith)
            .ThenInclude(tag => tag!.Tag)
            .AsSplitQuery()
            .FirstOrDefaultAsync(item => item.Id == sectionId) ?? throw new ArgumentException("Section not found");
        var selectedIds = section.Items.OrderBy(item => item.Index)
            .Select(item => item.MediaFileId)
            .Where(id => mediaIds == null || mediaIds.Contains(id))
            .Distinct()
            .ToList();
        if (selectedIds.Count == 0)
            return new UploadSectionImportResultDTO { CollectionName = section.Name };

        logger.LogInformation("Trying to import {ItemCount} items from upload section '{SectionName}' ({SectionId})",
            selectedIds.Count, section.Name, section.Id);

        var targetCollectionName = section.Name.Trim();
        var targetFolderApplied = section.TargetFolderId != MediaFolder.RootFolderId;

        // Disallow creating collections with no name
        if (string.IsNullOrWhiteSpace(targetCollectionName))
            throw new ArgumentException("Section name cannot be empty or whitespace");

        var collection = await GetCollectionByNameAsync(targetCollectionName);
        if (collection == null)
        {
            // This will throw if the name is empty or whitespace
            collection = new Collection(targetCollectionName);
            await dbContext.Collections.AddAsync(collection);
            await SaveAsync();
            await AddCollectionToFolder(collection.Id, section.TargetFolderId);
        }
        else
        {
            section.Name = collection.Name;

            // Collections are globally unique, but a collection can be linked to multiple folders.
            // Ensure an existing collection is linked to the selected non-root target folder too.
            if (section.TargetFolderId != MediaFolder.RootFolderId)
                await AddCollectionToFolder(collection.Id, section.TargetFolderId);
        }

        await AddRecentImportSectionAsync(section.Name);

        var nextSequence = await GetNextCollectionSequenceNumberAsync(collection.Id);
        var existingMediaCount = await dbContext.Set<CollectionItem>()
            .CountAsync(item => item.CollectionId == collection.Id && selectedIds.Contains(item.MediaFileId));
        var importedCount = selectedIds.Count - existingMediaCount;
        await AddMediaToCollection(selectedIds, collection.Id, nextSequence);

        await dbContext.Entry(collection).Collection(item => item.AppliedTags).LoadAsync();
        foreach (var sectionTag in section.AppliedTags)
        {
            var storedTag = await GetOrCreateAppliedTagAsync(sectionTag.GetDTO());
            if (collection.AppliedTags.Any(collectionTag => collectionTag.Id == storedTag.Id))
                continue;

            collection.AppliedTags.Add(storedTag);

            // A bit of expensive call, but we want a full record of the applied tags
            logger.LogInformation("Applying new tag ({Name}) on import to collection '{CollectionName}'",
                AppliedTagText.ToText(storedTag.GetDTO()), collection.Name);
        }

        // Clear these to let the user keep importing stuff without accidentally putting tags all over
        section.AppliedTags.Clear();

        // Need to remove items first to detect when things become blank
        var itemsRemoved = 0;
        if (section.RemoveAfterImport)
        {
            var items = section.Items.Where(item => selectedIds.Contains(item.MediaFileId)).ToList();
            itemsRemoved = items.Count;
            dbContext.UploadSectionItems.RemoveRange(items);
        }

        // The removed items are still present in the database until SaveAsync is called, so checking
        // the database here would incorrectly keep a section that just had its last items imported.
        var hasRemainingItems = section.Items.Any(item => !selectedIds.Contains(item.MediaFileId));
        if (!section.KeepTarget && section.RemoveAfterImport && !hasRemainingItems)
        {
            dbContext.UploadSections.Remove(section);
            await SaveAsync();
            await updateNotifier.NotifyUploadSectionsUpdated();
            logger.LogInformation("Removed empty upload section '{SectionName}' ({SectionId}) after import",
                section.Name, section.Id);
            return new UploadSectionImportResultDTO
            {
                ImportedCount = importedCount,
                CollectionName = collection.Name,
            };
        }

        if (targetFolderApplied)
            section.TargetFolderId = MediaFolder.RootFolderId;

        section.LastImported = DateTime.UtcNow;
        section.BumpUpdatedAtTime();
        var sectionUpdated = true;

        if (section.RemoveAfterImport)
        {
            await SaveAsync();

            if (sectionUpdated)
                await updateNotifier.NotifyUploadSectionUpdated(sectionId);

            // Only notify if we still existed
            await updateNotifier.NotifyUploadSectionContentsUpdated(sectionId);
            logger.LogInformation("Removed {ItemCount} imported items from upload section {SectionId}", itemsRemoved,
                sectionId);
        }
        else if (sectionUpdated)
        {
            await SaveAsync();
            await updateNotifier.NotifyUploadSectionUpdated(sectionId);
        }

        return new UploadSectionImportResultDTO
        {
            ImportedCount = importedCount,
            CollectionName = collection.Name,
        };
    }

    public async Task AddMediaToUploadSectionAsync(long mediaId, long sectionId, int index)
    {
        if (await dbContext.UploadSectionItems.AnyAsync(item => item.MediaFileId == mediaId &&
                                                                item.UploadSectionId == sectionId))
        {
            return;
        }

        if (await dbContext.UploadSectionItems.AnyAsync(item => item.UploadSectionId == sectionId &&
                                                                item.Index == index))
        {
            index = await GetNextUploadSectionIndexAsync(sectionId);
        }

        var item = new UploadSectionItem
        {
            UploadSectionId = sectionId,
            MediaFileId = mediaId,
            Index = index,
        };

        await dbContext.UploadSectionItems.AddAsync(item);

        await SaveAsync();
        await updateNotifier.NotifyUploadSectionContentsUpdated(sectionId);
        logger.LogInformation("Added media {MediaId} to upload section {SectionId}", mediaId, sectionId);
    }

    public async Task AddMediaToActiveUploadSectionAsync(List<long> mediaIds)
    {
        var selectedMediaIds = mediaIds.Distinct().ToList();
        if (selectedMediaIds.Count == 0)
            return;

        var section = await GetOrCreateUploadSectionAsync(null);
        var existingMediaIds = await dbContext.UploadSectionItems
            .Where(item => item.UploadSectionId == section.Id && selectedMediaIds.Contains(item.MediaFileId))
            .Select(item => item.MediaFileId)
            .ToListAsync();
        var mediaIdsToAdd = selectedMediaIds.Except(existingMediaIds).ToList();
        if (mediaIdsToAdd.Count == 0)
            return;

        var nextIndex = await GetNextUploadSectionIndexAsync(section.Id);
        foreach (var mediaId in mediaIdsToAdd)
        {
            await dbContext.UploadSectionItems.AddAsync(new UploadSectionItem
            {
                UploadSectionId = section.Id,
                MediaFileId = mediaId,
                Index = nextIndex++,
            });
        }

        await SaveAsync();
        await updateNotifier.NotifyUploadSectionContentsUpdated(section.Id);
        logger.LogInformation("Added {MediaCount} media items to active upload section {SectionId}",
            mediaIdsToAdd.Count, section.Id);
    }

    public async Task<int> GetNextUploadSectionIndexAsync(long sectionId)
    {
        return await dbContext.UploadSectionItems
            .Where(i => i.UploadSectionId == sectionId)
            .OrderByDescending(i => i.Index)
            .Select(i => i.Index)
            .FirstOrDefaultAsync() + 1;
    }

    public async Task SetMediaTemporaryStatusAsync(long mediaId, bool isTemporary)
    {
        var media =
            await dbContext.MediaFiles.Include(m => m.InCollections).FirstOrDefaultAsync(m => m.Id == mediaId) ??
            throw new ArgumentException("Media not found");

        if (isTemporary)
        {
            if (media.InCollections.Count > 0)
                throw new InvalidOperationException("Cannot mark media as temporary if it is in a collection already");
        }

        media.IsTemporary = isTemporary;
        await SaveAsync();
        logger.LogInformation("Set media {MediaId} temporary status to {IsTemporary}", mediaId, isTemporary);
    }

    public async Task<MediaFile> CreateMediaAsync(MediaFile mediaItem, long collectionId)
    {
        var collection = await dbContext.Collections.FindAsync(collectionId) ??
                         throw new ArgumentException("Collection not found");
        var activeItemCount = await dbContext.Set<CollectionItem>()
            .Where(ci => ci.CollectionId == collectionId && !ci.MediaFile.IsDeleted)
            .CountAsync();
        if ((activeItemCount + 1) % collection.ImageGroupSize != 0)
        {
            throw new InvalidOperationException(
                $"The collection requires images to be added in groups of {collection.ImageGroupSize}.");
        }

        await dbContext.MediaFiles.AddAsync(mediaItem);
        await SaveAsync();

        var sequenceNumber = await GetNextCollectionSequenceNumberAsync(collectionId);

        await AddMediaToCollection([mediaItem.Id], collectionId, sequenceNumber);

        logger.LogInformation("Created media file {MediaId} in collection '{CollectionName}' ({CollectionId})",
            mediaItem.Id, collection.Name, collection.Id);

        return mediaItem;
    }

    public async Task<MediaFile> CreateMediaAsync(MediaFile mediaItem, string? sectionName)
    {
        var section = await GetOrCreateUploadSectionAsync(sectionName);
        return await CreateMediaInUploadSectionAsync(mediaItem, section.Id);
    }

    public async Task<MediaFile> CreateMediaInUploadSectionAsync(MediaFile mediaItem, long sectionId)
    {
        var section = await dbContext.UploadSections.FindAsync(sectionId) ??
                      throw new ArgumentException("Upload section not found", nameof(sectionId));

        await dbContext.MediaFiles.AddAsync(mediaItem);
        await SaveAsync();

        // We are adding a new item so mark the last usage as updated (the following methods will call DB save)
        section.UpdatedAt = DateTime.UtcNow;

        var index = await GetNextUploadSectionIndexAsync(section.Id);

        await AddMediaToUploadSectionAsync(mediaItem.Id, section.Id, index);

        logger.LogInformation("Created media file {MediaId} in upload section '{SectionName}' ({SectionId})",
            mediaItem.Id, section.Name, section.Id);

        return mediaItem;
    }

    public async Task<List<MediaFile>> GetEligibleMediaFilesForPurgeAsync(TimeSpan timeSinceDeletion)
    {
        var cutoffTime = DateTime.UtcNow - timeSinceDeletion;

        return await dbContext.MediaFiles
            .Where(m => m.IsDeleted && m.UpdatedAt <= cutoffTime)
            .ToListAsync();
    }

    public async Task<List<MediaFile>> GetEligibleTemporaryMediaFilesForPurgeAsync(TimeSpan timeSinceUpdate)
    {
        var cutoffTime = DateTime.UtcNow - timeSinceUpdate;

        return await dbContext.MediaFiles
            .IgnoreQueryFilters()
            .Where(media => media.IsTemporary && media.UpdatedAt <= cutoffTime)
            .ToListAsync();
    }

    public async Task<List<Collection>> GetEligibleCollectionsForPurgeAsync(TimeSpan timeSinceDeletion)
    {
        var cutoffTime = DateTime.UtcNow - timeSinceDeletion;
        return await dbContext.Collections
            .IgnoreQueryFilters()
            .Where(collection => collection.IsDeleted && collection.UpdatedAt <= cutoffTime)
            .ToListAsync();
    }

    public async Task<MaintenanceJobRecord?> GetMaintenanceRecord(string name)
    {
        return await dbContext.MaintenanceJobRecords.FindAsync(name);
    }

    public async Task<MaintenanceJobRecord?> GetOldestMaintenanceJobToRun(DateTime afterTime)
    {
        return await dbContext.MaintenanceJobRecords
            .Where(j => j.NextRunAfter <= afterTime)
            .OrderBy(j => j.NextRunAfter)
            .FirstOrDefaultAsync();
    }

    public async Task CreateMaintenanceRecord(MaintenanceJobRecord record)
    {
        await dbContext.MaintenanceJobRecords.AddAsync(record);
        await SaveAsync();
        logger.LogInformation("Created maintenance record '{RecordName}'", record.Name);
    }

    public Task SaveMaintenanceRecord(MaintenanceJobRecord record)
    {
        return SaveAsync();
    }

    public Task DeleteMaintenanceRecord(MaintenanceJobRecord record)
    {
        dbContext.MaintenanceJobRecords.Remove(record);
        logger.LogInformation("Deleted maintenance record '{RecordName}'", record.Name);
        return SaveAsync();
    }

    public Task BeginTransaction()
    {
        return dbContext.Database.BeginTransactionAsync();
    }

    public Task CommitTransaction()
    {
        return dbContext.Database.CommitTransactionAsync();
    }

    public Task RollbackTransaction()
    {
        return dbContext.Database.RollbackTransactionAsync();
    }

    public Task ReloadEntity(MediaFile mediaFile)
    {
        return dbContext.Entry(mediaFile).ReloadAsync();
    }

    public async Task<bool> SetMediaRatingAsync(long mediaId, bool isFavorited, int stars)
    {
        var media = await dbContext.MediaFiles.FindAsync(mediaId) ?? throw new ArgumentException("Media not found");

        if (media.IsFavorited == isFavorited && media.Stars == stars)
            return false;

        media.IsFavorited = isFavorited;
        media.Stars = stars;
        await SaveMediaFileAsync(media);
        return true;
    }

    // Tags
    public async Task<long> CreateTagAsync(string name, TagCategory category)
    {
        var tag = new Tag(NormalizeTagText(name), category);
        if (await dbContext.TagAliases.IgnoreQueryFilters().AnyAsync(alias => alias.Name == tag.Name))
            throw new InvalidOperationException($"A tag alias with the name '{tag.Name}' already exists");

        await dbContext.Tags.AddAsync(tag);
        await SaveAsync();
        await updateNotifier.NotifyTagsUpdated();
        appEvents.NotifyTagCreated(tag.Name, tag.Id);
        logger.LogInformation("Created tag {TagId} '{TagName}'", tag.Id, tag.Name);
        return tag.Id;
    }

    public async Task<long> CreateTagWithDetailsAsync(string name, TagCategory category, string? description,
        IReadOnlyCollection<long> impliedTagIds)
    {
        var tag = new Tag(NormalizeTagText(name), category)
        {
            Description = description,
        };

        // Deleted tags still reserve their name in the unique index
        if (await dbContext.Tags.IgnoreQueryFilters().AnyAsync(existing => existing.Name == tag.Name))
            throw new InvalidOperationException($"A tag with the name '{tag.Name}' already exists");

        if (await dbContext.TagAliases.IgnoreQueryFilters().AnyAsync(alias => alias.Name == tag.Name))
            throw new InvalidOperationException($"A tag alias with the name '{tag.Name}' already exists");

        foreach (var impliedTagId in impliedTagIds.Distinct())
        {
            if (!await dbContext.Tags.AnyAsync(existing => existing.Id == impliedTagId))
                throw new ArgumentException($"Implied tag {impliedTagId} does not exist");

            // The primary tag ID is filled in by EF once the new tag gets its ID
            tag.Implies.Add(new TagImply(0, impliedTagId));
        }

        await dbContext.Tags.AddAsync(tag);
        await SaveAsync();
        await updateNotifier.NotifyTagsUpdated();
        appEvents.NotifyTagCreated(tag.Name, tag.Id);
        logger.LogInformation("Created tag {TagId} '{TagName}' with {ImplyCount} implication(s)", tag.Id, tag.Name,
            tag.Implies.Count);
        return tag.Id;
    }

    public async Task UpdateTagAsync(long id, string? name, string? description, TagCategory? category,
        long? exampleMediaId)
    {
        var tag = await dbContext.Tags.FindAsync(id) ?? throw new ArgumentException("Tag not found");

        if (name != null)
            tag.Name = NormalizeTagText(name);

        if (description != null)
            tag.Description = description;

        if (category != null)
            tag.Category = category.Value;

        if (exampleMediaId != null)
            tag.ExampleMediaId = exampleMediaId == -1 ? null : exampleMediaId;

        await SaveAsync();
        await updateNotifier.NotifyTagUpdated(id);
        appEvents.NotifyTagUpdated(id);
        await updateNotifier.NotifyTagsUpdated();
        logger.LogInformation("Updated tag {TagId}", id);
    }

    public async Task DeleteTagAsync(long id)
    {
        var tag = await dbContext.Tags.FindAsync(id) ?? throw new ArgumentException("Tag not found");
        tag.IsDeleted = true;
        tag.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyTagsUpdated();
        logger.LogInformation("Deleted tag {TagId}", id);
    }

    public async Task MergeTagAsync(long id, long targetTagId)
    {
        if (id == targetTagId)
            throw new ArgumentException("A tag cannot be merged into itself");

        var sourceTag = await dbContext.Tags.IgnoreQueryFilters().FirstOrDefaultAsync(tag => tag.Id == id) ??
                        throw new ArgumentException("Source tag not found");
        var targetTag = await dbContext.Tags.FirstOrDefaultAsync(tag => tag.Id == targetTagId) ??
                        throw new ArgumentException("Target tag not found");

        await using var transaction = await dbContext.Database.BeginTransactionAsync();

        var targetAliases = await dbContext.TagAliases.IgnoreQueryFilters()
            .Where(alias => alias.TagId == targetTagId)
            .Select(alias => alias.Name)
            .ToListAsync();
        var sourceAliases = await dbContext.TagAliases.IgnoreQueryFilters()
            .Where(alias => alias.TagId == id)
            .ToListAsync();
        foreach (var alias in sourceAliases)
        {
            if (alias.Name == targetTag.Name || targetAliases.Contains(alias.Name))
            {
                dbContext.TagAliases.Remove(alias);
            }
            else
            {
                alias.TagId = targetTagId;
            }
        }

        var implications = await dbContext.TagImplies.IgnoreQueryFilters()
            .Where(imply => imply.PrimaryTagId == id || imply.ToApplyTagId == id)
            .ToListAsync();
        var existingImplicationKeys = await dbContext.TagImplies.IgnoreQueryFilters()
            .Where(imply => imply.PrimaryTagId != id && imply.ToApplyTagId != id)
            .Select(imply => new { imply.PrimaryTagId, imply.ToApplyTagId })
            .ToListAsync();
        var replacementImplicationKeys = new HashSet<(long PrimaryTagId, long ToApplyTagId)>();
        var replacementImplications = new List<TagImply>();
        foreach (var implication in implications)
        {
            var replacementKey = (
                implication.PrimaryTagId == id ? targetTagId : implication.PrimaryTagId,
                implication.ToApplyTagId == id ? targetTagId : implication.ToApplyTagId);

            if (replacementKey.Item1 == replacementKey.Item2 ||
                existingImplicationKeys.Any(key => key.PrimaryTagId == replacementKey.Item1 &&
                                                   key.ToApplyTagId == replacementKey.Item2) ||
                !replacementImplicationKeys.Add(replacementKey))
            {
                continue;
            }

            replacementImplications.Add(new TagImply(replacementKey.Item1, replacementKey.Item2));
        }

        dbContext.TagImplies.RemoveRange(implications);
        await dbContext.TagImplies.AddRangeAsync(replacementImplications);

        var appliedTags = await dbContext.AppliedTags.IgnoreQueryFilters()
            .Where(appliedTag => appliedTag.TagId == id || appliedTag.TagId == targetTagId)
            .Include(appliedTag => appliedTag.Modifiers)
            .Include(appliedTag => appliedTag.MediaFiles)
            .Include(appliedTag => appliedTag.Collections)
            .Include(appliedTag => appliedTag.UploadSections)
            .AsSplitQuery()
            .ToListAsync();
        var targetAppliedTags = appliedTags.Where(appliedTag => appliedTag.TagId == targetTagId).ToList();
        foreach (var sourceAppliedTag in appliedTags.Where(appliedTag => appliedTag.TagId == id).ToList())
        {
            var targetAppliedTag = targetAppliedTags.FirstOrDefault(target =>
                target.CombinedWithId == sourceAppliedTag.CombinedWithId &&
                target.CombineWord == sourceAppliedTag.CombineWord &&
                target.Modifiers.Select(modifier => modifier.Id).Order()
                    .SequenceEqual(sourceAppliedTag.Modifiers.Select(modifier => modifier.Id).Order()));

            if (targetAppliedTag == null)
            {
                sourceAppliedTag.TagId = targetTagId;
                targetAppliedTags.Add(sourceAppliedTag);
                continue;
            }

            MergeAppliedTagReferences(sourceAppliedTag.MediaFiles, targetAppliedTag.MediaFiles);
            MergeAppliedTagReferences(sourceAppliedTag.Collections, targetAppliedTag.Collections);
            MergeAppliedTagReferences(sourceAppliedTag.UploadSections, targetAppliedTag.UploadSections);
            dbContext.AppliedTags.Remove(sourceAppliedTag);
        }

        var breakRules = await dbContext.TagBreakRules.IgnoreQueryFilters()
            .Where(rule => rule.ActualTagId == id)
            .ToListAsync();
        foreach (var breakRule in breakRules)
            breakRule.ActualTagId = targetTagId;

        sourceTag.IsDeleted = true;
        sourceTag.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await transaction.CommitAsync();

        await updateNotifier.NotifyTagUpdated(targetTagId);
        appEvents.NotifyTagUpdated(targetTagId);
        await updateNotifier.NotifyTagsUpdated();
        logger.LogInformation("Merged tag {SourceTagId} into tag {TargetTagId}", id, targetTagId);
    }

    public async Task<long> CreateTagModifierAsync(string name)
    {
        var modifier = new TagModifier(NormalizeTagText(name));
        await dbContext.TagModifiers.AddAsync(modifier);
        await SaveAsync();
        await updateNotifier.NotifyTagModifiersUpdated();
        logger.LogInformation("Created tag modifier {ModifierId} '{ModifierName}'", modifier.Id, modifier.Name);
        return modifier.Id;
    }

    public async Task UpdateTagModifierAsync(long id, string? name, string? description)
    {
        var modifier = await dbContext.TagModifiers.FindAsync(id) ?? throw new ArgumentException("Modifier not found");

        if (name != null)
            modifier.Name = NormalizeTagText(name);

        if (description != null)
            modifier.Description = description;

        modifier.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyTagModifiersUpdated();
        logger.LogInformation("Updated tag modifier {ModifierId}", id);
    }

    public async Task DeleteTagModifierAsync(long id)
    {
        var modifier = await dbContext.TagModifiers.FindAsync(id) ?? throw new ArgumentException("Modifier not found");
        modifier.IsDeleted = true;
        modifier.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyTagModifiersUpdated();
        logger.LogInformation("Deleted tag modifier {ModifierId}", id);
    }

    public async Task<List<string>> GetTagAliasesAsync(long tagId)
    {
        return await dbContext.TagAliases
            .Where(a => a.TagId == tagId)
            .Select(a => a.Name)
            .ToListAsync();
    }

    public async Task<long?> GetTagIdByAliasAsync(string alias)
    {
        alias = alias.Trim().ToLowerInvariant();
        return await dbContext.TagAliases.IgnoreQueryFilters()
            .Where(a => a.Name == alias)
            .Select(a => (long?)a.TagId)
            .FirstOrDefaultAsync();
    }

    public async Task<List<TagDTO>> GetTagImpliesAsync(long tagId)
    {
        return await dbContext.TagImplies
            .Where(i => i.PrimaryTagId == tagId)
            .Select(i => i.ToApplyTag.GetDTO())
            .ToListAsync();
    }

    public async Task CreateTagAliasAsync(long tagId, string alias)
    {
        var tagAlias = new TagAlias(NormalizeTagText(alias), tagId);
        await dbContext.TagAliases.AddAsync(tagAlias);
        await SaveAsync();
        await updateNotifier.NotifyTagUpdated(tagId);
        appEvents.NotifyTagUpdated(tagId);
        logger.LogInformation("Added alias to tag {TagId}", tagId);
    }

    public async Task DeleteTagAliasAsync(long tagId, string alias)
    {
        var tagAlias =
            await dbContext.TagAliases.FirstOrDefaultAsync(a => a.TagId == tagId && a.Name == alias.ToLowerInvariant());
        if (tagAlias != null)
        {
            dbContext.TagAliases.Remove(tagAlias);
            await SaveAsync();
            await updateNotifier.NotifyTagUpdated(tagId);
            appEvents.NotifyTagUpdated(tagId);
            logger.LogInformation("Removed alias from tag {TagId}", tagId);
        }
    }

    public async Task AddTagImplicationAsync(long tagId, long impliedTagId)
    {
        if (tagId == impliedTagId)
            return;

        var alreadyExists =
            await dbContext.TagImplies.AnyAsync(i => i.PrimaryTagId == tagId && i.ToApplyTagId == impliedTagId);
        if (alreadyExists)
            return;

        var imply = new TagImply(tagId, impliedTagId);
        await dbContext.TagImplies.AddAsync(imply);
        await SaveAsync();
        await updateNotifier.NotifyTagUpdated(tagId);
        logger.LogInformation("Added implication from tag {TagId} to tag {ImpliedTagId}", tagId, impliedTagId);
    }

    public async Task RemoveTagImplicationAsync(long tagId, long impliedTagId)
    {
        var imply = await dbContext.TagImplies.FirstOrDefaultAsync(i =>
            i.PrimaryTagId == tagId && i.ToApplyTagId == impliedTagId);
        if (imply != null)
        {
            dbContext.TagImplies.Remove(imply);
            await SaveAsync();
            await updateNotifier.NotifyTagUpdated(tagId);
            logger.LogInformation("Removed implication from tag {TagId} to tag {ImpliedTagId}", tagId,
                impliedTagId);
        }
    }

    // Applied Tags
    public async Task<long> AddAppliedTagToMediaAsync(long mediaId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var media = await dbContext.MediaFiles.FirstOrDefaultAsync(m => m.Id == mediaId) ??
                    throw new ArgumentException("Media not found");

        var appliedTag = await GetOrCreateAppliedTagAsync(tagId, modifierIds, combinedWithAppliedTagId, combineWord);
        var alreadyApplied = await dbContext.AppliedTags.AnyAsync(tag => tag.Id == appliedTag.Id &&
                                                                         tag.MediaFiles.Any(relatedMedia =>
                                                                             relatedMedia.Id == mediaId));

        if (!alreadyApplied)
        {
            media.AppliedTags.Add(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyMediaUpdated(mediaId);
            logger.LogDebug("Added applied tag {AppliedTagId} to media {MediaId}", appliedTag.Id, mediaId);
        }

        return appliedTag.Id;
    }

    public async Task RemoveAppliedTagFromMediaAsync(long mediaId, long appliedTagId)
    {
        var media = await dbContext.MediaFiles.Include(m => m.AppliedTags).FirstOrDefaultAsync(m => m.Id == mediaId) ??
                    throw new ArgumentException("Media not found");

        var appliedTag = media.AppliedTags.FirstOrDefault(t => t.Id == appliedTagId);
        if (appliedTag != null)
        {
            media.AppliedTags.Remove(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyMediaUpdated(mediaId);
            logger.LogDebug("Removed applied tag {AppliedTagId} from media {MediaId}", appliedTagId,
                mediaId);
        }
    }

    public async Task<long> AddAppliedTagToCollectionAsync(long collectionId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var collection = await dbContext.Collections.Include(c => c.AppliedTags)
                             .FirstOrDefaultAsync(c => c.Id == collectionId) ??
                         throw new ArgumentException("Collection not found");

        var appliedTag = await GetOrCreateAppliedTagAsync(tagId, modifierIds, combinedWithAppliedTagId, combineWord);

        if (collection.AppliedTags.All(tag => tag.Id != appliedTag.Id))
        {
            collection.AppliedTags.Add(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyCollectionUpdated(collectionId);
            logger.LogInformation("Added applied tag {AppliedTagId} to collection '{CollectionName}' ({CollectionId})",
                appliedTag.Id, collection.Name, collection.Id);
        }

        return appliedTag.Id;
    }

    public async Task RemoveAppliedTagFromCollectionAsync(long collectionId, long appliedTagId)
    {
        var collection = await dbContext.Collections.Include(c => c.AppliedTags)
                             .FirstOrDefaultAsync(c => c.Id == collectionId) ??
                         throw new ArgumentException("Collection not found");

        var appliedTag = collection.AppliedTags.FirstOrDefault(t => t.Id == appliedTagId);
        if (appliedTag != null)
        {
            collection.AppliedTags.Remove(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyCollectionUpdated(collectionId);
            logger.LogInformation(
                "Removed applied tag {AppliedTagId} from collection '{CollectionName}' ({CollectionId})",
                appliedTagId, collection.Name, collection.Id);
        }
    }

    public async Task DeleteOrphanedAppliedTagsAsync()
    {
        var orphanedAppliedTags = await dbContext.AppliedTags
            .IgnoreQueryFilters()
            .Where(appliedTag => !appliedTag.MediaFiles.Any() &&
                                 !appliedTag.Collections.Any() &&
                                 !appliedTag.UploadSections.Any())
            .ToListAsync();

        if (orphanedAppliedTags.Count == 0)
            return;

        dbContext.AppliedTags.RemoveRange(orphanedAppliedTags);
        await SaveAsync();
        logger.LogInformation("Deleted {Count} orphaned applied tags", orphanedAppliedTags.Count);
    }

    // Download Galleries
    public async Task<long> CreateDownloadGalleryAsync(string galleryUrl)
    {
        return await CreateDownloadGalleryAsync(galleryUrl, galleryUrl);
    }

    public async Task<long> CreateDownloadGalleryAsync(string galleryUrl, string canonicalUrl)
    {
        var gallery = new DownloadGallery(galleryUrl.TrimOrThrowIfEmpty(), canonicalUrl.TrimOrThrowIfEmpty());
        await dbContext.DownloadGalleries.AddAsync(gallery);
        await SaveAsync();
        await updateNotifier.NotifyDownloadGalleriesUpdated();
        logger.LogInformation("Created download gallery {GalleryId}", gallery.Id);
        return gallery.Id;
    }

    public async Task UpdateDownloadGalleryAsync(long id, string? targetPath, string? galleryName, bool? isDownloaded,
        string? tagsString)
    {
        var gallery = await dbContext.DownloadGalleries.FindAsync(id) ??
                      throw new ArgumentException("Gallery not found");

        if (targetPath != null)
            gallery.TargetPath = targetPath;

        if (galleryName != null)
            gallery.GalleryName = galleryName;

        if (isDownloaded != null)
            gallery.IsDownloaded = isDownloaded.Value;

        if (tagsString != null)
            gallery.TagsString = tagsString;

        gallery.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyDownloadGalleryUpdated(id);
        logger.LogDebug("Updated download gallery {GalleryId}", id);
    }

    public async Task DeleteDownloadGalleryAsync(long id)
    {
        var gallery = await dbContext.DownloadGalleries.FindAsync(id) ??
                      throw new ArgumentException("Gallery not found");
        gallery.IsDeleted = true;
        gallery.UpdatedAt = DateTime.UtcNow;
        await SaveAsync();
        await updateNotifier.NotifyDownloadGalleriesUpdated();
        logger.LogInformation("Deleted download gallery {GalleryId}", id);
    }

    // Server-only model variants
    public async Task<List<Tag>> GetTagsAsync()
    {
        return await dbContext.Tags.ToListAsync();
    }

    public async Task<Tag?> GetTagAsync(long id)
    {
        return await dbContext.Tags.FindAsync(id);
    }

    public async Task<Tag?> GetTagByNameAsync(string name)
    {
        name = name.ToLowerInvariant();
        return await dbContext.Tags.FirstOrDefaultAsync(t => t.Name == name);
    }

    public async Task<List<TagModifier>> GetTagModifiersAsync()
    {
        return await dbContext.TagModifiers.ToListAsync();
    }

    public async Task<TagModifier?> GetTagModifierAsync(long id)
    {
        return await dbContext.TagModifiers.FindAsync(id);
    }

    public async Task<TagModifier?> GetTagModifierByNameAsync(string name)
    {
        name = name.ToLowerInvariant();
        return await dbContext.TagModifiers.FirstOrDefaultAsync(m => m.Name == name);
    }

    public async Task<List<TagSuperAlias>> GetTagSuperAliasesAsync()
    {
        return await dbContext.TagSuperAliases.OrderBy(item => item.Alias).ToListAsync();
    }

    public async Task CreateTagSuperAliasAsync(string alias, string expanded)
    {
        var normalizedAlias = NormalizeTagText(alias);
        var trimmedExpanded = expanded.Trim();
        if (trimmedExpanded.Length == 0)
            throw new ArgumentException("Expanded tag cannot be empty");

        await dbContext.TagSuperAliases.AddAsync(new TagSuperAlias(normalizedAlias, trimmedExpanded));
        await SaveAsync();
        await updateNotifier.NotifyTagsUpdated();
        logger.LogInformation("Created tag super alias '{Alias}'", normalizedAlias);
    }

    public async Task UpdateTagSuperAliasAsync(string originalAlias, string alias, string expanded)
    {
        var existing = await dbContext.TagSuperAliases.FindAsync(originalAlias.ToLowerInvariant()) ??
                       throw new ArgumentException("Super alias not found");
        var normalizedAlias = NormalizeTagText(alias);
        var trimmedExpanded = expanded.Trim();
        if (trimmedExpanded.Length == 0)
            throw new ArgumentException("Expanded tag cannot be empty");

        if (existing.Alias != normalizedAlias)
        {
            if (await dbContext.TagSuperAliases.AnyAsync(item => item.Alias == normalizedAlias))
                throw new InvalidOperationException("A super alias with that name already exists");

            dbContext.TagSuperAliases.Remove(existing);
            await SaveAsync();
            await dbContext.TagSuperAliases.AddAsync(new TagSuperAlias(normalizedAlias, trimmedExpanded));
        }
        else
        {
            existing.Expanded = trimmedExpanded;
        }

        await SaveAsync();
        await updateNotifier.NotifyTagsUpdated();
        logger.LogInformation("Updated tag super alias '{Alias}'", normalizedAlias);
    }

    public async Task<List<AppliedTag>> GetMediaAppliedTagsAsync(long mediaId)
    {
        return await dbContext.AppliedTags
            .Include(t => t.Tag)
            .Include(t => t.Modifiers)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Tag)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Modifiers)
            .Where(t => t.MediaFiles.Any(m => m.Id == mediaId))
            .AsSplitQuery()
            .ToListAsync();
    }

    public async Task<List<AppliedTag>> GetCollectionAppliedTagsAsync(long collectionId)
    {
        return await dbContext.AppliedTags
            .Include(t => t.Tag)
            .Include(t => t.Modifiers)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Tag)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Modifiers)
            .Where(t => t.Collections.Any(c => c.Id == collectionId))
            .AsSplitQuery()
            .ToListAsync();
    }

    public async Task<Dictionary<long, List<AppliedTagDTO>>> GetCollectionMediaAppliedTagsAsync(long collectionId)
    {
        var mediaIds = await dbContext.Collections
            .Where(c => c.Id == collectionId)
            .SelectMany(c => c.Items)
            .Select(i => i.MediaFileId)
            .ToListAsync();

        var result = mediaIds.ToDictionary(id => id, _ => new List<AppliedTagDTO>());
        if (mediaIds.Count == 0)
            return result;

        var appliedTags = await dbContext.AppliedTags
            .Include(t => t.Tag)
            .Include(t => t.Modifiers)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Tag)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Modifiers)
            .Include(t => t.MediaFiles.Where(m => m.InCollections.Any(ci => ci.CollectionId == collectionId)))
            .Where(t => t.MediaFiles.Any(m => m.InCollections.Any(ci => ci.CollectionId == collectionId)))
            .AsSplitQuery()
            .ToListAsync();

        var dtoById = appliedTags.ToDictionary(t => t.Id, t => t.GetDTO());
        foreach (var appliedTag in appliedTags)
        {
            var dto = dtoById[appliedTag.Id];
            foreach (var media in appliedTag.MediaFiles)
            {
                if (result.TryGetValue(media.Id, out var list))
                    list.Add(dto);
            }
        }

        return result;
    }

    public async Task<List<AppliedTag>> GetUploadSectionAppliedTagsAsync(long sectionId)
    {
        return await dbContext.AppliedTags
            .Include(t => t.Tag)
            .Include(t => t.Modifiers)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Tag)
            .Include(t => t.CombinedWith)
            .ThenInclude(t => t!.Modifiers)
            .Where(t => t.UploadSections.Any(s => s.Id == sectionId))
            .AsSplitQuery()
            .ToListAsync();
    }

    public async Task<long> AddAppliedTagToUploadSectionAsync(long sectionId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var section = await dbContext.UploadSections.Include(s => s.AppliedTags)
            .ThenInclude(tag => tag.Modifiers)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == sectionId) ?? throw new ArgumentException("Upload section not found");

        var appliedTag = await GetOrCreateAppliedTagAsync(tagId, modifierIds, combinedWithAppliedTagId, combineWord);
        if (section.AppliedTags.All(tag => !AreEquivalentAppliedTags(tag, appliedTag)))
        {
            section.AppliedTags.Add(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyUploadSectionUpdated(sectionId);
        }

        return appliedTag.Id;
    }

    public async Task RemoveAppliedTagFromUploadSectionAsync(long sectionId, long appliedTagId)
    {
        var section = await dbContext.UploadSections.Include(s => s.AppliedTags)
            .FirstOrDefaultAsync(s => s.Id == sectionId) ?? throw new ArgumentException("Upload section not found");

        var appliedTag = section.AppliedTags.FirstOrDefault(t => t.Id == appliedTagId);
        if (appliedTag != null)
        {
            section.AppliedTags.Remove(appliedTag);
            await SaveAsync();
            await updateNotifier.NotifyUploadSectionUpdated(sectionId);
        }
    }

    public async Task<long> AddParsedAppliedTagToMediaAsync(long mediaId, AppliedTagDTO appliedTag)
    {
        var media = await dbContext.MediaFiles.Include(item => item.AppliedTags)
            .FirstOrDefaultAsync(item => item.Id == mediaId) ?? throw new ArgumentException("Media not found");
        var storedTag = await GetOrCreateAppliedTagAsync(appliedTag);
        if (media.AppliedTags.All(tag => tag.Id != storedTag.Id))
        {
            media.AppliedTags.Add(storedTag);
            await SaveAsync();

            // TODO: notify image data updated
        }

        return storedTag.Id;
    }

    public async Task AddParsedAppliedTagsToMediaAsync(List<long> mediaIds, List<AppliedTagDTO> appliedTags)
    {
        var stopWatch = Stopwatch.StartNew();

        var distinctMediaIds = mediaIds.Distinct().ToList();
        if (distinctMediaIds.Count == 0 || appliedTags.Count == 0)
        {
            logger.LogWarning("No media files or applied tags provided to add bulk tags");
            return;
        }

        var mediaFiles = await dbContext.MediaFiles
            .Where(media => distinctMediaIds.Contains(media.Id))
            .ToListAsync();
        if (mediaFiles.Count != distinctMediaIds.Count)
            throw new ArgumentException("One or more media files were not found");

        var storedTags = new List<AppliedTag>();
        foreach (var appliedTag in appliedTags)
        {
            var storedTag = await GetOrCreateAppliedTagAsync(appliedTag);
            if (storedTags.All(tag => !AreEquivalentAppliedTags(tag, storedTag)))
                storedTags.Add(storedTag);
        }

        var storedTagIds = storedTags.Where(tag => tag.Id != 0).Select(tag => tag.Id).ToList();
        var existingLinkSet = new HashSet<(long MediaId, long AppliedTagId)>();
        foreach (var storedTagId in storedTagIds)
        {
            var mediaIdsWithTag = await dbContext.MediaFiles
                .Where(media => distinctMediaIds.Contains(media.Id) &&
                                media.AppliedTags.Any(tag => tag.Id == storedTagId))
                .Select(media => media.Id)
                .ToListAsync();
            foreach (var mediaId in mediaIdsWithTag)
                existingLinkSet.Add((mediaId, storedTagId));
        }

        int appliedTagCount = 0;

        foreach (var media in mediaFiles)
        {
            foreach (var storedTag in storedTags)
            {
                if (storedTag.Id == 0 || existingLinkSet.Add((media.Id, storedTag.Id)))
                {
                    media.AppliedTags.Add(storedTag);
                    ++appliedTagCount;
                }
            }
        }

        logger.LogInformation("Bulk applied {appliedTagCount} tags to {mediaCount} media files in {Duration} ms",
            appliedTagCount, mediaFiles.Count, stopWatch.ElapsedMilliseconds);

        await SaveAsync();
    }

    public async Task<long> AddParsedAppliedTagToCollectionAsync(long collectionId, AppliedTagDTO appliedTag)
    {
        var collection = await dbContext.Collections.Include(item => item.AppliedTags)
                             .FirstOrDefaultAsync(item => item.Id == collectionId) ??
                         throw new ArgumentException("Collection not found");
        var storedTag = await GetOrCreateAppliedTagAsync(appliedTag);
        if (collection.AppliedTags.All(tag => tag.Id != storedTag.Id))
        {
            collection.AppliedTags.Add(storedTag);
            await SaveAsync();

            // TODO: notify collection updated
        }

        return storedTag.Id;
    }

    public async Task<long> AddParsedAppliedTagToUploadSectionAsync(long sectionId, AppliedTagDTO appliedTag)
    {
        var section = await dbContext.UploadSections.Include(item => item.AppliedTags)
                          .ThenInclude(tag => tag.Modifiers)
                          .AsSplitQuery()
                          .FirstOrDefaultAsync(item => item.Id == sectionId) ??
                      throw new ArgumentException("Upload section not found");
        var storedTag = await GetOrCreateAppliedTagAsync(appliedTag);
        if (section.AppliedTags.All(tag => !AreEquivalentAppliedTags(tag, storedTag)))
        {
            section.AppliedTags.Add(storedTag);
            await SaveAsync();
            await updateNotifier.NotifyUploadSectionUpdated(sectionId);
        }

        return storedTag.Id;
    }

    public async Task<AppliedTag?> GetAppliedTagAsync(long id)
    {
        return await dbContext.AppliedTags
            .Include(t => t.Tag)
            .Include(t => t.Modifiers)
            .FirstOrDefaultAsync(t => t.Id == id);
    }

    public async Task<Tag?> GetTagByNameOrAliasAsync(string name)
    {
        name = name.ToLowerInvariant();
        var tag = await GetTagByNameAsync(name);
        if (tag != null)
            return tag;

        var alias = await dbContext.TagAliases.Include(a => a.Tag).FirstOrDefaultAsync(a => a.Name == name);
        return alias?.Tag;
    }

    public async Task<TagBreakRule?> GetTagBreakRuleByStrAsync(string str)
    {
        // For now, exact match as in C++
        return await dbContext.TagBreakRules.Include(r => r.ActualTag)
            .Include(r => r.Modifiers)
            .FirstOrDefaultAsync(r => r.TagString == str);
    }

    public async Task<string?> GetTagSuperAliasAsync(string alias)
    {
        alias = alias.ToLowerInvariant();
        var superAlias = await dbContext.TagSuperAliases.FindAsync(alias);
        return superAlias?.Expanded;
    }

    public async Task<TagParseLookupData> GetTagParseLookupDataAsync()
    {
        var tags = await dbContext.Tags.AsNoTracking().ToListAsync();
        var aliases = await dbContext.TagAliases.AsNoTracking().ToListAsync();
        var modifiers = await dbContext.TagModifiers.AsNoTracking().ToListAsync();
        var superAliases = await dbContext.TagSuperAliases.AsNoTracking().ToListAsync();
        var breakRules = await dbContext.TagBreakRules.AsNoTracking()
            .Include(r => r.Modifiers)
            .ToListAsync();

        var tagsById = new Dictionary<long, Tag>(tags.Count);
        var tagsByNameOrAlias = new Dictionary<string, Tag>(tags.Count + aliases.Count,
            StringComparer.OrdinalIgnoreCase);

        foreach (var tag in tags)
        {
            tagsById[tag.Id] = tag;
            tagsByNameOrAlias[tag.Name] = tag;
        }

        // Exact tag names take priority over aliases, matching GetTagByNameOrAliasAsync
        foreach (var alias in aliases)
        {
            if (tagsById.TryGetValue(alias.TagId, out var targetTag))
                tagsByNameOrAlias.TryAdd(alias.Name, targetTag);
        }

        var modifiersByName = new Dictionary<string, TagModifier>(modifiers.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var modifier in modifiers)
            modifiersByName[modifier.Name] = modifier;

        var superAliasesByAlias = new Dictionary<string, string>(superAliases.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var superAlias in superAliases)
            superAliasesByAlias[superAlias.Alias] = superAlias.Expanded;

        var breakRulesByString = new Dictionary<string, TagBreakRule>(breakRules.Count,
            StringComparer.OrdinalIgnoreCase);
        foreach (var breakRule in breakRules)
        {
            if (tagsById.TryGetValue(breakRule.ActualTagId, out var actualTag))
                breakRule.ActualTag = actualTag;

            breakRulesByString[breakRule.TagString] = breakRule;
        }

        return new TagParseLookupData(tagsById, tagsByNameOrAlias, modifiersByName, superAliasesByAlias,
            breakRulesByString);
    }

    public async Task<List<string>> SelectTagNamesWildcardAsync(string pattern, int maxCount = 50)
    {
        pattern = pattern.ToLowerInvariant();
        return await dbContext.Tags
            .Where(t => t.Name.Contains(pattern))
            .OrderBy(t => t.Name)
            .Take(maxCount)
            .Select(t => t.Name)
            .ToListAsync();
    }

    public async Task<List<string>> SelectTagAliasesWildcardAsync(string pattern, int maxCount = 50)
    {
        pattern = pattern.ToLowerInvariant();
        return await dbContext.TagAliases
            .Where(a => a.Name.Contains(pattern))
            .OrderBy(a => a.Name)
            .Take(maxCount)
            .Select(a => a.Name)
            .ToListAsync();
    }

    public async Task<List<string>> SelectTagModifierNamesWildcardAsync(string pattern, int maxCount = 50)
    {
        pattern = pattern.ToLowerInvariant();
        return await dbContext.TagModifiers
            .Where(m => m.Name.Contains(pattern))
            .OrderBy(m => m.Name)
            .Take(maxCount)
            .Select(m => m.Name)
            .ToListAsync();
    }

    public async Task<List<string>> SelectTagBreakRulesByStrWildcardAsync(string pattern, int maxCount = 50)
    {
        return await dbContext.TagBreakRules
            .Where(r => r.TagString.Contains(pattern))
            .OrderBy(r => r.TagString)
            .Take(maxCount)
            .Select(r => r.TagString)
            .ToListAsync();
    }

    public async Task<List<string>> SelectTagSuperAliasWildcardAsync(string pattern, int maxCount = 50)
    {
        pattern = pattern.ToLowerInvariant();
        return await dbContext.TagSuperAliases
            .Where(s => s.Alias.Contains(pattern))
            .OrderBy(s => s.Alias)
            .Take(maxCount)
            .Select(s => s.Alias)
            .ToListAsync();
    }

    public async Task<List<Tag>> SearchTagsWildcardAsync(string search)
    {
        var pattern = search.ToLowerInvariant();
        return await dbContext.Tags
            .Where(t => t.Name.Contains(pattern) || t.Aliases.Any(alias => alias.Name.Contains(pattern)))
            .OrderBy(t => t.Name.StartsWith(pattern) ? 0 : 1)
            .ThenBy(t => t.Name.IndexOf(pattern))
            .ThenBy(t => t.Name)
            .Take(100)
            .ToListAsync();
    }

    async Task<List<TagDTO>> IClientDatabaseService.SearchTagsWildcardAsync(string search)
    {
        return (await SearchTagsWildcardAsync(search)).Select(t => t.GetDTO()).ToList();
    }

    async Task<TagDTO?> IClientDatabaseService.GetTagByNameAsync(string name)
    {
        var tag = await GetTagByNameOrAliasAsync(name);
        return tag?.GetDTO();
    }

    public async Task<MediaImportInfo?> GetMediaImportInfoAsync(long mediaId)
    {
        return await dbContext.MediaImportInfos.FirstOrDefaultAsync(i => i.MediaFileId == mediaId);
    }

    public async Task SaveMediaImportInfoAsync(MediaImportInfo importInfo)
    {
        if (dbContext.Entry(importInfo).State == EntityState.Detached)
            await dbContext.MediaImportInfos.AddAsync(importInfo);

        await SaveAsync();
    }

    async Task<List<UploadSectionDTO>> IClientDatabaseService.GetUploadSectionsAsync()
    {
        return (await GetUploadSectionsAsync()).Select(section => section.GetDTO()).ToList();
    }

    async Task<List<RecentImportSectionDTO>> IClientDatabaseService.GetRecentImportSectionsAsync()
    {
        return await GetRecentImportSectionsAsync();
    }

    async Task<UploadSectionDTO?> IClientDatabaseService.GetUploadSectionAsync(long sectionId)
    {
        var section = await GetUploadSectionAsync(sectionId);
        if (section == null)
            return null;

        return section.GetDTO();
    }

    async Task<UploadSectionDTO> IClientDatabaseService.GetOrCreateUploadSectionAsync(string? name)
    {
        var section = await GetOrCreateUploadSectionAsync(name);
        return (await ((IClientDatabaseService)this).GetUploadSectionAsync(section.Id))!;
    }

    async Task IClientDatabaseService.SaveUploadSectionAsync(UploadSectionDTO request)
    {
        var section = await GetUploadSectionAsync(request.Id)
                      ?? throw new ArgumentException("Section not found");
        section.Name = request.Name;
        section.KeepTarget = request.KeepTarget;
        section.RemoveAfterImport = request.RemoveAfterImport;
        section.PreventFullImport = request.PreventFullImport;
        section.TargetFolderId = request.TargetFolderId;
        await SaveUploadSectionAsync(section);
    }

    async Task<UploadSectionDTO> IClientDatabaseService.CloneUploadSectionAsync(long sectionId)
    {
        return (await CloneUploadSectionAsync(sectionId)).GetDTO();
    }

    Task IClientDatabaseService.DeleteUploadSectionAsync(long sectionId) => DeleteUploadSectionAsync(sectionId);

    Task IClientDatabaseService.RemoveMediaFromUploadSectionAsync(long sectionId, List<long> mediaIds) =>
        RemoveMediaFromUploadSectionAsync(sectionId, mediaIds);

    Task IClientDatabaseService.ReorderUploadSectionAsync(long sectionId, List<long> mediaIds) =>
        ReorderUploadSectionAsync(sectionId, mediaIds);

    Task IClientDatabaseService.SetUploadSectionActiveAsync(long? sectionId) => SetUploadSectionActiveAsync(sectionId);

    Task<UploadSectionImportResultDTO> IClientDatabaseService.ImportUploadSectionAsync(long sectionId,
        List<long>? mediaIds) =>
        ImportUploadSectionAsync(sectionId, mediaIds);

    public async Task<List<DownloadGallery>> GetDownloadGalleriesAsync()
    {
        return await dbContext.DownloadGalleries.ToListAsync();
    }

    public async Task<DownloadGallery?> GetDownloadGalleryAsync(long id)
    {
        return await dbContext.DownloadGalleries
            .Include(gallery => gallery.AssociatedImports)
            .FirstOrDefaultAsync(gallery => gallery.Id == id);
    }

    public async Task<DownloadGallery?> GetDownloadGalleryByUrlAsync(string url)
    {
        return await dbContext.DownloadGalleries.FirstOrDefaultAsync(g => g.GalleryUrl == url);
    }

    public async Task<DownloadGallery?> GetDownloadGalleryByCanonicalUrlAsync(string canonicalUrl)
    {
        return await dbContext.DownloadGalleries.FirstOrDefaultAsync(gallery =>
            gallery.CanonicalUrl == canonicalUrl);
    }

    public async Task<FoundMedia?> GetFoundMediaAsync(long id)
    {
        return await dbContext.FoundMedia.FindAsync(id);
    }

    public async Task<ScannedCollection?> GetScannedCollectionByCanonicalUrlAsync(string canonicalUrl)
    {
        return await dbContext.ScannedCollections
            .FirstOrDefaultAsync(collection => collection.CanonicalUrl == canonicalUrl);
    }

    public async Task CreateScannedCollectionAsync(ScannedCollection collection)
    {
        await dbContext.ScannedCollections.AddAsync(collection);
        await dbContext.SaveChangesAsync();
    }

    public async Task SaveScannedCollectionAsync(ScannedCollection collection)
    {
        await dbContext.SaveChangesAsync();
    }

    public async Task DeleteScannedCollectionAsync(ScannedCollection collection)
    {
        dbContext.ScannedCollections.Remove(collection);
        await dbContext.SaveChangesAsync();
    }

    public async Task SaveFoundMediaAsync(FoundMedia media)
    {
        await SaveAsync();
    }

    async Task<List<ScannedCollectionDTO>> IClientDatabaseService.GetScannedCollectionsAsync()
    {
        var collections = await GetScannedCollectionsAsync();
        return collections.Select(collection => collection.GetDTO()).ToList();
    }

    async Task<ScannedCollectionDTO?> IClientDatabaseService.GetScannedCollectionAsync(long id)
    {
        return (await GetScannedCollectionAsync(id))?.GetDTO();
    }

    async Task<ScannedCollectionStatusDTO?> IClientDatabaseService.GetScannedCollectionStatusAsync(long id)
    {
        return await GetScannedCollectionStatusAsync(id);
    }

    public async Task SetScannedMediaSelectedAsync(long mediaId, bool selected)
    {
        var media = await dbContext.FoundMedia.FindAsync(mediaId) ??
                    throw new ArgumentException("Scanned media not found", nameof(mediaId));

        // Explicit no update, even though EF should automatically not update non-changed values, but as the client
        // can send a lot of these requests, we don't act on them if the state matches.
        if (media.Selected == selected)
            return;

        media.Selected = selected;
        await SaveAsync();
    }

    public async Task SetScannedCollectionMediaSelectionAsync(long collectionId, bool selected)
    {
        await dbContext.FoundMedia
            .Where(media => media.ScannedCollectionId == collectionId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(media => media.Selected, selected));
    }

    public async Task<ScannedCollection?> GetScannedCollectionAsync(long id)
    {
        return await dbContext.ScannedCollections
            .Include(collection => collection.FoundMedia)
            .FirstOrDefaultAsync(collection => collection.Id == id);
    }

    public async Task<List<ScannedCollection>> GetScannedCollectionsAsync()
    {
        return await dbContext.ScannedCollections
            .Include(collection => collection.FoundMedia)
            .OrderByDescending(collection => collection.UpdatedAt)
            .ToListAsync();
    }

    public Task<int> DeleteScannedCollectionsOlderThanAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        return dbContext.ScannedCollections
            .Where(collection => collection.UpdatedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<ScannedCollectionStatusDTO?> GetScannedCollectionStatusAsync(long id)
    {
        return await dbContext.ScannedCollections
            .Where(collection => collection.Id == id)
            .Select(collection => new ScannedCollectionStatusDTO
            {
                Id = collection.Id,
                Name = collection.Name,
                ScanFailed = collection.ScanFailed,
                ScanPaused = collection.ScanPaused,
                ScanError = collection.ScanError,
                CurrentlyScannedUrl = collection.CurrentlyScannedUrl,
                FoundMediaCount = collection.FoundMedia.Count,
                SelectedMediaCount = collection.FoundMedia.Count(media => media.Selected),
            })
            .FirstOrDefaultAsync();
    }

    public async Task AddIgnoredDuplicateAsync(long mediaId1, long mediaId2)
    {
        if (mediaId1 == mediaId2)
            return;

        // Normalize order to avoid duplicates in different order
        long first = Math.Min(mediaId1, mediaId2);
        long second = Math.Max(mediaId1, mediaId2);

        var alreadyExists = await dbContext.IgnoredDuplicates.AnyAsync(id =>
            id.MediaFileId1 == first && id.MediaFileId2 == second);

        if (alreadyExists)
            return;

        var ignored = new IgnoredDuplicate(first, second);
        await dbContext.IgnoredDuplicates.AddAsync(ignored);
        await SaveAsync();
        logger.LogDebug("Added ignored duplicate pair {FirstMediaId}, {SecondMediaId}", first, second);
    }

    public async Task RemoveIgnoredDuplicateAsync(long mediaId1, long mediaId2)
    {
        long first = Math.Min(mediaId1, mediaId2);
        long second = Math.Max(mediaId1, mediaId2);

        var ignored = await dbContext.IgnoredDuplicates.FindAsync(first, second);
        if (ignored != null)
        {
            dbContext.IgnoredDuplicates.Remove(ignored);
            await SaveAsync();
            logger.LogInformation("Removed ignored duplicate pair {FirstMediaId}, {SecondMediaId}", first, second);
        }
    }

    public async Task<bool> IsIgnoredDuplicateAsync(long mediaId1, long mediaId2)
    {
        long first = Math.Min(mediaId1, mediaId2);
        long second = Math.Max(mediaId1, mediaId2);

        return await dbContext.IgnoredDuplicates.AnyAsync(id => id.MediaFileId1 == first && id.MediaFileId2 == second);
    }

    public async Task<bool> IsIgnoredTagAsync(string tag)
    {
        var normalizedTag = tag.Trim().ToLowerInvariant();
        return await dbContext.IgnoredTags.AnyAsync(item => item.Name == normalizedTag);
    }

    public async Task AddIgnoredTagAsync(string tag)
    {
        var normalizedTag = tag.Trim().ToLowerInvariant();
        if (normalizedTag.Length == 0 || await IsIgnoredTagAsync(normalizedTag))
            return;
        dbContext.IgnoredTags.Add(new IgnoredTag(normalizedTag));
        await SaveAsync();
    }

    public async Task ClearIgnoredTagsAsync()
    {
        dbContext.IgnoredTags.RemoveRange(await dbContext.IgnoredTags.ToListAsync());
        await SaveAsync();
    }

    // Client-side DTO variants
    async Task<List<TagDTO>> IClientDatabaseService.GetAllTagsAsync()
    {
        return (await GetTagsAsync()).Select(t => t.GetDTO()).ToList();
    }

    async Task<TagDTO?> IClientDatabaseService.GetTagAsync(long id)
    {
        return (await GetTagAsync(id))?.GetDTO();
    }

    async Task<AppliedTagDTO?> IClientDatabaseService.ParseTagAsync(string tag)
    {
        return (await new TagParser(this).ParseTag(tag))?.GetDTO();
    }

    async Task<Dictionary<string, AppliedTagDTO>> IClientDatabaseService.ParseTagsBatchAsync(List<string> tags,
        bool tryUnderscoreAsSpace)
    {
        var parsed = await new TagParser(this).ParseTagsBatchAsync(tags, tryUnderscoreAsSpace);
        var result = new Dictionary<string, AppliedTagDTO>(parsed.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in parsed)
            result[pair.Key] = pair.Value.GetDTO();

        return result;
    }

    async Task<List<string>> IClientDatabaseService.GetTagSuggestionsAsync(string search, int maxCount)
    {
        return await new TagParser(this).GetSuggestions(search, maxCount);
    }

    async Task<List<TagModifierDTO>> IClientDatabaseService.GetAllTagModifiersAsync()
    {
        return (await GetTagModifiersAsync()).Select(m => m.GetDTO()).ToList();
    }

    async Task<TagModifierDTO?> IClientDatabaseService.GetTagModifierAsync(long id)
    {
        return (await GetTagModifierAsync(id))?.GetDTO();
    }

    async Task<List<TagSuperAliasDTO>> IClientDatabaseService.GetAllTagSuperAliasesAsync()
    {
        return (await GetTagSuperAliasesAsync())
            .Select(item => new TagSuperAliasDTO(item.Alias, item.Expanded)).ToList();
    }

    async Task<List<AppliedTagDTO>> IClientDatabaseService.GetMediaAppliedTagsAsync(long mediaId)
    {
        return (await GetMediaAppliedTagsAsync(mediaId)).Select(t => t.GetDTO()).ToList();
    }

    Task<Dictionary<long, List<AppliedTagDTO>>> IClientDatabaseService.GetCollectionMediaAppliedTagsAsync(
        long collectionId)
    {
        return GetCollectionMediaAppliedTagsAsync(collectionId);
    }

    async Task IClientDatabaseService.AddParsedAppliedTagsToMediaAsync(List<long> mediaIds,
        List<AppliedTagDTO> appliedTags)
    {
        await AddParsedAppliedTagsToMediaAsync(mediaIds, appliedTags);
    }

    async Task<List<AppliedTagDTO>> IClientDatabaseService.GetCollectionAppliedTagsAsync(long collectionId)
    {
        return (await GetCollectionAppliedTagsAsync(collectionId)).Select(t => t.GetDTO()).ToList();
    }

    async Task<List<AppliedTagDTO>> IClientDatabaseService.GetUploadSectionAppliedTagsAsync(long sectionId)
    {
        return (await GetUploadSectionAppliedTagsAsync(sectionId)).Select(t => t.GetDTO()).ToList();
    }

    async Task<MediaImportInfoDTO?> IClientDatabaseService.GetMediaImportInfoAsync(long mediaId)
    {
        return (await GetMediaImportInfoAsync(mediaId))?.GetDTO();
    }

    async Task<List<DownloadGalleryDTO>> IClientDatabaseService.GetAllDownloadGalleriesAsync()
    {
        return (await GetDownloadGalleriesAsync()).Select(g => g.GetDTO()).ToList();
    }

    async Task<DownloadGalleryDTO?> IClientDatabaseService.GetDownloadGalleryAsync(long id)
    {
        return (await GetDownloadGalleryAsync(id))?.GetDTO();
    }

    // Note: these are dummy compatibility methods that can be deleted when not found useful when converting
    async Task<ConfiguredMediaDTO?> IClientDatabaseService.GetConfiguredMediaAsync(long mediaConfigId, bool isView)
    {
        var media = await GetMediaByIdAsync(mediaConfigId);
        return media != null ? new ConfiguredMediaDTO(media.GetDTO()) : null;
    }

    async Task<CollectionDTO?> IClientDatabaseService.GetCollectionAsync(long collectionId)
    {
        return (await GetCollectionAsync(collectionId))?.GetDTO();
    }

    async Task<MediaConfigFolderInfo> IClientDatabaseService.GetConfiguredMediaFoldersAsync(long mediaConfigId)
    {
        return new MediaConfigFolderInfo("Media", "Root");
    }

    async Task<List<ConfiguredMediaDTO>> IClientDatabaseService.GetConfiguredMediaSiblingsAsync(long mediaConfigId)
    {
        var siblings = await GetMediaFileSiblingsAsync(mediaConfigId);
        return siblings.Select(s => new ConfiguredMediaDTO(s.GetDTO())).ToList();
    }

    public async Task<Tuple<List<ConfiguredMediaInfo>, int>> GetMediaFolderContents(long folderId, int itemPage,
        int pageSize, FolderSortColumn sortColumn, SortDirection sortDirection, string? searchText = null,
        bool recursive = false)
    {
        // Recursive mode works weirdly if the search is not provided
        recursive = recursive && !string.IsNullOrWhiteSpace(searchText);

        // Fetch subfolders and collections
        var subfolderQuery = dbContext.MediaFolders
            .Where(f => f.Parents.Any(p => p.Id == folderId) && !f.IsDeleted);

        var collectionQuery = dbContext.Collections
            .Where(c => c.Folders.Any(f => f.Id == folderId) && !c.IsDeleted);

        if (recursive)
        {
            var folders = await dbContext.MediaFolders
                .Where(f => !f.IsDeleted)
                .Include(f => f.Parents)
                .ToListAsync();
            var folderIds = new HashSet<long>
            {
                folderId,
            };
            bool foundNewFolder;

            do
            {
                foundNewFolder = false;
                foreach (var folder in folders)
                {
                    if (folder.Parents.Any(parent => folderIds.Contains(parent.Id)) && folderIds.Add(folder.Id))
                    {
                        foundNewFolder = true;
                    }
                }
            } while (foundNewFolder);

            subfolderQuery = dbContext.MediaFolders
                .Where(f => folderIds.Contains(f.Id) && f.Id != folderId && !f.IsDeleted);
            collectionQuery = dbContext.Collections
                .Where(c => c.Folders.Any(f => folderIds.Contains(f.Id)) && !c.IsDeleted);
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            searchText = searchText.ToLowerInvariant();
            subfolderQuery = subfolderQuery.Where(f => f.NameLowerCase.Contains(searchText));
            collectionQuery = collectionQuery.Where(c => c.NameLowerCase.Contains(searchText));
        }

        // Use lower name to make case-independent sorting
        var subfolders = await subfolderQuery.OrderBy(f => f.NameLowerCase).ToListAsync();
        var collections = await collectionQuery.OrderBy(c => c.NameLowerCase).ToListAsync();

        var allItems = new List<ConfiguredMediaInfo>();

        foreach (var folder in subfolders)
        {
            allItems.Add(new ConfiguredMediaInfo(folder.Name, folder.Id, 0, MediaType.Png, 512, 512)
            {
                IsFolder = true,
            });
        }

        foreach (var collection in collections)
        {
            // Collections have thumbnails, but the client queries them separately
            allItems.Add(new ConfiguredMediaInfo(collection.Name, collection.Id, 0, MediaType.Png, 512, 512)
            {
                IsCollection = true,
            });
        }

        // TODO: handle paging properly for combined results (it seems correct? going further pages goes past the folders)
        int totalItems = allItems.Count;
        var pagedItems = allItems.Skip(itemPage * pageSize).Take(pageSize).ToList();

        return new Tuple<List<ConfiguredMediaInfo>, int>(pagedItems, totalItems);
    }

    Task IClientDatabaseService.AddMediaToFolder(long mediaConfigurationId, string folderPath, bool canCreateRootFolder)
    {
        return Task.CompletedTask;
    }

    Task IClientDatabaseService.RemoveMediaFromFolder(long mediaConfigurationId, string folderPath)
    {
        return Task.CompletedTask;
    }

    Task<ConfiguredMediaDTO> IClientDatabaseService.CreateConfiguredMediaAsync(long mediaId, string configName,
        List<string> folders)
    {
        throw new NotSupportedException();
    }

    Task IClientDatabaseService.SaveConfiguredMediaAsync(ConfiguredMediaDTO media)
    {
        return ((IClientDatabaseService)this).SaveMediaFileAsync(media);
    }

    // Server-side prerendering compatibility with IClientDatabaseService
    async Task<List<MediaFolderInfo>> IClientDatabaseService.GetMediaFoldersAsync(long? limitToParent)
    {
        return (await GetMediaFoldersAsync(limitToParent)).Select(f => f.GetInfo()).ToList();
    }

    async Task<MediaFolderDTO?> IClientDatabaseService.GetMediaFolderAsync(long id)
    {
        return (await GetMediaFolderAsync(id))?.GetDTO();
    }

    async Task<MediaFolderDTO?> IClientDatabaseService.GetMediaFolderFromPathAsync(string path)
    {
        return (await GetMediaFolderFromPathAsync(path))?.GetDTO();
    }

    async Task<MediaFileDTO?> IClientDatabaseService.GetMediaFileAsync(long mediaId)
    {
        return (await GetMediaByIdAsync(mediaId))?.GetDTO();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposed)
        {
            if (disposing)
            {
                // Dispose of managed resources
                dbContext.Dispose();
            }

            disposed = true;
        }
    }

    private async Task ValidateCollectionRemovalAsync(long collectionId, IReadOnlyCollection<long> mediaIds)
    {
        var collection = await dbContext.Collections.FindAsync(collectionId) ??
                         throw new ArgumentException("Collection not found");
        if (collection.ImageGroupSize <= 1)
            return;

        var activeItemCount = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId && !item.MediaFile.IsDeleted)
            .CountAsync();
        var removedActiveItemCount = await dbContext.Set<CollectionItem>()
            .Where(item => item.CollectionId == collectionId && mediaIds.Contains(item.MediaFileId) &&
                           !item.MediaFile.IsDeleted)
            .CountAsync();
        var remainingItemCount = activeItemCount - removedActiveItemCount;
        if (remainingItemCount % collection.ImageGroupSize != 0)
        {
            throw new InvalidOperationException(
                $"The collection requires images to remain in groups of {collection.ImageGroupSize}. " +
                $"Removing these images would leave {remainingItemCount} images.");
        }
    }

    private static async Task<List<string>> GetBestNameMatchesAsync(IQueryable<string> names, string search, int limit)
    {
        var searchLower = search.Trim().ToLowerInvariant();

        // If using different cases in search, then prefer exact case results
        var hasUppercaseSearch = search.Any(char.IsUpper);
        limit = Math.Clamp(limit, 1, 200);

        return await names
            .OrderBy(name => name.ToLower().StartsWith(searchLower) ? 0 : 1)
            .ThenBy(name => hasUppercaseSearch && name.Contains(search) ? 0 : 1)
            .ThenBy(name => name.ToLower().IndexOf(searchLower))
            .ThenBy(name => name.Length)
            .ThenBy(name => name)
            .Take(limit)
            .ToListAsync();
    }

    /// <summary>
    ///   Finds the collection to split media to or creates it in the same folders as the source collection
    /// </summary>
    private async Task<(Collection Collection, bool Created)> GetOrCreateSplitTargetAsync(CollectionSplitTarget target,
        Collection source)
    {
        if (target.CollectionId != null)
        {
            var existing = await dbContext.Collections.FirstOrDefaultAsync(c => c.Id == target.CollectionId.Value) ??
                           throw new ArgumentException($"Target collection {target.CollectionId} not found");
            return (existing, false);
        }

        var name = (target.CollectionName ?? string.Empty).TrimOrThrowIfEmpty();
        if (name.Length > 200)
            throw new ArgumentException("Collection name is too long");

        // Deleted collections still reserve their name
        var lowerName = name.ToLowerInvariant();
        var collection = await dbContext.Collections.IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.NameLowerCase == lowerName);
        if (collection is { IsDeleted: true })
            throw new InvalidOperationException($"The target collection '{collection.Name}' is deleted.");

        if (collection != null)
            return (collection, false);

        collection = new Collection(name);
        foreach (var folder in source.Folders)
            collection.Folders.Add(folder);

        if (collection.Folders.Count == 0)
        {
            collection.Folders.Add(await dbContext.MediaFolders.FindAsync(MediaFolder.RootFolderId) ??
                                   throw new InvalidOperationException("Root folder not found"));
        }

        await dbContext.Collections.AddAsync(collection);
        await SaveAsync();
        return (collection, true);
    }

    private async Task<List<int>> GetAvailableCollectionSequenceNumbersAsync(long collectionId, int count)
    {
        var usedSequenceNumbers = await dbContext.Set<CollectionItem>()
            .IgnoreQueryFilters()
            .Where(item => item.CollectionId == collectionId)
            .Select(item => item.SequenceNumber)
            .ToHashSetAsync();

        foreach (var entry in dbContext.ChangeTracker.Entries<CollectionItem>())
        {
            if (entry.Entity.CollectionId == collectionId && entry.State != EntityState.Deleted)
                usedSequenceNumbers.Add(entry.Entity.SequenceNumber);
        }

        var nextSequenceNumber = usedSequenceNumbers.Count == 0 ? 0 : usedSequenceNumbers.Max();
        var availableSequenceNumbers = new List<int>(count);
        while (availableSequenceNumbers.Count < count)
        {
            if (nextSequenceNumber == int.MaxValue)
                throw new InvalidOperationException("No collection sequence numbers remain.");

            ++nextSequenceNumber;
            if (usedSequenceNumbers.Add(nextSequenceNumber))
                availableSequenceNumbers.Add(nextSequenceNumber);
        }

        return availableSequenceNumbers;
    }

    private async Task AddRecentImportSectionAsync(string name)
    {
        var lowercaseName = name.ToLowerInvariant();
        var recentSection = await dbContext.RecentImportSections
            .FirstOrDefaultAsync(section => section.NameLowercase == lowercaseName);

        if (recentSection == null)
        {
            recentSection = new RecentImportSection(name);
            await dbContext.RecentImportSections.AddAsync(recentSection);
        }

        recentSection.LastUsed = DateTime.UtcNow;

        var oldSections = await dbContext.RecentImportSections
            .OrderByDescending(section => section.LastUsed)
            .ThenByDescending(section => section.Id)
            .Skip(100)
            .ToListAsync();
        if (oldSections.Count > 0)
        {
            dbContext.RecentImportSections.RemoveRange(oldSections);
        }

        // Saving just once here at the end to save on some DB writes
        await SaveAsync();
    }

    private static void MergeAppliedTagReferences<TEntity>(ICollection<TEntity> sourceReferences,
        ICollection<TEntity> targetReferences)
    {
        foreach (var reference in sourceReferences.ToList())
        {
            sourceReferences.Remove(reference);
            if (!targetReferences.Contains(reference))
                targetReferences.Add(reference);
        }
    }

    private async Task<AppliedTag> GetOrCreateAppliedTagAsync(long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var requestedModifierIds = modifierIds?.Distinct().OrderBy(id => id).ToList() ?? [];
        var candidates = await dbContext.AppliedTags.Include(tag => tag.Modifiers)
            .Where(tag => tag.TagId == tagId && tag.CombinedWithId == combinedWithAppliedTagId &&
                          tag.CombineWord == combineWord)
            .ToListAsync();
        foreach (var trackedTag in dbContext.ChangeTracker.Entries<AppliedTag>()
                     .Where(entry => entry.State != EntityState.Deleted)
                     .Select(entry => entry.Entity)
                     .Where(tag => tag.TagId == tagId && tag.CombinedWithId == combinedWithAppliedTagId &&
                                   tag.CombineWord == combineWord))
        {
            if (!candidates.Contains(trackedTag))
                candidates.Add(trackedTag);
        }

        var existing = candidates.FirstOrDefault(tag => tag.Modifiers.Select(modifier => modifier.Id)
            .OrderBy(id => id).SequenceEqual(requestedModifierIds));
        if (existing != null)
            return existing;

        var appliedTag = new AppliedTag(tagId)
        {
            CombinedWithId = combinedWithAppliedTagId,
            CombineWord = combineWord,
        };
        if (requestedModifierIds.Count > 0)
        {
            var modifiers = await dbContext.TagModifiers.Where(modifier => requestedModifierIds.Contains(modifier.Id))
                .ToListAsync();
            foreach (var modifier in modifiers)
                appliedTag.Modifiers.Add(modifier);
        }

        dbContext.AppliedTags.Add(appliedTag);
        return appliedTag;
    }

    private static bool AreEquivalentAppliedTags(AppliedTag first, AppliedTag second)
    {
        return first.TagId == second.TagId && first.CombinedWithId == second.CombinedWithId &&
               string.Equals(first.CombineWord, second.CombineWord, StringComparison.Ordinal) &&
               first.Modifiers.Select(modifier => modifier.Id).Order()
                   .SequenceEqual(second.Modifiers.Select(modifier => modifier.Id).Order());
    }

    private async Task<AppliedTag> GetOrCreateAppliedTagAsync(AppliedTagDTO dto)
    {
        var combinedWithId = dto.CombinedWith == null
            ? dto.CombinedWithId
            : await GetOrCreateAppliedTagIdAsync(dto.CombinedWith);
        return await GetOrCreateAppliedTagAsync(dto.TagId, dto.Modifiers.Select(modifier => modifier.Id).ToList(),
            combinedWithId, dto.CombineWord);
    }

    private async Task<long> GetOrCreateAppliedTagIdAsync(AppliedTagDTO dto)
    {
        var tag = await GetOrCreateAppliedTagAsync(dto);
        if (tag.Id == 0)
            await SaveAsync();
        return tag.Id;
    }

    private async Task NotifyUploadSectionContentsUpdatedAfterDelayAsync(long sectionId)
    {
        // This is used to re-notify about a thing that clients might commonly miss otherwise

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await updateNotifier.NotifyUploadSectionContentsUpdated(sectionId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to send delayed contents update for upload section {SectionId}", sectionId);
        }
    }

    async Task<List<MissingTagDTO>> IClientDatabaseService.GetMissingTagsAsync()
    {
        return await (missingTagService?.GetMissingTagsAsync() ?? Task.FromResult(new List<MissingTagDTO>()));
    }

    private static string NormalizeTagText(string value)
    {
        var normalizedValue = value.TrimOrThrowIfEmpty().ToLowerInvariant();
        if (normalizedValue.Contains(','))
            throw new ArgumentException("Tags, tag modifiers, and aliases cannot contain ','");

        return normalizedValue;
    }
}
