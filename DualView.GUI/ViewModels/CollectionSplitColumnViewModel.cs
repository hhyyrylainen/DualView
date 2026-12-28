using System;
using System.Collections.Generic;
using System.Linq;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using Microsoft.Extensions.Logging;

namespace DualView.GUI.ViewModels;

/// <summary>
///   A single collection in the split window. Either the collection being split or one of the target collections.
/// </summary>
public class CollectionSplitColumnViewModel : ViewModelBase, IDisposable
{
    private readonly Action<CollectionSplitColumnViewModel>? onRemove;
    private readonly HashSet<long> alreadyContainedMediaIds = new();
    private readonly int initialItemCount;
    private readonly int imageGroupSize = 1;

    public CollectionSplitColumnViewModel()
    {
        // Design time
        Previous = new CollectionSplitSlotViewModel();
        Current = new CollectionSplitSlotViewModel();
        Next = new CollectionSplitSlotViewModel();
    }

    /// <summary>
    ///   Creates the column for the collection that is being split
    /// </summary>
    public CollectionSplitColumnViewModel(CollectionDTO source, int itemCount, ILogger logger,
        IWindowService windowService, IServiceProvider serviceProvider) : this(logger, windowService, serviceProvider)
    {
        IsSource = true;
        CollectionId = source.Id;
        Name = source.Name;
        initialItemCount = itemCount;
        imageGroupSize = source.ImageGroupSize;
        UpdateStatus([]);
    }

    /// <summary>
    ///   Creates a column for a collection images are moved to
    /// </summary>
    public CollectionSplitColumnViewModel(CollectionSplitTargetInfoDTO target,
        Action<CollectionSplitColumnViewModel> onRemove, ILogger logger, IWindowService windowService,
        IServiceProvider serviceProvider) : this(logger, windowService, serviceProvider)
    {
        this.onRemove = onRemove;
        CollectionId = target.CollectionId;
        Name = target.Name;
        initialItemCount = target.ItemCount;
        imageGroupSize = target.ImageGroupSize;
        alreadyContainedMediaIds.UnionWith(target.AlreadyContainedMediaIds);
        UpdateStatus([]);
    }

    private CollectionSplitColumnViewModel(ILogger logger, IWindowService windowService,
        IServiceProvider serviceProvider)
    {
        Previous = new CollectionSplitSlotViewModel(true, logger, windowService, serviceProvider);
        Current = new CollectionSplitSlotViewModel(false, logger, windowService, serviceProvider);
        Next = new CollectionSplitSlotViewModel(true, logger, windowService, serviceProvider);
    }

    /// <summary>
    ///   Null for collections that will be created when the split is applied
    /// </summary>
    public long? CollectionId { get; }

    public string Name { get; } = "Collection";

    public bool IsSource { get; }

    public bool CanRemove => !IsSource;

    public CollectionSplitSlotViewModel Previous { get; }
    public CollectionSplitSlotViewModel Current { get; }
    public CollectionSplitSlotViewModel Next { get; }

    /// <summary>
    ///   True when the image that is currently being sorted is in this column
    /// </summary>
    public bool IsActive
    {
        get;
        set => SetProperty(ref field, value);
    }

    /// <summary>
    ///   True when applying the split now would break the image grouping of this collection
    /// </summary>
    public bool IsGroupingViolated
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public string StatusText
    {
        get;
        private set => SetProperty(ref field, value);
    } = string.Empty;

    /// <summary>
    ///   Updates the item count and the grouping status
    /// </summary>
    /// <param name="movedMedia">Media moved out of the source column or into a target column</param>
    public void UpdateStatus(IReadOnlyCollection<MediaFileDTO> movedMedia)
    {
        // Images the target already has don't increase its size
        var duplicates = movedMedia.Count(m => alreadyContainedMediaIds.Contains(m.Id));
        var change = movedMedia.Count - duplicates;
        var finalCount = initialItemCount + (IsSource ? -change : change);

        IsGroupingViolated = change > 0 && finalCount % imageGroupSize != 0;

        var status = $"{finalCount} images";
        if (change > 0)
            status += $" ({(IsSource ? "-" : "+")}{change})";
        if (duplicates > 0)
            status += $", {duplicates} already there";
        if (imageGroupSize > 1)
            status += $", needs groups of {imageGroupSize}";
        if (CollectionId == null)
            status += ", new collection";

        StatusText = status;
    }

    public void Remove()
    {
        onRemove?.Invoke(this);
    }

    public void Dispose()
    {
        Previous.Dispose();
        Current.Dispose();
        Next.Dispose();
    }
}
