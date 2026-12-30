using System.Net.Http.Headers;
using System.Text.Json;
using Backend.Models;
using Backend.Utilities;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Requests;
using DualView.Shared.Responses;
using DualView.Shared.Utils;
using ImageMagick;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Services;

/// <summary>
///   Submits image identification jobs to AIRunManager using an external API key and parses the resulting tag list.
/// </summary>
public class AutoTaggingService : IAutoTaggingService
{
    public const string ApiKeyHeaderName = "X-API-Key";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpClient SharedHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    private readonly ILogger<AutoTaggingService> logger;
    private readonly IDatabaseService databaseService;
    private readonly IDataFolderService dataFolderService;
    private readonly IMediaProcessingService mediaProcessingService;
    private readonly ITagParser tagParser;
    private readonly HttpClient httpClient;

    [ActivatorUtilitiesConstructor]
    public AutoTaggingService(ILogger<AutoTaggingService> logger, IDatabaseService databaseService,
        IDataFolderService dataFolderService, IMediaProcessingService mediaProcessingService,
        ITagParser tagParser)
        : this(logger, databaseService, dataFolderService, mediaProcessingService, tagParser, SharedHttpClient)
    {
    }

    [ActivatorUtilitiesConstructor]
    public AutoTaggingService(ILogger<AutoTaggingService> logger, IDatabaseService databaseService,
        IDataFolderService dataFolderService, IMediaProcessingService mediaProcessingService,
        ITagParser tagParser, HttpClient httpClient)
    {
        this.logger = logger;
        this.databaseService = databaseService;
        this.dataFolderService = dataFolderService;
        this.mediaProcessingService = mediaProcessingService;
        this.tagParser = tagParser;
        this.httpClient = httpClient;
    }

    public async Task<AutoTagOperationResult<AutoTagJobSubmissionResponse>> SubmitImageTaggingAsync(
        AutoTagSubmitRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await databaseService.GetAppSettingsAsync();
        if (!TryGetExternalApiConfig(settings, out var baseUri, out var apiKey, out var configError))
            return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(400, configError!);

        var media = await databaseService.GetMediaByIdAsync(request.MediaId);
        if (media == null || media.IsDeleted)
            return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(404, "Media file was not found");

        if (!media.MediaType.IsImage())
        {
            return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(400,
                "Only image media types are supported for automatic tagging");
        }

        var localPath = await MediaImportHandler.GetMediaLocalPath(media, databaseService, dataFolderService,
            mediaProcessingService);
        if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath))
        {
            return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(404,
                "The media file is missing from storage");
        }

        var basePrompt = !string.IsNullOrWhiteSpace(request.CustomPrompt)
            ? request.CustomPrompt
            : !string.IsNullOrWhiteSpace(settings.AIRunManagerImageTaggingPrompt)
                ? settings.AIRunManagerImageTaggingPrompt
                : DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;

        var effectivePrompt = AutoTagOutputParser.BuildEffectivePrompt(basePrompt, request.ExistingTags);

        Stream imageStream;
        string uploadFileName;
        string mimeType;

        try
        {
            (imageStream, uploadFileName, mimeType) = await OpenSupportedImageStreamAsync(media, localPath,
                cancellationToken);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to prepare image {MediaId} for automatic tagging", media.Id);
            return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(500,
                $"Failed to prepare image for upload: {e.Message}");
        }

        await using (imageStream)
        {
            using var formContent = new MultipartFormDataContent();
            using var streamContent = new StreamContent(imageStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            formContent.Add(streamContent, "file", uploadFileName);
            formContent.Add(new StringContent(effectivePrompt), "prompt");

            var endpointUri = new Uri(baseUri!, "api/v1/ExternalApi/imageIdentification");
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Content = formContent,
            };
            httpRequest.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey!);

            HttpResponseMessage response;
            try
            {
                response = await httpClient.SendAsync(httpRequest, cancellationToken);
            }
            catch (HttpRequestException e)
            {
                logger.LogWarning(e, "Failed to reach AIRunManager at {Url}", endpointUri);
                return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(502,
                    $"Could not connect to AIRunManager: {e.Message}");
            }
            catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(e, "Timed out submitting image tagging job to AIRunManager at {Url}", endpointUri);
                return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(504,
                    "Timed out waiting for AIRunManager to accept the tagging job");
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var error = await HttpResponseUtils.ReadErrorDescriptionAsync(response);
                    logger.LogWarning(
                        "AIRunManager rejected image tagging job for media {MediaId} with status {StatusCode}: {Error}",
                        media.Id, (int)response.StatusCode, error);
                    return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail((int)response.StatusCode,
                        $"AIRunManager error: {error}");
                }

                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var externalResponse = JsonSerializer.Deserialize<ExternalSubmissionPayload>(body, JsonOptions);
                if (externalResponse == null || string.IsNullOrWhiteSpace(externalResponse.JobId))
                {
                    return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Fail(502,
                        "AIRunManager returned an invalid job submission response");
                }

                return AutoTagOperationResult<AutoTagJobSubmissionResponse>.Ok(new AutoTagJobSubmissionResponse
                {
                    JobId = externalResponse.JobId,
                    Status = externalResponse.Status,
                    CreatedAt = externalResponse.CreatedAt,
                }, 202);
            }
        }
    }

    public async Task<AutoTagOperationResult<AutoTagJobStatusResponse>> GetJobStatusAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(jobId))
            return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail(400, "Job ID is required");

        var settings = await databaseService.GetAppSettingsAsync();
        if (!TryGetExternalApiConfig(settings, out var baseUri, out var apiKey, out var configError))
            return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail(400, configError!);

        var endpointUri = new Uri(baseUri!, $"api/v1/ExternalApi/jobs/{Uri.EscapeDataString(jobId.Trim())}");
        using var httpRequest = new HttpRequestMessage(HttpMethod.Get, endpointUri);
        httpRequest.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey!);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(httpRequest, cancellationToken);
        }
        catch (HttpRequestException e)
        {
            logger.LogWarning(e, "Failed to poll AIRunManager job {JobId} at {Url}", jobId, endpointUri);
            return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail(502,
                $"Could not connect to AIRunManager: {e.Message}");
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "Timed out polling AIRunManager job {JobId} at {Url}", jobId, endpointUri);
            return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail(504,
                "Timed out polling AIRunManager job status");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await HttpResponseUtils.ReadErrorDescriptionAsync(response);
                return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail((int)response.StatusCode,
                    $"AIRunManager error: {error}");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var externalStatus = JsonSerializer.Deserialize<ExternalStatusPayload>(body, JsonOptions);
            if (externalStatus == null)
            {
                return AutoTagOperationResult<AutoTagJobStatusResponse>.Fail(502,
                    "AIRunManager returned an invalid job status response");
            }

            var statusResponse = new AutoTagJobStatusResponse
            {
                JobId = externalStatus.JobId,
                Status = externalStatus.Status,
                IsCompleted = externalStatus.IsCompleted,
                IsFailed = externalStatus.IsFailed,
                RawResult = externalStatus.Result,
                ErrorMessage = externalStatus.ErrorMessage,
                ProcessingTimeSeconds = externalStatus.ProcessingTimeSeconds,
                CreatedAt = externalStatus.CreatedAt,
                UpdatedAt = externalStatus.UpdatedAt,
            };

            if (externalStatus.IsCompleted && !string.IsNullOrWhiteSpace(externalStatus.Result))
            {
                await ParseTagResultAsync(externalStatus.Result, statusResponse);
            }

            return AutoTagOperationResult<AutoTagJobStatusResponse>.Ok(statusResponse);
        }
    }

    private static bool TryGetExternalApiConfig(DualViewSettings settings, out Uri? baseUri, out string? apiKey,
        out string? error)
    {
        baseUri = null;
        apiKey = null;
        error = null;

        if (string.IsNullOrWhiteSpace(settings.AIRunManagerUrl))
        {
            error = "AIRunManager URL is not configured in settings";
            return false;
        }

        if (string.IsNullOrWhiteSpace(settings.AIRunManagerAccessKey))
        {
            error = "AIRunManager API key is not configured in settings";
            return false;
        }

        var normalizedUrl = settings.AIRunManagerUrl.Trim().TrimEnd('/') + "/";
        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
        {
            error = "AIRunManager URL in settings is not a valid HTTP/HTTPS URL";
            return false;
        }

        baseUri = parsedUri;
        apiKey = settings.AIRunManagerAccessKey.Trim();
        return true;
    }

    private static async Task<(Stream Stream, string FileName, string MimeType)> OpenSupportedImageStreamAsync(
        MediaFile media,
        string localPath,
        CancellationToken cancellationToken)
    {
        var baseName = Path.GetFileNameWithoutExtension(media.OriginalFileName);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = $"media_{media.Id}";

        // AIRunManager natively supports png, jpg/jpeg, gif, and webp
        if (media.MediaType is MediaType.Png or MediaType.Jpeg or MediaType.Gif or MediaType.Webp
            or MediaType.WebpAnimated)
        {
            var extension = media.MediaType.ExtensionFromType();
            var mimeType = media.MediaType.ToMimeType();
            return (File.OpenRead(localPath), baseName + extension, mimeType);
        }

        // Convert other image formats (e.g. bmp, tif, avif) to PNG before sending to AIRunManager
        var pngStream = new MemoryStream();
        try
        {
            await using var sourceStream = File.OpenRead(localPath);
            using var image = new MagickImage();
            await image.ReadAsync(sourceStream, cancellationToken);
            image.AutoOrient();
            image.Format = MagickFormat.Png;
            await image.WriteAsync(pngStream, cancellationToken);
            pngStream.Position = 0;
            return (pngStream, baseName + ".png", "image/png");
        }
        catch
        {
            await pngStream.DisposeAsync();
            throw;
        }
    }

    private async Task ParseTagResultAsync(string rawResult, AutoTagJobStatusResponse response)
    {
        var candidates = AutoTagOutputParser.SplitRawTagCandidates(rawResult);
        var seenParsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenUnparseable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var batchParsed = await tagParser.ParseTagsBatchAsync(candidates, tryUnderscoreAsSpace: true);

        foreach (var candidate in candidates)
        {
            AppliedTag? parsed;
            if (batchParsed != null)
            {
                batchParsed.TryGetValue(candidate, out parsed);
            }
            else
            {
                parsed = await tagParser.ParseTag(candidate);
                if (parsed == null && candidate.Contains('_'))
                    parsed = await tagParser.ParseTag(candidate.Replace('_', ' '));
            }

            if (parsed != null)
            {
                var dto = await CreateAppliedTagDTOAsync(parsed);
                var canonicalText = AppliedTagText.ToText(dto);
                if (seenParsed.Add(canonicalText))
                    response.ParsedTags.Add(dto);
            }
            else if (seenUnparseable.Add(candidate))
            {
                response.UnparseableTags.Add(candidate);
            }
        }
    }

    private async Task<AppliedTagDTO> CreateAppliedTagDTOAsync(AppliedTag appliedTag)
    {
        var result = appliedTag.GetDTO();
        result.Tag ??= (await databaseService.GetTagAsync(appliedTag.TagId))?.GetDTO();
        if (appliedTag.CombinedWith != null)
            result.CombinedWith = await CreateAppliedTagDTOAsync(appliedTag.CombinedWith);
        return result;
    }

    private sealed class ExternalSubmissionPayload
    {
        public string JobId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; }
    }

    private sealed class ExternalStatusPayload
    {
        public string JobId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public bool IsCompleted { get; set; }
        public bool IsFailed { get; set; }
        public string? Result { get; set; }
        public string? ErrorMessage { get; set; }
        public float? ProcessingTimeSeconds { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }
}
