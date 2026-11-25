using System.ComponentModel.DataAnnotations;
using DualView.Shared.Models.Enums;
using Backend.Models;
using Backend.Services;
using DualView.Server.Services;
using Microsoft.AspNetCore.Mvc;

namespace DualView.Server.Controllers;

[ApiController]
[Route("api/v1/[controller]")]
public class MediaContentController : Controller
{
    /// <summary>
    ///   Used to prevent an absolute ton of threads from trying to generate thumbnails at once.
    /// </summary>
    private static readonly SemaphoreSlim ThumbnailProcessingLock = new(12, 12);

    private readonly ILogger<MediaContentController> logger;
    private readonly IDatabaseService databaseService;
    private readonly IDataFolderService dataFolderService;
    private readonly IMediaProcessingService mediaProcessingService;
    private readonly IViewTracker viewTracker;

    public MediaContentController(ILogger<MediaContentController> logger, IDatabaseService databaseService,
        IDataFolderService dataFolderService, IMediaProcessingService mediaProcessingService,
        IViewTracker viewTracker)
    {
        this.logger = logger;
        this.databaseService = databaseService;
        this.dataFolderService = dataFolderService;
        this.mediaProcessingService = mediaProcessingService;
        this.viewTracker = viewTracker;
    }

    [HttpGet("{mediaId:long}/content")]
    public async Task<ActionResult> GetFullMediaContent([Required] long mediaId)
    {
        var media = await databaseService.GetMediaByIdIncludingDeletedAsync(mediaId);

        if (media == null)
            return NotFound();

        var localPath =
            await MediaImportHandler.GetMediaLocalPath(media, databaseService, dataFolderService,
                mediaProcessingService);

        if (localPath == null)
            return NotFound();

        var stream = System.IO.File.OpenRead(localPath);
        viewTracker.TrackMediaView(mediaId);

        // This gives the shortened name, but as it is basically never downloaded, this should be fine;
        // we can add a separate endpoint for browser downloads if wanted
        return File(stream, media.MediaType.ToMimeType(), media.OriginalFileName, true);
    }

    [HttpGet("{mediaId:long}/thumbnail")]
    public async Task<ActionResult> GetThumbnail([Required] long mediaId)
    {
        var media = await databaseService.GetMediaByIdIncludingDeletedAsync(mediaId);

        if (media == null)
            return NotFound();

        string path;

        if (!await ThumbnailProcessingLock.WaitAsync(TimeSpan.FromSeconds(60), HttpContext.RequestAborted))
        {
            logger.LogWarning(
                "Thumbnail generation is being overloaded, will proceed trying to use more CPU after wait timed out");
            path = await GetThumbnailPathInternal(media);
        }
        else
        {
            try
            {
                path = await GetThumbnailPathInternal(media);
            }
            finally
            {
                ThumbnailProcessingLock.Release();
            }
        }

        // The generated thumbnail format is authoritative for the response MIME type.
        var thumbnailMediaType = MediaTypeExtensions.TypeFromExtension(Path.GetExtension(path));
        return File(System.IO.File.OpenRead(path), thumbnailMediaType.ToMimeType(),
            "thumb_" + media.OriginalFileName);
    }

    // Note this is a path for another controller as we have a bunch of thumbnail logic here.
    // So this route is services from here.
    [HttpGet("~/api/v1/Collection/{collectionId:long}/thumbnail")]
    public async Task<ActionResult> GetCollectionThumbnail([Required] long collectionId)
    {
        var media = await databaseService.GetCollectionPreviewMediaAsync(collectionId);

        if (media == null)
            return NotFound();

        string path;

        if (!await ThumbnailProcessingLock.WaitAsync(TimeSpan.FromSeconds(60), HttpContext.RequestAborted))
        {
            logger.LogWarning(
                "Thumbnail generation is being overloaded, will proceed trying to use more CPU after wait timed out");
            path = await GetThumbnailPathInternal(media);
        }
        else
        {
            try
            {
                path = await GetThumbnailPathInternal(media);
            }
            finally
            {
                ThumbnailProcessingLock.Release();
            }
        }

        // The generated thumbnail format is authoritative for the response MIME type.
        var thumbnailMediaType = MediaTypeExtensions.TypeFromExtension(Path.GetExtension(path));
        return File(System.IO.File.OpenRead(path), thumbnailMediaType.ToMimeType(),
            "thumb_" + media.OriginalFileName);
    }

    [NonAction]
    private async Task<string> GetThumbnailPathInternal(MediaFile media)
    {
        var storage = await MediaImportHandler.GetBaseMediaFolder(databaseService, dataFolderService);
        return await mediaProcessingService.ThumbnailPathForMedia(media, storage);
    }
}
