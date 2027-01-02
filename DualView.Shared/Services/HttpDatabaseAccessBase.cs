using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using static DualView.Shared.Utils.HttpResponseUtils;

namespace DualView.Shared.Services;

/// <summary>
///   Over HTTP calls to the database (from the clients).
/// </summary>
public abstract class HttpDatabaseAccessBase : IClientDatabaseService
{
    protected readonly HttpClient HttpClient;

    protected HttpDatabaseAccessBase(HttpClient httpClient)
    {
        HttpClient = httpClient;
    }

    public async Task<List<DualViewSettings>> GetDualViewSettingsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<DualViewSettings>>("api/v1/runnerSettings") ??
               new List<DualViewSettings>();
    }

    public async Task<DualViewSettings?> GetDualViewSettingsAsync(int id)
    {
        return await HttpClient.GetFromJsonAsync<DualViewSettings>($"api/v1/runnerSettings/{id}");
    }

    public async Task SaveDualViewSettingsAsync(DualViewSettings settings)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/runnerSettings/{settings.Id}", settings);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddNewDualViewSettingsAsync(DualViewSettings settings)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/runnerSettings", settings);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);

        var id = int.Parse(await response.Content.ReadAsStringAsync());
        settings.Id = id;
    }

    public async Task<DualViewSettings> GetAppSettingsAsync()
    {
        return await HttpClient.GetFromJsonAsync<DualViewSettings>("api/v1/settings") ?? new DualViewSettings();
    }

    public async Task SaveAppSettingsAsync(DualViewSettings settings)
    {
        var response = await HttpClient.PutAsJsonAsync("api/v1/settings", settings);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<MediaFolderInfo>> GetMediaFoldersAsync(long? limitToParent = null)
    {
        if (limitToParent.HasValue)
        {
            return await HttpClient.GetFromJsonAsync<List<MediaFolderInfo>>(
                       $"api/v1/mediaFolder?parentFolderId={limitToParent}") ??
                   throw new Exception("Failed to get folders");
        }

        return await HttpClient.GetFromJsonAsync<List<MediaFolderInfo>>("api/v1/mediaFolder") ??
               throw new Exception("Failed to get folders");
    }

    public async Task RenameMediaFolder(long folderId, string folderName)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/mediaFolder/{folderId}/rename", folderName);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task SetCollectionImageGroupSizeAsync(long collectionId, int imageGroupSize)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/collection/{collectionId}/imageGroupSize",
            imageGroupSize);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<MediaFolderDTO?> GetMediaFolderAsync(long id)
    {
        return await HttpClient.GetFromJsonAsync<MediaFolderDTO>($"api/v1/mediaFolder/{id}");
    }

    public async Task<MediaFolderDTO?> GetMediaFolderFromPathAsync(string path)
    {
        return await HttpClient.GetFromJsonAsync<MediaFolderDTO?>("api/v1/mediaFolder/atPath?path=" +
                                                                  UrlEncoder.Default.Encode(path));
    }

    public async Task<Tuple<List<CollectionDTO>, int>> GetFolderCollections(long folderId, int page, int pageSize)
    {
        return await HttpClient.GetFromJsonAsync<Tuple<List<CollectionDTO>, int>>(
                   $"api/v1/mediaFolder/{folderId}/collections?page={page}&pageSize={pageSize}") ??
               throw new Exception("Failed to get collections");
    }

    public async Task<List<string>> SearchUploadTargetNamesAsync(string search, int limit = 100)
    {
        return await HttpClient.GetFromJsonAsync<List<string>>(
                   $"api/v1/uploadSection/targetNames?search={Uri.EscapeDataString(search)}&limit={limit}") ??
               new List<string>();
    }

    public async Task<Tuple<List<MediaFileDTO>, int>> GetCollectionContents(long collectionId, int page, int pageSize,
        CollectionSortColumn sortColumn = CollectionSortColumn.CollectionOrder,
        SortDirection sortDirection = SortDirection.Ascending, string? search = null)
    {
        var url =
            $"api/v1/collection/{collectionId}/contents?page={page}&pageSize={pageSize}&sortColumn={sortColumn}&sortDirection={sortDirection}";

        if (!string.IsNullOrEmpty(search))
        {
            url += $"&search={UrlEncoder.Default.Encode(search)}";
        }

        return await HttpClient.GetFromJsonAsync<Tuple<List<MediaFileDTO>, int>>(url) ??
               throw new Exception("Failed to get media");
    }

    public async Task<List<MediaFileDTO>> GetCollectionContents(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<List<MediaFileDTO>>($"api/v1/collection/{collectionId}/allContents") ??
               new List<MediaFileDTO>();
    }

    public async Task<CollectionBrowseInfoDTO> GetCollectionBrowseInfoAsync(long collectionId, long? mediaId = null)
    {
        var url = $"api/v1/collection/{collectionId}/browseInfo";
        if (mediaId.HasValue)
            url += $"?mediaId={mediaId.Value}";

        return await HttpClient.GetFromJsonAsync<CollectionBrowseInfoDTO>(url) ??
               throw new Exception("Failed to get collection browse information");
    }

    public Task<MediaFileDTO?> GetCollectionMediaAtIndexAsync(long collectionId, int index)
    {
        return HttpClient.GetFromJsonAsync<MediaFileDTO>($"api/v1/collection/{collectionId}/browse/{index}");
    }

    public async Task<MediaFileDTO?> GetMediaFileAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<MediaFileDTO?>($"api/v1/media/{mediaId}");
    }

    public async Task<CollectionDTO?> GetCollectionAsync(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<CollectionDTO?>($"api/v1/collection/{collectionId}");
    }

    public async Task<List<long>> GetMediaCollectionsAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<List<long>>($"api/v1/media/{mediaId}/collections") ??
               new List<long>();
    }

    public async Task<List<CollectionDTO>> GetCollectionsContainingMediaAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<List<CollectionDTO>>($"api/v1/media/{mediaId}/collectionDetails") ??
               new List<CollectionDTO>();
    }

    public async Task<List<MediaFileDTO>> GetMediaFileSiblingsAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<List<MediaFileDTO>>($"api/v1/media/{mediaId}/siblings") ??
               new List<MediaFileDTO>();
    }

    public async Task<List<FolderPathDTO>> GetCollectionFolderPaths(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<List<FolderPathDTO>>(
                   $"api/v1/collection/{collectionId}/folderPaths") ??
               new List<FolderPathDTO>();
    }

    public async Task<List<FolderPathDTO>> GetFolderParentFolderPaths(long folderId)
    {
        return await HttpClient.GetFromJsonAsync<List<FolderPathDTO>>(
                   $"api/v1/mediaFolder/{folderId}/parentFolderPaths") ??
               new List<FolderPathDTO>();
    }

    public async Task<string> GetMediaFolderPath(long folderId)
    {
        return await HttpClient.GetStringAsync($"api/v1/mediaFolder/{folderId}/path");
    }

    public async Task<MediaFileDTO> CreateMediaFileAsync(MediaFileDTO mediaFile, long collectionId)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/media?collectionId={collectionId}", mediaFile);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);

        return await response.Content.ReadFromJsonAsync<MediaFileDTO>() ??
               throw new Exception("Failed to read media create response");
    }

    public async Task SaveMediaFileAsync(MediaFileDTO media)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/media/{media.Id}", media);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<bool> SetMediaKeepStatusAsync(long mediaId, bool keep)
    {
        var response = await HttpClient.PostAsync($"api/v1/media/{mediaId}/keepStatus?keep={keep}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);

        return response.StatusCode == HttpStatusCode.Created;
    }

    public async Task<bool> IsMediaSafeToDeleteAsync(long mediaId)
    {
        var response = await HttpClient.GetAsync($"api/v1/media/{mediaId}/safeToDelete");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);

        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task DeleteMediaAsync(long mediaId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/media/{mediaId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<long> CreateMediaFolder(string folderName, long parentId)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/mediaFolder",
            new CreateFolderRequest(folderName) { ParentFolderId = parentId });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        var idString = await response.Content.ReadAsStringAsync();
        return long.Parse(idString);
    }

    public async Task<long> CreateCollection(string collectionName, long folderId)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/mediaFolder/{folderId}/collections", collectionName);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        var idString = await response.Content.ReadAsStringAsync();
        return long.Parse(idString);
    }

    public async Task RenameCollection(long collectionId, string collectionName)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/collection/{collectionId}/rename", collectionName);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddCollectionToFolder(long collectionId, long folderId)
    {
        var response = await HttpClient.PostAsync($"api/v1/collection/{collectionId}/addToFolder/{folderId}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddFolderToFolder(long folderId, long parentFolderId)
    {
        var response = await HttpClient.PostAsync($"api/v1/mediaFolder/{folderId}/addToFolder/{parentFolderId}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveCollectionFromFolder(long collectionId, long folderId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/collection/{collectionId}/removeFromFolder/{folderId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveFolderFromFolder(long folderId, long parentFolderId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/mediaFolder/{folderId}/removeFromFolder/{parentFolderId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddMediaToCollection(List<long> mediaIds, long collectionId, int firstSequenceNumber,
        List<int>? sequenceNumbers = null)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/addMedia",
            new CollectionMediaImportRequest
            {
                MediaIds = mediaIds,
                FirstSequenceNumber = firstSequenceNumber,
                SequenceNumbers = sequenceNumbers,
            });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveMediaFromCollection(long mediaId, long collectionId)
    {
        var response = await HttpClient.PostAsync(
            $"api/v1/collection/{collectionId}/removeMedia?mediaId={mediaId}",
            null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task SplitCollectionAsync(long collectionId, CollectionSplitRequest request)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/split", request);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<string>> SearchCollectionNamesAsync(string search, int limit = 100)
    {
        return await HttpClient.GetFromJsonAsync<List<string>>(
                   $"api/v1/collection/names?search={Uri.EscapeDataString(search)}&limit={limit}") ??
               new List<string>();
    }

    public async Task<CollectionSplitTargetInfoDTO> GetCollectionSplitTargetInfoAsync(long sourceCollectionId,
        string targetName)
    {
        return await HttpClient.GetFromJsonAsync<CollectionSplitTargetInfoDTO>(
                   $"api/v1/collection/{sourceCollectionId}/splitTarget?name={Uri.EscapeDataString(targetName)}") ??
               throw new Exception("Failed to get split target info");
    }

    public async Task<CollectionMediaRemovalPreview> PreviewCollectionMediaRemovalAsync(long collectionId,
        List<long> mediaIds)
    {
        var response =
            await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/previewRemoveMedia", mediaIds);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<CollectionMediaRemovalPreview>() ??
               throw new Exception("Failed to read collection removal preview");
    }

    public async Task<CollectionMediaRemovalResult> RemoveMediaFromCollectionAsync(long collectionId,
        List<long> mediaIds)
    {
        var response =
            await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/removeSelectedMedia", mediaIds);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<CollectionMediaRemovalResult>() ??
               throw new Exception("Failed to read collection removal result");
    }

    public async Task UndoCollectionMediaRemovalAsync(CollectionMediaRemovalResult removal)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/collection/undoRemoveMedia", removal);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<int> GetCollectionOrphanedMediaCountAsync(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<int>($"api/v1/collection/{collectionId}/orphanedMediaCount");
    }

    public async Task<CollectionMediaRemovalResult> DeleteCollectionAndImagesAsync(long collectionId)
    {
        var response = await HttpClient.PostAsync($"api/v1/collection/{collectionId}/deleteAndImages", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<CollectionMediaRemovalResult>() ??
               throw new Exception("Failed to read collection deletion result");
    }

    public async Task ReorderCollection(long collectionId, List<long> newImageOrderIds)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/reorder", newImageOrderIds);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task ReorderCollectionPageAsync(long collectionId, CollectionReorderRequest request)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/reorderPage", request);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<MediaFileDTO>> GetDeletedMediaAsync(int limit, int offset = 0)
    {
        return await HttpClient.GetFromJsonAsync<List<MediaFileDTO>>(
                   $"api/v1/media/deleted?limit={limit}&offset={offset}") ??
               new List<MediaFileDTO>();
    }

    public async Task<List<MediaFolderDTO>> GetDeletedMediaFoldersAsync(int limit)
    {
        return await HttpClient.GetFromJsonAsync<List<MediaFolderDTO>>($"api/v1/mediaFolder/deleted?limit={limit}") ??
               new List<MediaFolderDTO>();
    }

    public async Task<List<CollectionDTO>> GetDeletedCollectionsAsync(int limit)
    {
        return await HttpClient.GetFromJsonAsync<List<CollectionDTO>>($"api/v1/collection/deleted?limit={limit}") ??
               new List<CollectionDTO>();
    }

    public async Task RestoreMediaAsync(long mediaId)
    {
        var response = await HttpClient.PostAsync($"api/v1/media/{mediaId}/restore", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task PurgeMediaAsync(long mediaId)
    {
        var response = await HttpClient.PostAsync($"api/v1/media/{mediaId}/purge", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteMediaFolderAsync(long folderId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/mediaFolder/{folderId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RestoreMediaFolderAsync(long folderId)
    {
        var response = await HttpClient.PostAsync($"api/v1/mediaFolder/{folderId}/restore", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task PurgeMediaFolderAsync(long folderId)
    {
        var response = await HttpClient.PostAsync($"api/v1/mediaFolder/{folderId}/purge", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteCollectionAsync(long collectionId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/collection/{collectionId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RestoreCollectionAsync(long collectionId)
    {
        var response = await HttpClient.PostAsync($"api/v1/collection/{collectionId}/restore", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task PurgeCollectionAsync(long collectionId)
    {
        var response = await HttpClient.PostAsync($"api/v1/collection/{collectionId}/purge", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<ConfiguredMediaDTO?> GetConfiguredMediaAsync(long mediaConfigId, bool isView = true)
    {
        var media = await HttpClient.GetFromJsonAsync<MediaFileDTO?>
            ($"api/v1/media/{mediaConfigId}?isView={isView.ToString().ToLowerInvariant()}");
        return media != null ? new ConfiguredMediaDTO(media) : null;
    }

    public Task<MediaConfigFolderInfo> GetConfiguredMediaFoldersAsync(long mediaConfigId)
    {
        return Task.FromResult(new MediaConfigFolderInfo("Media", "Root"));
    }

    public async Task<List<ConfiguredMediaDTO>> GetConfiguredMediaSiblingsAsync(long mediaConfigId)
    {
        var siblings = await GetMediaFileSiblingsAsync(mediaConfigId);
        return siblings.Select(s => new ConfiguredMediaDTO(s)).ToList();
    }

    public async Task<Tuple<List<ConfiguredMediaInfo>, int>> GetMediaFolderContents(long folderId, int itemPage,
        int pageSize, FolderSortColumn sortColumn, SortDirection sortDirection, string? searchText = null,
        bool recursive = false)
    {
        var url =
            $"api/v1/mediaFolder/{folderId}/contents?page={itemPage}&pageSize={pageSize}&sortColumn={sortColumn}&" +
            $"sortDirection={sortDirection}";

        if (recursive)
        {
            url += "&recursive=true";
        }

        if (!string.IsNullOrWhiteSpace(searchText))
        {
            url += $"&searchText={Uri.EscapeDataString(searchText)}";
        }

        return await HttpClient.GetFromJsonAsync<Tuple<List<ConfiguredMediaInfo>, int>>(url) ??
               throw new Exception("Failed to get folder contents");
    }

    public Task AddMediaToFolder(long mediaConfigurationId, string folderPath, bool canCreateRootFolder = false)
    {
        return Task.CompletedTask;
    }

    public Task RemoveMediaFromFolder(long mediaConfigurationId, string folderPath)
    {
        return Task.CompletedTask;
    }

    public Task<ConfiguredMediaDTO> CreateConfiguredMediaAsync(long mediaId, string configName, List<string> folders)
    {
        throw new NotSupportedException();
    }

    public Task SaveConfiguredMediaAsync(ConfiguredMediaDTO media)
    {
        return SaveMediaFileAsync(media);
    }

    public async Task<ConfiguredMediaDTO?> GetPrimeConfiguredMediaFromFileAsync(long mediaFileId)
    {
        var media = await GetMediaFileAsync(mediaFileId);
        return media != null ? new ConfiguredMediaDTO(media) : null;
    }

    public async Task<bool> SetMediaRatingAsync(long mediaId, bool isFavorited, int stars)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/media/{mediaId}/rating", new { isFavorited, stars });
        return response.IsSuccessStatusCode;
    }

    public async Task AddMediaToUploadSectionAsync(long mediaId, long sectionId, int index)
    {
        var response = await HttpClient.PostAsync(
            $"api/v1/uploadSection/{sectionId}/addMedia?mediaId={mediaId}&index={index}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddMediaToActiveUploadSectionAsync(List<long> mediaIds)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/uploadSection/active/addMedia", mediaIds);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<int> GetNextUploadSectionIndexAsync(long sectionId)
    {
        return await HttpClient.GetFromJsonAsync<int>($"api/v1/uploadSection/{sectionId}/nextIndex");
    }

    public async Task SetMediaTemporaryStatusAsync(long mediaId, bool isTemporary)
    {
        var response =
            await HttpClient.PostAsync($"api/v1/media/{mediaId}/temporaryStatus?isTemporary={isTemporary}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<UploadSectionDTO>> GetUploadSectionsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<UploadSectionDTO>>("api/v1/uploadSection") ?? new();
    }

    public async Task<List<RecentImportSectionDTO>> GetRecentImportSectionsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<RecentImportSectionDTO>>("api/v1/uploadSection/recent") ?? new();
    }

    public Task<UploadSectionDTO?> GetUploadSectionAsync(long sectionId)
    {
        return HttpClient.GetFromJsonAsync<UploadSectionDTO>($"api/v1/uploadSection/{sectionId}");
    }

    public async Task<UploadSectionDTO> CloneUploadSectionAsync(long sectionId)
    {
        var response = await HttpClient.PostAsync($"api/v1/uploadSection/{sectionId}/clone", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<UploadSectionDTO>() ??
               throw new Exception("Couldn't get cloned section");
    }

    public async Task<UploadSectionDTO> GetOrCreateUploadSectionAsync(string? name)
    {
        var response = await HttpClient.PostAsync(
            $"api/v1/uploadSection/getOrCreate?name={Uri.EscapeDataString(name ?? string.Empty)}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        var id = await response.Content.ReadFromJsonAsync<long>();
        return (await GetUploadSectionAsync(id)) ?? throw new Exception("Couldn't get just created section");
    }

    public async Task SaveUploadSectionAsync(UploadSectionDTO section)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/uploadSection/{section.Id}", section);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteUploadSectionAsync(long sectionId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/uploadSection/{sectionId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveMediaFromUploadSectionAsync(long sectionId, List<long> mediaIds)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/uploadSection/{sectionId}/removeMedia",
            new UploadSectionMediaRequest { MediaIds = mediaIds });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task ReorderUploadSectionAsync(long sectionId, List<long> mediaIds)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/uploadSection/{sectionId}/reorder",
            new UploadSectionMediaRequest { MediaIds = mediaIds });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task SetUploadSectionActiveAsync(long? sectionId)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/uploadSection/active", sectionId);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<UploadSectionImportResultDTO> ImportUploadSectionAsync(long sectionId, List<long>? mediaIds)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/uploadSection/{sectionId}/import", mediaIds);
        if (response.IsSuccessStatusCode)
        {
            return await response.Content.ReadFromJsonAsync<UploadSectionImportResultDTO>() ??
                   throw new Exception("Failed to read import result");
        }

        var description = await ReadErrorDescriptionAsync(response);
        throw new HttpRequestException(description, null, response.StatusCode);
    }

    // Tags
    public async Task<long> CreateTagAsync(string name, TagCategory category)
    {
        var response =
            await HttpClient.PostAsJsonAsync("api/v1/tag", new CreateTagRequest { Name = name, Category = category });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task UpdateTagAsync(long id, string? name, string? description, TagCategory? category,
        long? exampleMediaId)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/tag/{id}",
            new UpdateTagRequest
                { Name = name, Description = description, Category = category, ExampleMediaId = exampleMediaId });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteTagAsync(long id)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/tag/{id}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task MergeTagAsync(long id, long targetTagId)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/tag/{id}/merge",
            new MergeTagRequest { TargetTagId = targetTagId });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<TagDTO>> GetAllTagsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<TagDTO>>("api/v1/tag") ?? new List<TagDTO>();
    }

    public async Task<TagDTO?> GetTagAsync(long id)
    {
        return await HttpClient.GetFromJsonAsync<TagDTO?>($"api/v1/tag/{id}");
    }

    public async Task<List<TagDTO>> SearchTagsWildcardAsync(string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return new List<TagDTO>();

        return await HttpClient.GetFromJsonAsync<List<TagDTO>>(
                   $"api/v1/tag/search?search={Uri.EscapeDataString(search)}") ??
               new List<TagDTO>();
    }

    public async Task<TagDTO?> GetTagByNameAsync(string name)
    {
        return await HttpClient.GetFromJsonAsync<TagDTO?>($"api/v1/tag/byName?name={Uri.EscapeDataString(name)}");
    }

    public async Task<AppliedTagDTO?> ParseTagAsync(string tag)
    {
        return await HttpClient.GetFromJsonAsync<AppliedTagDTO?>(
            $"api/v1/tag/parse?tag={Uri.EscapeDataString(tag)}");
    }

    public async Task<Dictionary<string, AppliedTagDTO>> ParseTagsBatchAsync(List<string> tags,
        bool tryUnderscoreAsSpace = false)
    {
        if (tags.Count == 0)
            return new Dictionary<string, AppliedTagDTO>(StringComparer.OrdinalIgnoreCase);

        var response = await HttpClient.PostAsJsonAsync("api/v1/tag/parseBatch",
            new ParseTagsBatchRequest
            {
                Tags = tags,
                TryUnderscoreAsSpace = tryUnderscoreAsSpace,
            });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);

        return await response.Content.ReadFromJsonAsync<Dictionary<string, AppliedTagDTO>>() ??
               new Dictionary<string, AppliedTagDTO>(StringComparer.OrdinalIgnoreCase);
    }

    public async Task<List<string>> GetTagSuggestionsAsync(string search, int maxCount = 100)
    {
        return await HttpClient.GetFromJsonAsync<List<string>>(
                   $"api/v1/tag/suggestions?search={Uri.EscapeDataString(search)}&maxCount={maxCount}") ??
               new List<string>();
    }

    public async Task<long> CreateTagModifierAsync(string name)
    {
        var response =
            await HttpClient.PostAsJsonAsync("api/v1/tagModifier", new CreateModifierRequest { Name = name });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task UpdateTagModifierAsync(long id, string? name, string? description)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/tagModifier/{id}",
            new UpdateModifierRequest { Name = name, Description = description });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteTagModifierAsync(long id)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/tagModifier/{id}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<string>> GetTagAliasesAsync(long tagId)
    {
        return await HttpClient.GetFromJsonAsync<List<string>>($"api/v1/tag/{tagId}/alias") ?? new List<string>();
    }

    public async Task<long?> GetTagIdByAliasAsync(string alias)
    {
        return await HttpClient.GetFromJsonAsync<long?>(
            $"api/v1/tag/aliasOwner?alias={Uri.EscapeDataString(alias)}");
    }

    public async Task<List<TagDTO>> GetTagImpliesAsync(long tagId)
    {
        return await HttpClient.GetFromJsonAsync<List<TagDTO>>($"api/v1/tag/{tagId}/imply") ?? new List<TagDTO>();
    }

    public async Task<List<TagModifierDTO>> GetAllTagModifiersAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<TagModifierDTO>>("api/v1/tagModifier") ??
               new List<TagModifierDTO>();
    }

    public async Task<TagModifierDTO?> GetTagModifierAsync(long id)
    {
        return await HttpClient.GetFromJsonAsync<TagModifierDTO?>($"api/v1/tagModifier/{id}");
    }

    public async Task<List<TagSuperAliasDTO>> GetAllTagSuperAliasesAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<TagSuperAliasDTO>>("api/v1/tagSuperAlias") ??
               new List<TagSuperAliasDTO>();
    }

    public async Task CreateTagSuperAliasAsync(string alias, string expanded)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/tagSuperAlias",
            new CreateTagSuperAliasRequest { Alias = alias, Expanded = expanded });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task UpdateTagSuperAliasAsync(string originalAlias, string alias, string expanded)
    {
        var response = await HttpClient.PutAsJsonAsync(
            $"api/v1/tagSuperAlias?originalAlias={Uri.EscapeDataString(originalAlias)}",
            new UpdateTagSuperAliasRequest { Alias = alias, Expanded = expanded });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task CreateTagAliasAsync(long tagId, string alias)
    {
        var response =
            await HttpClient.PostAsJsonAsync($"api/v1/tag/{tagId}/alias", new CreateTagAliasRequest { Alias = alias });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteTagAliasAsync(long tagId, string alias)
    {
        var response =
            await HttpClient.DeleteAsync($"api/v1/tag/{tagId}/alias?alias={UrlEncoder.Default.Encode(alias)}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AddTagImplicationAsync(long tagId, long impliedTagId)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/tag/{tagId}/imply",
            new AddImplicationRequest { ImpliedTagId = impliedTagId });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveTagImplicationAsync(long tagId, long impliedTagId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/tag/{tagId}/imply/{impliedTagId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    // Applied Tags
    public async Task<long> AddAppliedTagToMediaAsync(long mediaId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/media/{mediaId}/appliedTag",
            new AddAppliedTagRequest
            {
                TagId = tagId, ModifierIds = modifierIds, CombinedWithAppliedTagId = combinedWithAppliedTagId,
                CombineWord = combineWord
            });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task<long> AddParsedAppliedTagToMediaAsync(long mediaId, AppliedTagDTO appliedTag)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/media/{mediaId}/appliedTag",
            new AddAppliedTagRequest { ParsedTag = appliedTag });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task AddParsedAppliedTagsToMediaAsync(List<long> mediaIds, List<AppliedTagDTO> appliedTags)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/media/appliedTag/bulk",
            new AddParsedAppliedTagsToMediaRequest { MediaIds = mediaIds, AppliedTags = appliedTags });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task RemoveAppliedTagFromMediaAsync(long mediaId, long appliedTagId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/media/{mediaId}/appliedTag/{appliedTagId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<long> AddAppliedTagToCollectionAsync(long collectionId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/appliedTag",
            new AddAppliedTagRequest
            {
                TagId = tagId, ModifierIds = modifierIds, CombinedWithAppliedTagId = combinedWithAppliedTagId,
                CombineWord = combineWord
            });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task<long> AddParsedAppliedTagToCollectionAsync(long collectionId, AppliedTagDTO appliedTag)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/collection/{collectionId}/appliedTag",
            new AddAppliedTagRequest { ParsedTag = appliedTag });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task RemoveAppliedTagFromCollectionAsync(long collectionId, long appliedTagId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/collection/{collectionId}/appliedTag/{appliedTagId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<AppliedTagDTO>> GetMediaAppliedTagsAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<List<AppliedTagDTO>>($"api/v1/media/{mediaId}/appliedTag") ??
               new List<AppliedTagDTO>();
    }

    public async Task<List<AppliedTagDTO>> GetCollectionAppliedTagsAsync(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<List<AppliedTagDTO>>($"api/v1/collection/{collectionId}/appliedTag") ??
               new List<AppliedTagDTO>();
    }

    public async Task<Dictionary<long, List<AppliedTagDTO>>> GetCollectionMediaAppliedTagsAsync(long collectionId)
    {
        return await HttpClient.GetFromJsonAsync<Dictionary<long, List<AppliedTagDTO>>>(
                   $"api/v1/collection/{collectionId}/mediaAppliedTags") ??
               new Dictionary<long, List<AppliedTagDTO>>();
    }

    public async Task<List<AppliedTagDTO>> GetUploadSectionAppliedTagsAsync(long sectionId)
    {
        return await HttpClient.GetFromJsonAsync<List<AppliedTagDTO>>($"api/v1/uploadSection/{sectionId}/appliedTag") ??
               new List<AppliedTagDTO>();
    }

    public async Task<long> AddAppliedTagToUploadSectionAsync(long sectionId, long tagId, List<long>? modifierIds,
        long? combinedWithAppliedTagId, string? combineWord)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/uploadSection/{sectionId}/appliedTag",
            new AddAppliedTagRequest
            {
                TagId = tagId, ModifierIds = modifierIds,
                CombinedWithAppliedTagId = combinedWithAppliedTagId, CombineWord = combineWord
            });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task<long> AddParsedAppliedTagToUploadSectionAsync(long sectionId, AppliedTagDTO appliedTag)
    {
        var response = await HttpClient.PostAsJsonAsync($"api/v1/uploadSection/{sectionId}/appliedTag",
            new AddAppliedTagRequest { ParsedTag = appliedTag });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task RemoveAppliedTagFromUploadSectionAsync(long sectionId, long appliedTagId)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/uploadSection/{sectionId}/appliedTag/{appliedTagId}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    // Import & Galleries
    public async Task<MediaImportInfoDTO?> GetMediaImportInfoAsync(long mediaId)
    {
        return await HttpClient.GetFromJsonAsync<MediaImportInfoDTO?>($"api/v1/media/{mediaId}/importInfo");
    }

    public async Task<long> CreateDownloadGalleryAsync(string galleryUrl)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/downloadGallery", new { galleryUrl });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return long.Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task UpdateDownloadGalleryAsync(long id, string? targetPath, string? galleryName, bool? isDownloaded,
        string? tagsString)
    {
        var response = await HttpClient.PutAsJsonAsync($"api/v1/downloadGallery/{id}",
            new { targetPath, galleryName, isDownloaded, tagsString });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteDownloadGalleryAsync(long id)
    {
        var response = await HttpClient.DeleteAsync($"api/v1/downloadGallery/{id}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<DownloadGalleryDTO>> GetAllDownloadGalleriesAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<DownloadGalleryDTO>>("api/v1/downloadGallery") ??
               new List<DownloadGalleryDTO>();
    }

    public async Task<DownloadGalleryDTO?> GetDownloadGalleryAsync(long id)
    {
        return await HttpClient.GetFromJsonAsync<DownloadGalleryDTO?>($"api/v1/downloadGallery/{id}");
    }

    public async Task<List<ScannedCollectionDTO>> GetScannedCollectionsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<ScannedCollectionDTO>>("api/v1/scannedCollection") ?? new();
    }

    public Task<ScannedCollectionDTO?> GetScannedCollectionAsync(long id)
    {
        return HttpClient.GetFromJsonAsync<ScannedCollectionDTO>($"api/v1/scannedCollection/{id}");
    }

    public Task<ScannedCollectionStatusDTO?> GetScannedCollectionStatusAsync(long id)
    {
        return HttpClient.GetFromJsonAsync<ScannedCollectionStatusDTO>($"api/v1/scannedCollection/{id}/status");
    }

    public async Task SetScannedMediaSelectedAsync(long mediaId, bool selected)
    {
        using var response = await HttpClient.PostAsJsonAsync($"api/v1/scannedCollection/media/{mediaId}/selection",
            selected);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task SetScannedCollectionMediaSelectionAsync(long collectionId, bool selected)
    {
        using var response = await HttpClient.PostAsJsonAsync($"api/v1/scannedCollection/{collectionId}/selection",
            selected);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<List<MissingTagDTO>> GetMissingTagsAsync()
    {
        return await HttpClient.GetFromJsonAsync<List<MissingTagDTO>>("api/v1/missingTag") ?? new();
    }

    public async Task AddIgnoredTagAsync(string tag)
    {
        var response = await HttpClient.PostAsJsonAsync("api/v1/missingTag/ignore", tag);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task ClearIgnoredTagsAsync()
    {
        var response = await HttpClient.PostAsync("api/v1/missingTag/resetIgnored", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }
}
