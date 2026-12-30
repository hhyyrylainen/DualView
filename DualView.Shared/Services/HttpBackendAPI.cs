using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using DualView.Shared.Utils;
using static DualView.Shared.Utils.HttpResponseUtils;

namespace DualView.Shared.Services;

public class HttpBackendAPI : IBackendAPI
{
    protected readonly HttpClient HttpClient;

    protected HttpBackendAPI(HttpClient httpClient)
    {
        HttpClient = httpClient;
    }

    public async Task<string> RegenerateBrowserPluginAccessKey()
    {
        var response = await HttpClient.PostAsync("api/v1/settings/regenerateBrowserPluginAccessKey", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        var accessKey = (await response.Content.ReadAsStringAsync()).Trim();
        return string.IsNullOrEmpty(accessKey)
            ? throw new InvalidOperationException("The server returned an empty browser plugin access key")
            : accessKey;
    }

    public async Task<MediaFileDTO> ImportMedia(string fileName, Stream data, string? sectionName,
        string? sourcePath = null)
    {
        var url = $"api/v1/media/import?sectionName={Uri.EscapeDataString(sectionName ?? "")}";

        if (!string.IsNullOrEmpty(sourcePath))
        {
            url += $"&sourcePath={Uri.EscapeDataString(sourcePath)}";
        }
        else
        {
            throw new ArgumentException("sourcePath cannot be null or empty");
        }

        var response = await HttpClient.PostAsync(
            url,
            new MultipartFormDataContent
            {
                { new StreamContent(data), "file", fileName }
            });

        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        var content = await response.Content.ReadFromJsonAsync<MediaFileDTO>() ??
                      throw new Exception("Failed to deserialize response");
        return content;
    }

    public async Task<MediaFileDTO> RedetectMediaType(long mediaId)
    {
        using var response = await HttpClient.PostAsync($"api/v1/media/{mediaId}/redetectType", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<MediaFileDTO>() ??
               throw new Exception("Failed to deserialize response");
    }

    public async Task<MediaPreview> PreviewMediaChanges(MediaFileDTO changedMedia,
        CancellationToken cancellationToken = default)
    {
        using var response = await HttpClient.PostAsJsonAsync($"api/v1/media/{changedMedia.Id}/previewChanges",
            changedMedia, cancellationToken);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return new MediaPreview(await response.Content.ReadAsByteArrayAsync(cancellationToken),
            response.Content.Headers.ContentType?.MediaType);
    }

    public async Task<OperationStatusUpdate> GetOperationStatus(long operationId)
    {
        return await HttpClient.GetFromJsonAsync<OperationStatusUpdate>($"api/v1/operation/{operationId}") ??
               new OperationStatusUpdate(-1, "Couldn't reach backend")
               {
                   Error = true,
               };
    }

    public async Task<bool> PauseOperation(long operationId)
    {
        var response = await HttpClient.PostAsync($"api/v1/operation/{operationId}/pause", null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> ResumeOperation(long operationId)
    {
        var response = await HttpClient.PostAsync($"api/v1/operation/{operationId}/resume", null);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CancelOperation(long operationId)
    {
        var response = await HttpClient.PostAsync($"api/v1/operation/{operationId}/cancel", null);
        return response.IsSuccessStatusCode;
    }

    public async Task ClearCurrentMissingTagDetections()
    {
        var response = await HttpClient.PostAsync("api/v1/missingTag/clearCurrent", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task QuickCreateMissingTag(string tag, QuickTagType type)
    {
        using var response = await HttpClient.PostAsJsonAsync("api/v1/missingTag/quickCreate",
            new QuickCreateTagRequest
            {
                Tag = tag,
                Type = type,
            });
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<IReadOnlyList<RemoteScanEventDTO>> GetRemoteScanEvents()
    {
        return await HttpClient.GetFromJsonAsync<List<RemoteScanEventDTO>>("api/v1/remoteScan/events") ??
               new List<RemoteScanEventDTO>();
    }

    public async Task ClearRemoteScanEvents()
    {
        var response = await HttpClient.PostAsync("api/v1/remoteScan/events/clear", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AcknowledgeRemoteScanEvents(string? mainUrl, string? referrerUrl)
    {
        using var response = await HttpClient.PostAsJsonAsync("api/v1/remoteScan/events/acknowledge",
            new AcknowledgeRemoteScanEventsRequest
            {
                MainUrl = mainUrl,
                ReferrerUrl = referrerUrl,
            });
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<bool> SkipCurrentRemoteDownloadRetries()
    {
        using var response = await HttpClient.PostAsync("api/v1/remoteScan/download/skipCurrent", null);
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<bool>();
    }

    public async Task PauseScannedCollectionAsync(long id)
    {
        using var response = await HttpClient.PostAsync($"api/v1/scannedCollection/{id}/pause", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task ResumeScannedCollectionAsync(long id, bool skipCurrent = false)
    {
        using var response = await HttpClient.PostAsync($"api/v1/scannedCollection/{id}/resume?skipCurrent={skipCurrent}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task DeleteScannedCollectionAsync(long id)
    {
        using var response = await HttpClient.DeleteAsync($"api/v1/scannedCollection/{id}");
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task AcceptScannedCollectionAsync(long id, string name, List<long> mediaIds)
    {
        using var response = await HttpClient.PostAsJsonAsync($"api/v1/scannedCollection/{id}/accept",
            new AcceptScannedCollectionRequest { Name = name, MediaIds = mediaIds });
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
    }

    public async Task<long> StartCollectionVisualSimilaritySort(long collectionId)
    {
        var response = await HttpClient.PostAsync($"api/v1/collection/{collectionId}/sortByVisualSimilarity", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<long> StartCollectionVisualSimilaritySort(long collectionId, IReadOnlyList<long> selectedImageIds)
    {
        var response = await HttpClient.PostAsJsonAsync(
            $"api/v1/collection/{collectionId}/findMostSimilar", selectedImageIds);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<long> StartImportSectionVisualSimilaritySort(long sectionId,
        VisualSimilaritySortMode mode = VisualSimilaritySortMode.Paired)
    {
        var response = await HttpClient.PostAsync(
            $"api/v1/uploadSection/{sectionId}/sortByVisualSimilarity?mode={mode}", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<VisualSimilarityGroupsDTO?> GetImportSectionSimilarityGroups(long sectionId)
    {
        return await HttpClient.GetFromJsonAsync<VisualSimilarityGroupsDTO?>(
            $"api/v1/uploadSection/{sectionId}/similarityGroups");
    }

    public async Task<List<long>> GetCollectionVisualSimilarityOrder(long operationId)
    {
        return await HttpClient.GetFromJsonAsync<List<long>>(
                   $"api/v1/collection/sortByVisualSimilarity/{operationId}") ??
               new List<long>();
    }

    public async Task<long> StartImageExistCheck()
    {
        var response = await HttpClient.PostAsync("api/v1/maintenance/checkFiles", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<long> StartDeleteThumbnails()
    {
        var response = await HttpClient.PostAsync("api/v1/maintenance/deleteThumbnails", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<long> StartPurgeIncorrectlyDeleted()
    {
        var response = await HttpClient.PostAsync("api/v1/maintenance/purgeIncorrectlyDeleted", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<long> StartFixOrphanedResources()
    {
        var response = await HttpClient.PostAsync("api/v1/maintenance/fixOrphaned", null);
        await EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<long>();
    }

    public async Task<AutoTagJobSubmissionResponse> SubmitAutoTagJobAsync(AutoTagSubmitRequest request,
        CancellationToken cancellationToken = default)
    {
        using var response = await HttpClient.PostAsJsonAsync("api/v1/AutoTagging/submit", request, cancellationToken);
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<AutoTagJobSubmissionResponse>(cancellationToken) ??
               throw new InvalidOperationException("Failed to deserialize automatic tagging submission response");
    }

    public async Task<AutoTagJobStatusResponse> GetAutoTagJobStatusAsync(string jobId,
        CancellationToken cancellationToken = default)
    {
        using var response =
            await HttpClient.GetAsync($"api/v1/AutoTagging/jobs/{Uri.EscapeDataString(jobId)}", cancellationToken);
        await HttpResponseUtils.EnsureSuccessStatusCodeWithDescriptionAsync(response);
        return await response.Content.ReadFromJsonAsync<AutoTagJobStatusResponse>(cancellationToken) ??
               throw new InvalidOperationException("Failed to deserialize automatic tagging status response");
    }

    /*public async Task<long> StartLocalModelImport(RemoteModelType type, string targetFolder, string fileName,
    string modelName, int runnerId, Stream data, string? baseModel = null)
{
    using var content = new MultipartFormDataContent();
    content.Add(new StringContent(((int)type).ToString()), "type");
    content.Add(new StringContent(targetFolder), "targetFolder");
    content.Add(new StringContent(fileName), "fileName");
    content.Add(new StringContent(modelName), "modelName");
    content.Add(new StringContent(runnerId.ToString()), "runnerId");
    if (!string.IsNullOrWhiteSpace(baseModel))
        content.Add(new StringContent(baseModel), "baseModel");
    content.Add(new StreamContent(data), "file", fileName);

    var response = await HttpClient.PostAsync("api/v1/ModelImport/local", content);
    await EnsureSuccessStatusCodeWithDescriptionAsync(response);

    var id = await response.Content.ReadFromJsonAsync<long?>();
    if (id == null)
        throw new Exception("Failed to deserialize operation id");
    return id.Value;
}*/
}
