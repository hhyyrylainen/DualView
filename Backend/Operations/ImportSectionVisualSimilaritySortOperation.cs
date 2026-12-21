using Backend.Models;
using Backend.Services;
using Backend.Utilities;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using ImageMagick;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Operations;

public sealed class ImportSectionVisualSimilaritySortOperation : BaseOperationWithItemCount
{
    private readonly long sectionId;
    private readonly VisualSimilaritySortMode mode;
    private readonly Action<long, VisualSimilarityGroupsDTO>? onGroupsCreated;
    private readonly List<MediaFile> mediaItems = new();
    private readonly List<SimilarityImage> images = new();

    private double[,] similarityScores = new double[0, 0];

    private string? storageLocation;
    private int loadedImageCount;
    private int similarityImageIndex;
    private bool orderSaved;

    public ImportSectionVisualSimilaritySortOperation(long id, long sectionId,
        VisualSimilaritySortMode mode, ILogger logger, IServiceScopeFactory scopeFactory,
        Action<long, VisualSimilarityGroupsDTO>? onGroupsCreated = null) : base(id, logger, scopeFactory)
    {
        this.sectionId = sectionId;
        this.mode = mode;
        this.onGroupsCreated = onGroupsCreated;
    }

    public override string Name => mode == VisualSimilaritySortMode.Grouped
        ? "Sort import section by visual similarity (grouped)"
        : "Sort import section by visual similarity";

    public override OperationStatusUpdate GetStatusUpdate()
    {
        return new OperationStatusUpdate(Id, Name)
        {
            CompletionFraction = Total > 0 ? (float)Processed / Total : 0,
            Completed = Completed,
            Paused = RunnerPaused,
            Error = HasError,
            Message = Processed == 0
                ? "Loading import section information..."
                : loadedImageCount < mediaItems.Count
                    ? $"Loaded {loadedImageCount} of {mediaItems.Count} images"
                    : similarityImageIndex < images.Count
                        ? $"Calculating similarities for image {similarityImageIndex + 1} of {images.Count}"
                        : orderSaved ? "Import section reordered" : "Creating sorted order...",
        };
    }

    protected override async Task<int> CountTotalItems()
    {
        var databaseService = CreatedScope.ServiceProvider.GetRequiredService<IDatabaseService>();
        var section = await databaseService.GetUploadSectionAsync(sectionId) ??
                      throw new ArgumentException("Import section not found");
        mediaItems.AddRange(section.Items
            .OrderBy(item => item.Index)
            .Select(item => item.MediaFile)
            .Where(media => !media.IsDeleted && media.MediaType.IsImage()));

        var dataFolderService = CreatedScope.ServiceProvider.GetRequiredService<IDataFolderService>();
        storageLocation = await MediaImportHandler.GetBaseMediaFolder(databaseService, dataFolderService);
        similarityScores = new double[mediaItems.Count, mediaItems.Count];
        Processed = 1;

        return 1 + mediaItems.Count * 2;
    }

    protected override async Task<bool> ProcessNextItem()
    {
        if (loadedImageCount < mediaItems.Count)
        {
            var media = mediaItems[loadedImageCount++];
            var path = Path.Join(storageLocation, media.PathRelativeToStorage());
            var image = new MagickImage(path);
            image.AutoOrient();
            image.Resize(new MagickGeometry(128, 128) { IgnoreAspectRatio = true });
            images.Add(new SimilarityImage(media.Id, image));
            return true;
        }

        if (similarityImageIndex < images.Count)
        {
            for (var second = similarityImageIndex + 1; second < images.Count; ++second)
            {
                var score = images[similarityImageIndex].Image.Compare(images[second].Image,
                    ErrorMetric.RootMeanSquared);
                similarityScores[similarityImageIndex, second] = score;
                similarityScores[second, similarityImageIndex] = score;
            }

            ++similarityImageIndex;
            return true;
        }

        var groups = BuildGroups();

        // Groups are published before reordering so that clients refreshing due to the reorder can see them
        onGroupsCreated?.Invoke(sectionId, groups);

        var databaseService = CreatedScope.ServiceProvider.GetRequiredService<IDatabaseService>();
        await databaseService.ReorderUploadSectionAsync(sectionId,
            groups.Groups.SelectMany(group => group.MediaIds).ToList());
        orderSaved = true;
        DisposeImages();
        return false;
    }

    public override void NotifyShutdown()
    {
        base.NotifyShutdown();
        DisposeImages();
    }

    public override async Task Run()
    {
        try
        {
            await base.Run();
        }
        finally
        {
            DisposeImages();
        }
    }

    private VisualSimilarityGroupsDTO BuildGroups()
    {
        return new VisualSimilarityGroupsDTO
        {
            Mode = mode,
            MedianScore = VisualSimilarityOrdering.CalculateMedianScore(similarityScores),
            Groups = VisualSimilarityOrdering.BuildGroups(similarityScores, mode)
                .Select(group => new VisualSimilarityGroupDTO
                {
                    MediaIds = group.Items.Select(index => images[index].MediaId).ToList(),
                    BiggestLinkScore = group.BiggestLinkScore,
                    RejectedCandidateScore = group.RejectedCandidateScore,
                    RejectedCandidateThreshold = group.RejectedCandidateThreshold,
                })
                .ToList(),
        };
    }

    private void DisposeImages()
    {
        foreach (var image in images)
            image.Image.Dispose();
        images.Clear();
    }

    private sealed record SimilarityImage(long MediaId, MagickImage Image);
}
