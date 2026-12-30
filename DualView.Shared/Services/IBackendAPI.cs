using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Responses;

namespace DualView.Shared.Services;

/// <summary>
///   Client access to all the backend APIs that aren't covered by the database interface.
/// </summary>
public interface IBackendAPI
{
    public Task<string> RegenerateBrowserPluginAccessKey();

    public Task<MediaFileDTO> ImportMedia(string fileName, Stream data, string? sectionName,
        string? sourcePath = null);

    /// <summary>
    ///   Detects and corrects the stored type and extension for an image.
    /// </summary>
    public Task<MediaFileDTO> RedetectMediaType(long mediaId);

    /// <summary>
    ///   Gets an image as it would look like with changes that have not been saved
    /// </summary>
    public Task<MediaPreview> PreviewMediaChanges(MediaFileDTO changedMedia,
        CancellationToken cancellationToken = default);

    // Operation operations
    public Task<OperationStatusUpdate> GetOperationStatus(long operationId);
    public Task<bool> PauseOperation(long operationId);
    public Task<bool> ResumeOperation(long operationId);
    public Task<bool> CancelOperation(long operationId);
    public Task ClearCurrentMissingTagDetections();

    /// <summary>
    ///   Creates a new tag from a missing tag name without needing any extra input. Throws with a description of
    ///   the problem if the name is not valid for the type or the tag cannot be created.
    /// </summary>
    public Task QuickCreateMissingTag(string tag, QuickTagType type);

    public Task<IReadOnlyList<RemoteScanEventDTO>> GetRemoteScanEvents();
    public Task ClearRemoteScanEvents();

    /// <summary>
    ///   Acknowledges all remote scan events with the given URLs on the server
    /// </summary>
    public Task AcknowledgeRemoteScanEvents(string? mainUrl, string? referrerUrl);

    /// <summary>
    ///   Stops retrying the remote download that is currently being processed (cancelling any wait before the next
    ///   attempt) so that the download queue moves on immediately
    /// </summary>
    /// <returns>True if there was a download in progress that was skipped</returns>
    public Task<bool> SkipCurrentRemoteDownloadRetries();

    public Task PauseScannedCollectionAsync(long id);
    public Task ResumeScannedCollectionAsync(long id, bool skipCurrent = false);
    public Task DeleteScannedCollectionAsync(long id);
    public Task AcceptScannedCollectionAsync(long id, string name, List<long> mediaIds);
    public Task<long> StartCollectionVisualSimilaritySort(long collectionId);
    public Task<long> StartCollectionVisualSimilaritySort(long collectionId, IReadOnlyList<long> selectedImageIds);
    public Task<long> StartImportSectionVisualSimilaritySort(long sectionId,
        VisualSimilaritySortMode mode = VisualSimilaritySortMode.Paired);

    /// <summary>
    ///   Gets the groups the latest visual similarity sort of an import section created
    /// </summary>
    /// <returns>The groups or null if the server doesn't have group info for the section</returns>
    public Task<VisualSimilarityGroupsDTO?> GetImportSectionSimilarityGroups(long sectionId);

    public Task<List<long>> GetCollectionVisualSimilarityOrder(long operationId);

    // Maintenance
    public Task<long> StartImageExistCheck();
    public Task<long> StartDeleteThumbnails();
    public Task<long> StartPurgeIncorrectlyDeleted();
    public Task<long> StartFixOrphanedResources();

    // Automatic Tagging
    public Task<AutoTagJobSubmissionResponse> SubmitAutoTagJobAsync(AutoTagSubmitRequest request,
        CancellationToken cancellationToken = default);
    public Task<AutoTagJobStatusResponse> GetAutoTagJobStatusAsync(string jobId,
        CancellationToken cancellationToken = default);
}
