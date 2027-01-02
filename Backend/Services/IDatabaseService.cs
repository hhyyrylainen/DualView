using DualView.Shared.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Backend.Models;

namespace Backend.Services;

/// <summary>
///   Full database access for purely on the server side. Also acts as the server equivalent of
///   <see cref="IClientDatabaseService"/>. All methods there must be also here
///   (implemented as calling our method variants and converting the results to DTO if needed).
/// </summary>
public interface IDatabaseService : IDatabaseCommonService, IDisposable
{
    public Task InitializeDatabaseAsync();

    /// <summary>
    ///   Saves all entity framework changes. Note that this won't send client notifications!
    /// </summary>
    /// <returns>Task</returns>
    public Task SaveAsync();

    public Task SaveViewTimestampsAsync(IReadOnlyDictionary<long, DateTime> mediaViews,
        IReadOnlyDictionary<long, DateTime> collectionViews, CancellationToken cancellationToken);

    // Web login
    public Task<WebLogin?> GetWebLoginAsync();

    /// <summary>
    ///   Replaces the web login password data
    /// </summary>
    /// <param name="passwordHash">Hash of the password or null to remove the password</param>
    /// <param name="securityStamp">New stamp that valid login cookies must have</param>
    public Task SetWebLoginAsync(string? passwordHash, string securityStamp);

    // Media folders
    public Task<List<MediaFolder>> GetMediaFoldersAsync(long? limitToParent = null);
    public Task<MediaFolder?> GetMediaFolderAsync(long id);
    public Task<MediaFolder?> GetMediaFolderAsync(string name, long? parentFolderId);

    public Task<MediaFolder> CreateMediaFolderAsync(string folderName, long parentId);
    public Task SaveMediaFolderAsync(MediaFolder folder);
    public Task<MediaFolder?> GetMediaFolderFromPathAsync(string path);

    public Task<List<Collection>> GetCollectionsInFolderAsync(long folderId);
    public Task<List<Collection>> GetCollectionsContainingMediaAsync(long mediaId);
    public Task<Collection?> GetCollectionByNameAsync(string name);

    // Collections
    public Task<Collection?> GetCollectionAsync(long id);
    public Task<MediaFile?> GetCollectionPreviewMediaAsync(long collectionId);
    public Task<List<MediaFile>> GetCollectionContents(long collectionId);
    public Task<CollectionBrowseInfoDTO> GetCollectionBrowseInfoAsync(long collectionId, long? mediaId = null);
    public Task<MediaFileDTO?> GetCollectionMediaAtIndexAsync(long collectionId, int index);
    public Task<CollectionSplitTargetInfoDTO> GetCollectionSplitTargetInfoAsync(long sourceCollectionId,
        string targetName);
    public Task<List<FolderPathDTO>> GetCollectionFolderPaths(long collectionId);
    public Task SaveCollectionAsync(Collection collection);
    public Task DeleteCollectionAsync(Collection collection);

    // Media
    public Task<MediaFile?> GetMediaByHashAsync(string hash);
    public Task<MediaFile?> GetMediaByIdAsync(long id);
    public Task<MediaFile?> GetMediaByIdIncludingDeletedAsync(long id);

    public Task SaveMediaFileAsync(MediaFile mediaFile);
    public Task<List<long>> GetAllMediaFileIdsAsync();
    public Task<List<long>> GetOrphanedMediaFilesAsync();
    public Task<List<Collection>> GetOrphanedCollectionsAsync();
    public Task<List<MediaFolder>> GetOrphanedMediaFoldersAsync();

    public Task<int> GetNextCollectionSequenceNumberAsync(long collectionId);

    public Task<List<MediaFile>> GetMediaFileSiblingsAsync(long mediaId);

    public Task<CollectionMediaRemovalPreview> PreviewCollectionMediaRemovalAsync(long collectionId,
        List<long> mediaIds);

    public Task<CollectionMediaRemovalResult> RemoveMediaFromCollectionAsync(long collectionId, List<long> mediaIds);
    public Task UndoCollectionMediaRemovalAsync(CollectionMediaRemovalResult removal);
    public Task<CollectionMediaRemovalResult> DeleteCollectionAndImagesAsync(long collectionId);
    public Task<List<Collection>> GetEligibleCollectionsForPurgeAsync(TimeSpan timeSinceDeletion);

    public Task<List<MediaFile>> GetDeletedMediaAsync(int limit, int offset = 0);
    public Task<List<MediaFolder>> GetDeletedMediaFoldersAsync(int limit);
    public Task<List<Collection>> GetDeletedCollectionsAsync(int limit);
    public Task<List<FolderPathDTO>> GetFolderParentFolderPaths(long folderId);
    public Task<string> GetMediaFolderPath(long folderId);

    public Task<Tuple<List<ConfiguredMediaInfo>, int>> GetMediaFolderContents(long folderId, int itemPage, int pageSize,
        FolderSortColumn sortColumn, SortDirection sortDirection, string? searchText = null, bool recursive = false);

    /// <summary>
    ///   Creates a new media file and adds it to a collection
    /// </summary>
    public Task<MediaFile> CreateMediaAsync(MediaFile mediaItem, long collectionId);

    /// <summary>
    ///   Creates a new media file and adds it to an upload section
    /// </summary>
    public Task<MediaFile> CreateMediaAsync(MediaFile mediaItem, string? sectionName);

    public Task<MediaFile> CreateMediaInUploadSectionAsync(MediaFile mediaItem, long sectionId);

    public Task<List<MediaFile>> GetEligibleMediaFilesForPurgeAsync(TimeSpan timeSinceDeletion);
    public Task<List<MediaFile>> GetEligibleTemporaryMediaFilesForPurgeAsync(TimeSpan timeSinceUpdate);

    // Upload sections
    public Task<UploadSection> GetOrCreateUploadSectionAsync(string? sectionName);
    public Task<List<UploadSection>> GetUploadSectionsAsync();
    public Task<List<RecentImportSectionDTO>> GetRecentImportSectionsAsync();
    public Task<UploadSection?> GetUploadSectionAsync(long sectionId);
    public Task<UploadSection> CloneUploadSectionAsync(long sectionId);
    public Task SaveUploadSectionAsync(UploadSection section);
    public Task DeleteUploadSectionAsync(long sectionId);
    public Task RemoveMediaFromUploadSectionAsync(long sectionId, List<long> mediaIds);
    public Task ReorderUploadSectionAsync(long sectionId, List<long> mediaIds);
    public Task SetUploadSectionActiveAsync(long? sectionId);
    public Task<UploadSectionImportResultDTO> ImportUploadSectionAsync(long sectionId, List<long>? mediaIds);

    // Backend maintenance jobs
    public Task<MaintenanceJobRecord?> GetMaintenanceRecord(string name);
    public Task<MaintenanceJobRecord?> GetOldestMaintenanceJobToRun(DateTime afterTime);
    public Task CreateMaintenanceRecord(MaintenanceJobRecord record);
    public Task SaveMaintenanceRecord(MaintenanceJobRecord record);
    public Task DeleteMaintenanceRecord(MaintenanceJobRecord record);

    // Transaction handling to bundle operations
    public Task BeginTransaction();
    public Task CommitTransaction();
    public Task RollbackTransaction();

    // Advanced reloading
    public Task ReloadEntity(MediaFile mediaFile);

    // Tags
    public Task<List<Tag>> GetTagsAsync();
    public Task<Tag?> GetTagAsync(long id);
    public Task<Tag?> GetTagByNameAsync(string name);

    /// <summary>
    ///   Creates a tag along with its description and implications in a single save so that the tag is never
    ///   visible in a partially created state. Throws if the name conflicts with an existing tag or alias.
    /// </summary>
    public Task<long> CreateTagWithDetailsAsync(string name, TagCategory category, string? description,
        IReadOnlyCollection<long> impliedTagIds);

    public Task<List<TagModifier>> GetTagModifiersAsync();
    public Task<TagModifier?> GetTagModifierAsync(long id);
    public Task<TagModifier?> GetTagModifierByNameAsync(string name);
    public Task<List<TagSuperAlias>> GetTagSuperAliasesAsync();
    public Task CreateTagSuperAliasAsync(string alias, string expanded);
    public Task UpdateTagSuperAliasAsync(string originalAlias, string alias, string expanded);

    // Applied Tags
    public Task<List<AppliedTag>> GetMediaAppliedTagsAsync(long mediaId);
    public Task<Dictionary<long, List<AppliedTagDTO>>> GetCollectionMediaAppliedTagsAsync(long collectionId);
    public Task AddParsedAppliedTagsToMediaAsync(List<long> mediaIds, List<AppliedTagDTO> appliedTags);
    public Task<List<AppliedTag>> GetCollectionAppliedTagsAsync(long collectionId);
    public Task<List<AppliedTag>> GetUploadSectionAppliedTagsAsync(long sectionId);
    public Task<AppliedTag?> GetAppliedTagAsync(long id);
    public Task DeleteOrphanedAppliedTagsAsync();

    public Task<Tag?> GetTagByNameOrAliasAsync(string name);
    public Task<TagBreakRule?> GetTagBreakRuleByStrAsync(string str);
    public Task<string?> GetTagSuperAliasAsync(string alias);
    public Task<TagParseLookupData> GetTagParseLookupDataAsync();

    public Task<List<Tag>> SearchTagsWildcardAsync(string search);
    public Task<List<string>> SelectTagNamesWildcardAsync(string pattern, int maxCount = 50);
    public Task<List<string>> SelectTagAliasesWildcardAsync(string pattern, int maxCount = 50);
    public Task<List<string>> SelectTagModifierNamesWildcardAsync(string pattern, int maxCount = 50);
    public Task<List<string>> SelectTagBreakRulesByStrWildcardAsync(string pattern, int maxCount = 50);
    public Task<List<string>> SelectTagSuperAliasWildcardAsync(string pattern, int maxCount = 50);

    // Import & Galleries
    public Task<MediaImportInfo?> GetMediaImportInfoAsync(long mediaId);
    public Task SaveMediaImportInfoAsync(MediaImportInfo importInfo);
    public Task<List<DownloadGallery>> GetDownloadGalleriesAsync();
    public Task<DownloadGallery?> GetDownloadGalleryAsync(long id);
    public Task<DownloadGallery?> GetDownloadGalleryByUrlAsync(string url);
    public Task<DownloadGallery?> GetDownloadGalleryByCanonicalUrlAsync(string canonicalUrl);
    public Task<long> CreateDownloadGalleryAsync(string galleryUrl, string canonicalUrl);
    public Task<FoundMedia?> GetFoundMediaAsync(long id);
    public Task SaveFoundMediaAsync(FoundMedia media);
    public Task<ScannedCollection?> GetScannedCollectionByCanonicalUrlAsync(string canonicalUrl);
    public Task<ScannedCollection?> GetScannedCollectionAsync(long id);
    public Task<List<ScannedCollection>> GetScannedCollectionsAsync();
    public Task<int> DeleteScannedCollectionsOlderThanAsync(DateTime cutoff, CancellationToken cancellationToken);
    public Task<ScannedCollectionStatusDTO?> GetScannedCollectionStatusAsync(long id);
    public Task CreateScannedCollectionAsync(ScannedCollection collection);
    public Task SaveScannedCollectionAsync(ScannedCollection collection);
    public Task DeleteScannedCollectionAsync(ScannedCollection collection);

    // Ignored Duplicates
    public Task AddIgnoredDuplicateAsync(long mediaId1, long mediaId2);
    public Task RemoveIgnoredDuplicateAsync(long mediaId1, long mediaId2);
    public Task<bool> IsIgnoredDuplicateAsync(long mediaId1, long mediaId2);

    public Task<bool> IsIgnoredTagAsync(string tag);
}
