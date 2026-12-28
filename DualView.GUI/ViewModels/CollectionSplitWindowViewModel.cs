using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Requests;
using DualView.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DualView.GUI.ViewModels;

/// <summary>
///   Splits a collection by browsing through it and moving images to other collections shown on the left and right
/// </summary>
public class CollectionSplitWindowViewModel : ViewModelBase, IDisposable
{
    private const long UncategorizedCollectionId = 1;

    private readonly ILogger<CollectionSplitWindowViewModel>? logger;
    private readonly IClientDatabaseService? databaseService;
    private readonly IWindowService? windowService;
    private readonly IServiceProvider? serviceProvider;

    /// <summary>
    ///   All images of the split collection in order. Moving an image doesn't remove it from here, so browsing always
    ///   follows the original order and can return to already moved images.
    /// </summary>
    private List<MediaFileDTO> sourceMedia = new();

    /// <summary>
    ///   Target columns by media ID. Images that are not moved are not in here.
    /// </summary>
    private readonly Dictionary<long, CollectionSplitColumnViewModel> movedMedia = new();

    private CollectionSplitColumnViewModel? sourceColumn;
    private int currentIndex;
    private bool pickingLeft;
    private int nameSearchVersion;
    private bool disposed;

    public CollectionSplitWindowViewModel()
    {
        // Design time
        Columns.Add(new CollectionSplitColumnViewModel());
    }

    [ActivatorUtilitiesConstructor]
    public CollectionSplitWindowViewModel(ILogger<CollectionSplitWindowViewModel> logger,
        IClientDatabaseService databaseService, IWindowService windowService, IServiceProvider serviceProvider)
    {
        this.logger = logger;
        this.databaseService = databaseService;
        this.windowService = windowService;
        this.serviceProvider = serviceProvider;
    }

    public event EventHandler? CloseRequested;

    /// <summary>
    ///   Columns in display order. Always contains the source column once loaded.
    /// </summary>
    public ObservableCollection<CollectionSplitColumnViewModel> Columns { get; } = new();

    public string Title
    {
        get;
        private set => SetProperty(ref field, value);
    } = "DualView - Split Collection";

    public string StatusText
    {
        get;
        private set => SetProperty(ref field, value);
    } = "Loading...";

    /// <summary>
    ///   True while loading or applying, during which nothing can be edited
    /// </summary>
    public bool IsBusy
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanApply));
            }
        }
    }

    public bool IsPickerOpen
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanApply));
            }
        }
    }

    public string PickerTitle => pickingLeft ? "Add collection to the left" : "Add collection to the right";

    public string PickerName
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string? PickerError
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public List<string> PickerSuggestions
    {
        get;
        private set => SetProperty(ref field, value);
    } = new();

    public bool CanEdit => sourceColumn != null && !IsBusy && !IsPickerOpen;

    /// <summary>
    ///   Holding down a browse key only continues once the current image is visible, so that no image is skipped unseen
    /// </summary>
    public bool CanContinueBrowsing => CanEdit && !sourceColumn!.Current.IsLoading;

    public bool HasPendingMoves => movedMedia.Count > 0;
    public bool CanApply => CanEdit && HasPendingMoves && !Columns.Any(c => c.IsGroupingViolated);

    public async Task Initialize(long collectionId)
    {
        if (databaseService == null)
            return;

        IsBusy = true;
        try
        {
            var collection = await databaseService.GetCollectionAsync(collectionId) ??
                             throw new Exception("Collection not found");
            var media = await databaseService.GetCollectionContents(collectionId);

            if (disposed)
                return;

            sourceMedia = media;
            sourceColumn = new CollectionSplitColumnViewModel(collection, media.Count, logger!, windowService!,
                serviceProvider!);
            Columns.Add(sourceColumn);
            Title = $"DualView - Split {collection.Name}";
            Refresh();
        }
        catch (Exception e)
        {
            StatusText = "Failed to load the collection";
            windowService?.ShowErrorWindow("Failed to load collection to split", e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void BrowseNext() => Browse(1);
    public void BrowsePrevious() => Browse(-1);
    public void MoveLeft() => MoveCurrentImage(-1);
    public void MoveRight() => MoveCurrentImage(1);
    public void AddLeftColumn() => OpenPicker(true);
    public void AddRightColumn() => OpenPicker(false);

    public void CancelPicker()
    {
        IsPickerOpen = false;
    }

    public async Task LoadPickerSuggestionsAsync(string search)
    {
        var searchVersion = ++nameSearchVersion;
        if (string.IsNullOrWhiteSpace(search) || databaseService == null)
        {
            PickerSuggestions = [];
            return;
        }

        try
        {
            var names = await databaseService.SearchCollectionNamesAsync(search);
            if (searchVersion == nameSearchVersion)
                PickerSuggestions = names.Where(n => !HasColumn(n)).ToList();
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to load collection name suggestions");
        }
    }

    public async Task AcceptPicker()
    {
        if (!IsPickerOpen || IsBusy || databaseService == null || sourceColumn?.CollectionId == null)
            return;

        var name = PickerName.Trim();
        PickerError = ValidateNewColumnName(name);
        if (PickerError != null)
            return;

        IsBusy = true;
        try
        {
            var target = await databaseService.GetCollectionSplitTargetInfoAsync(sourceColumn.CollectionId.Value,
                name);

            // The picker can be canceled while the info is loading
            if (disposed || !IsPickerOpen)
                return;

            if (target.IsDeleted)
            {
                PickerError = "That collection is deleted. Restore it first or use another name.";
                return;
            }

            if (target.CollectionId == UncategorizedCollectionId)
            {
                PickerError = "Images cannot be split into the uncategorized collection.";
                return;
            }

            var column = new CollectionSplitColumnViewModel(target, RemoveColumn, logger!, windowService!,
                serviceProvider!);
            Columns.Insert(pickingLeft ? 0 : Columns.Count, column);
            IsPickerOpen = false;
            Refresh();
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to get info on a collection to split to");
            PickerError = "Failed to load the collection: " + e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task Apply()
    {
        if (databaseService == null || !CanApply || sourceColumn?.CollectionId == null)
            return;

        var request = new CollectionSplitRequest
        {
            Targets = Columns.Where(c => !c.IsSource).Select(c => new CollectionSplitTarget
            {
                CollectionId = c.CollectionId,
                CollectionName = c.Name,
                MediaIds = GetMediaMovedTo(c).Select(m => m.Id).ToList(),
            }).Where(t => t.MediaIds.Count > 0).ToList(),
        };

        IsBusy = true;
        try
        {
            await databaseService.SplitCollectionAsync(sourceColumn.CollectionId.Value, request);

            // Nothing is pending anymore, so the window can close without a confirmation
            movedMedia.Clear();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception e)
        {
            windowService?.ShowErrorWindow("Failed to split the collection", e);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    ///   Asks the user if they want to lose their changes and closes the window if so
    /// </summary>
    public async Task ConfirmCloseAsync()
    {
        // Closing during applying would hide whether it succeeded or not
        if (windowService == null || IsBusy)
            return;

        var proceed = await windowService.ShowConfirmationWindow("Discard split?",
            $"{movedMedia.Count} moved images have not been applied yet. Close and discard the split?");
        if (proceed != true || disposed || IsBusy)
            return;

        movedMedia.Clear();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        disposed = true;

        foreach (var column in Columns)
            column.Dispose();

        Columns.Clear();
    }

    private void Browse(int offset)
    {
        if (!CanEdit || sourceMedia.Count == 0)
            return;

        var newIndex = Math.Clamp(currentIndex + offset, 0, sourceMedia.Count - 1);
        if (newIndex == currentIndex)
            return;

        currentIndex = newIndex;
        Refresh();
    }

    private void MoveCurrentImage(int direction)
    {
        if (!CanEdit || sourceMedia.Count == 0)
            return;

        var media = sourceMedia[currentIndex];
        var targetIndex = Columns.IndexOf(GetColumnOf(media)) + direction;
        if (targetIndex < 0 || targetIndex >= Columns.Count)
            return;

        var target = Columns[targetIndex];
        if (target.IsSource)
        {
            movedMedia.Remove(media.Id);
        }
        else
        {
            movedMedia[media.Id] = target;
        }

        Refresh();
    }

    private void OpenPicker(bool left)
    {
        if (!CanEdit)
            return;

        pickingLeft = left;
        OnPropertyChanged(nameof(PickerTitle));
        PickerName = string.Empty;
        PickerError = null;
        PickerSuggestions = [];

        // Make sure an old search that is still running can't show its results
        ++nameSearchVersion;
        IsPickerOpen = true;
    }

    private void RemoveColumn(CollectionSplitColumnViewModel column)
    {
        if (!CanEdit)
            return;

        // The images go back to the collection being split
        foreach (var media in GetMediaMovedTo(column))
            movedMedia.Remove(media.Id);

        Columns.Remove(column);
        column.Dispose();
        Refresh();
    }

    private string? ValidateNewColumnName(string name)
    {
        if (name.Length == 0)
            return "Enter a collection name.";

        if (name.Length > 200)
            return "The collection name is too long.";

        if (name.Contains('/'))
            return "A collection name cannot contain '/'.";

        return HasColumn(name) ? "That collection is already open here." : null;
    }

    private bool HasColumn(string name)
    {
        return Columns.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private CollectionSplitColumnViewModel GetColumnOf(MediaFileDTO media)
    {
        return movedMedia.GetValueOrDefault(media.Id) ?? sourceColumn!;
    }

    /// <summary>
    ///   Gets the moved media in the order of the source collection, which is also the order they are appended in
    /// </summary>
    private List<MediaFileDTO> GetMediaMovedTo(CollectionSplitColumnViewModel column)
    {
        return sourceMedia.Where(m => movedMedia.GetValueOrDefault(m.Id) == column).ToList();
    }

    private void Refresh()
    {
        if (sourceColumn == null)
            return;

        var activeColumn = sourceMedia.Count > 0 ? GetColumnOf(sourceMedia[currentIndex]) : null;

        foreach (var column in Columns)
        {
            column.IsActive = column == activeColumn;

            if (column.IsSource)
            {
                column.UpdateStatus(sourceMedia.Where(m => movedMedia.ContainsKey(m.Id)).ToList());
                ShowSourceMedia(column.Previous, currentIndex - 1);
                ShowSourceMedia(column.Current, currentIndex);
                ShowSourceMedia(column.Next, currentIndex + 1);
            }
            else
            {
                RefreshTargetColumn(column);
            }
        }

        StatusText = sourceMedia.Count > 0
            ? $"Image {currentIndex + 1} / {sourceMedia.Count}, {movedMedia.Count} moved"
            : "The collection is empty";

        OnPropertyChanged(nameof(HasPendingMoves));
        OnPropertyChanged(nameof(CanApply));
    }

    private void ShowSourceMedia(CollectionSplitSlotViewModel slot, int index)
    {
        if (index < 0 || index >= sourceMedia.Count)
        {
            slot.Show(null);
            return;
        }

        var media = sourceMedia[index];

        // Every slot moves by one image when browsing, so keep the images around it ready
        slot.Show(media, movedMedia.GetValueOrDefault(media.Id)?.Name, GetNeighbours(index));
    }

    private List<MediaFileDTO> GetNeighbours(int index)
    {
        return new[] { index - 1, index + 1 }
            .Where(i => i >= 0 && i < sourceMedia.Count)
            .Select(i => sourceMedia[i])
            .ToList();
    }

    /// <summary>
    ///   Shows the images moved to the column around the browse position. The middle is empty when the image being
    ///   sorted is not in the column, so that an image never looks like it is in multiple collections.
    /// </summary>
    private void RefreshTargetColumn(CollectionSplitColumnViewModel column)
    {
        bool IsInColumn(MediaFileDTO media) => movedMedia.GetValueOrDefault(media.Id) == column;

        column.UpdateStatus(GetMediaMovedTo(column));

        var current = column.IsActive ? sourceMedia[currentIndex] : null;
        column.Current.IsPlaceholder = current == null;
        column.Current.Show(current, null, GetNeighbours(currentIndex).Where(IsInColumn).ToList());
        column.Previous.Show(sourceMedia.Take(currentIndex).LastOrDefault(IsInColumn));
        column.Next.Show(sourceMedia.Skip(currentIndex + 1).FirstOrDefault(IsInColumn));
    }
}
