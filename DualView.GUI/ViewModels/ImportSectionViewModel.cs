using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using DualView.GUI.Models;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DualView.GUI.ViewModels;

public sealed class ImportSectionViewModel : ViewModelBase, IDisposable
{
    private const double NormalPreviewImageWidth = 110;
    private const double NormalPreviewImageHeight = 145;
    private const double PreviewImageBigScale = 2.5;
    private const double NormalPreviewScrollViewerHeight = 300;
    private const double PreviewScrollViewerBigHeightScale = 3;

    private readonly IClientDatabaseService? databaseService;
    private readonly ILogger? logger;
    private readonly IWindowService? windowService;
    private readonly IServiceProvider? serviceProvider;
    private readonly ISignalRService? signalRService;
    private readonly IBackendAPI? backendAPI;
    private readonly long id;
    private readonly SemaphoreSlim saveLock = new(1, 1);
    private readonly ICollectionBrowse? collectionBrowse;

    private CancellationTokenSource? nameSaveCancellation;
    private CancellationTokenSource? folderPathInitializationCancellation;
    private CancellationTokenSource? importStatusCancellation;
    private CancellationTokenSource? similarityGroupsCancellation;
    private VisualSimilarityGroupsDTO? similarityGroups;
    private bool isInitialized;
    private bool disposed;
    private int folderPathInitializationCount;
    private bool isRefreshingActive;

    private int targetNameSearchVersion;

    // Preview constructor
    public ImportSectionViewModel()
    {
        databaseService = null!;
        backendAPI = null;
        signalRService = null;
        Name = "Test name";

        FolderPicker = new FolderPickerViewModel();
        TagEditor = new TagEditorViewModel();
        ImageTagEditor = new TagEditorViewModel();
        RemoveAfterImport = true;
        PreventFullImport = false;
        id = -1;
        IsActive = true;
        TargetFolderId = 1;
        isInitialized = true;
    }

    [ActivatorUtilitiesConstructor]
    public ImportSectionViewModel(UploadSectionDTO section, IClientDatabaseService databaseService,
        ILogger? logger, IWindowService? windowService, ILogger<FolderPickerViewModel>? folderPickerLogger,
        IServiceProvider? serviceProvider, ISignalRService? signalRService, IBackendAPI? backendAPI)
    {
        this.databaseService = databaseService;
        this.logger = logger;
        this.windowService = windowService;
        this.serviceProvider = serviceProvider;
        this.signalRService = signalRService;
        this.backendAPI = backendAPI;
        collectionBrowse = new ImportSectionBrowse(section.Id, databaseService,
            serviceProvider ?? Program.ServiceProvider!, IsMediaSelected, SetMediaSelected);

        if (windowService != null)
        {
            TagEditor = new TagEditorViewModel(databaseService, windowService);
            ImageTagEditor = new TagEditorViewModel(databaseService, windowService);
            TagEditor.ConfigureUploadSections([section.Id]);
        }
        else
        {
            // Dummy
            TagEditor = new TagEditorViewModel();
            ImageTagEditor = new TagEditorViewModel();
        }

        id = section.Id;
        Name = section.Name;
        KeepEvenWhenEmpty = section.KeepTarget;
        RemoveAfterImport = section.RemoveAfterImport;
        PreventFullImport = section.PreventFullImport;
        IsActive = section.Selected;
        TargetFolderId = section.TargetFolderId;

        // If one service is given, assume all are available
        FolderPicker = folderPickerLogger != null
            ? new FolderPickerViewModel(folderPickerLogger, databaseService, windowService!, serviceProvider!)
            : new FolderPickerViewModel();
        FolderPicker.PropertyChanged += OnFolderPickerPropertyChanged;
        _ = InitializeFolderPathAsync(section.TargetFolderId);

        foreach (var media in section.Media)
        {
            var viewer = new MediaViewerViewModel(logger ?? NullLogger.Instance, windowService!)
            {
                Name = media.OriginalFileName,
                MediaToShow = new ServerMediaSource(new ConfiguredMediaInfo(media),
                    serviceProvider ?? Program.ServiceProvider!),
                MediaOpenResources = new ShowMediaInSeparateWindow(windowService!, collectionBrowse),
                ShowingThumbnail = true,
                AllowSelection = true,
                Selected = false,
                CustomWidth = NormalPreviewImageWidth,
                CustomHeight = NormalPreviewImageHeight,
            };
            Media.Add(viewer);
            viewer.OnSelectionChanged += OnMediaSelectionChanged;
        }

        isInitialized = true;
        if (signalRService != null)
        {
            signalRService.OnUploadSectionActiveChanged += OnUploadSectionActiveChanged;
            signalRService.OnUploadSectionUpdated += OnUploadSectionUpdated;
            signalRService.OnUploadSectionContentsUpdated += OnUploadSectionContentsUpdated;
        }
    }

    public ObservableCollection<MediaViewerViewModel> Media { get; } = new();
    public FolderPickerViewModel FolderPicker { get; }
    public TagEditorViewModel TagEditor { get; }
    public TagEditorViewModel ImageTagEditor { get; }

    public MediaViewerViewModel? SelectedImageViewer
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public long Id => id;

    public bool CollectionTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public bool ImagesTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsCollapsed
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string Name
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized)
                ScheduleNameSave();
        }
    }

    public string? SelectedTargetName
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                if (value != null && Name != value)
                    Name = value;
            }
        }
    }

    public List<string> TargetNameSuggestions
    {
        get;
        set => SetProperty(ref field, value);
    } = new();

    public long TargetFolderId
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized)
                SaveImmediately();
        }
    }

    public bool KeepEvenWhenEmpty
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized)
                SaveImmediately();
        }
    }

    public bool RemoveAfterImport
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized)
                SaveImmediately();
        }
    }

    public bool PreventFullImport
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized)
                SaveImmediately();
        }
    }

    public bool BigPreviewImages
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                var width = GetPreviewImageWidth();
                var height = GetPreviewImageHeight();
                foreach (var viewer in Media)
                {
                    viewer.CustomWidth = width;
                    viewer.CustomHeight = height;
                }

                OnPropertyChanged(nameof(PreviewScrollViewerHeight));
            }
        }
    }

    public double PreviewScrollViewerHeight => BigPreviewImages
        ? NormalPreviewScrollViewerHeight * PreviewScrollViewerBigHeightScale
        : NormalPreviewScrollViewerHeight;

    public bool ShowImageTagEditor
    {
        get;
        set
        {
            if (!SetProperty(ref field, value))
                return;

            OnPropertyChanged(nameof(ImageListColumnSpan));
            UpdateSelectedImageViewer();
        }
    }

    public int ImageListColumnSpan => ShowImageTagEditor ? 1 : 2;

    public string SelectedMediaText
    {
        get
        {
            var selected = Media.Where(item => item.Selected).ToList();
            return selected.Count switch
            {
                0 => "No media selected",
                1 => $"Selected media with ID {((ServerMediaSource)selected[0].MediaToShow!).ServerId}",
                _ => $"{selected.Count} media selected",
            };
        }
    }

    public bool AutoDeselectAfterImport
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsActive
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && isInitialized && !isRefreshingActive)
                SaveActiveImmediately();
        }
    }

    public int ImageCount => Media.Count;
    public int SelectedCount => Media.Count(item => item.Selected);

    public string? ImportStatusText
    {
        get;
        private set => SetProperty(ref field, value);
    }

    /// <summary>
    ///   When true, markers are drawn between the groups the latest visual similarity sort created
    /// </summary>
    public bool ShowSimilarityGroups
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                UpdateSimilarityGroupMarkers();
        }
    } = true;

    public bool HasSimilarityGroups => similarityGroups != null;

    public string? SimilarityGroupsText
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public bool IsMediaSelected(long mediaId)
    {
        return Media.FirstOrDefault(item => GetMediaId(item) == mediaId)?.Selected ?? false;
    }

    public async Task LoadTargetNameSuggestionsAsync(string search)
    {
        var searchVersion = ++targetNameSearchVersion;
        if (search.Trim().Length <= 2 || databaseService == null)
        {
            TargetNameSuggestions = [];
            return;
        }

        try
        {
            var names = await databaseService.SearchUploadTargetNamesAsync(search);
            if (searchVersion != targetNameSearchVersion)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (searchVersion == targetNameSearchVersion)
                    TargetNameSuggestions = names;
            });
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to load upload target name suggestions");
        }
    }

    public void SelectCollectionTab()
    {
        CollectionTabSelected = true;
        ImagesTabSelected = false;
        IsCollapsed = false;
    }

    public void SelectImagesTab()
    {
        CollectionTabSelected = false;
        ImagesTabSelected = true;
        IsCollapsed = false;
    }

    public void Collapse()
    {
        CollectionTabSelected = false;
        ImagesTabSelected = false;
        IsCollapsed = true;
    }

    public async Task SetActiveAsync()
    {
        if (databaseService == null)
            return;

        await databaseService.SetUploadSectionActiveAsync(IsActive ? id : null);

        // Make really sure we got the latest state properly
        var section = await databaseService.GetUploadSectionAsync(id);
        if (section == null)
            return;

        isRefreshingActive = true;
        try
        {
            IsActive = section.Selected;
        }
        finally
        {
            isRefreshingActive = false;
        }
    }

    public async Task SaveAsync()
    {
        CancelNameSave();
        await SaveCurrentValuesAsync();
    }

    public async Task ImportAsync()
    {
        if (databaseService == null)
            return;

        if (PreventFullImport && Media.All(item => !item.Selected))
        {
            windowService?.ShowErrorWindow("Import prevented",
                new InvalidOperationException("Select at least one image before importing."));
            return;
        }

        try
        {
            await SaveAsync();

            var selected = Media.Where(item => item.Selected)
                .Select(item => ((ServerMediaSource)item.MediaToShow!).ServerId).ToList();
            var result = await databaseService.ImportUploadSectionAsync(id, selected.Count == 0 ? null : selected);
            ShowImportStatus($"Imported {result.ImportedCount} image(s) to collection '{result.CollectionName}'.");

            if (AutoDeselectAfterImport)
                DeselectAll();
        }
        catch (Exception ex)
        {
            ShowImportStatus($"Import failed: {ex.Message}");
            windowService?.ShowErrorWindow("Failed to import section", ex);
        }
    }

    public async Task CloneAsync()
    {
        if (databaseService == null)
            return;

        try
        {
            await databaseService.CloneUploadSectionAsync(id);
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to clone import section", ex);
        }
    }

    public void PopOut()
    {
        windowService?.ShowWindow<ImportSectionWindowViewModel>(window => _ = window.InitializeAsync(id));
    }

    public async Task DeleteAsync()
    {
        if (databaseService == null)
            return;

        if (Media.Count > 0)
        {
            var proceed = windowService == null || await windowService.ShowConfirmationWindow(
                "DELETE import section?",
                $"This import section contains {Media.Count} image(s). Delete it and abandon these images?",
                true) == true;

            if (!proceed)
                return;
        }

        try
        {
            await databaseService.DeleteUploadSectionAsync(id);
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to delete import section", ex);
        }
    }

    public async Task RemoveSelectedAsync()
    {
        var selected = Media.Where(item => item.Selected).ToList();
        await databaseService!.RemoveMediaFromUploadSectionAsync(id,
            selected.Select(item => ((ServerMediaSource)item.MediaToShow!).ServerId).ToList());
        foreach (var item in selected)
        {
            item.OnSelectionChanged -= OnMediaSelectionChanged;
            item.Dispose();
            Media.Remove(item);
        }

        OnPropertyChanged(nameof(ImageCount));
        OnPropertyChanged(nameof(SelectedCount));
        UpdateSelectedImageViewer();
        UpdateSimilarityGroupMarkers();
    }

    public void DeselectAll()
    {
        foreach (var item in Media)
            item.Selected = false;

        UpdateSelectedImageViewer();
    }

    public async Task ReverseImagesAsync()
    {
        if (databaseService == null || Media.Count < 2)
            return;

        var selectedItems = Media.Where(item => item.Selected).ToList();
        if (selectedItems.Count == 1)
            return;

        var desiredOrder = Media.ToList();
        if (selectedItems.Count == 0)
        {
            desiredOrder.Reverse();
        }
        else
        {
            var selectedIndices = Media
                .Select((item, index) => item.Selected ? index : -1)
                .Where(index => index >= 0)
                .ToList();
            for (var index = 0; index < selectedIndices.Count; ++index)
                desiredOrder[selectedIndices[index]] = selectedItems[selectedItems.Count - 1 - index];
        }

        try
        {
            await databaseService.ReorderUploadSectionAsync(id,
                desiredOrder.Select(item => ((ServerMediaSource)item.MediaToShow!).ServerId).ToList());

            for (var index = 0; index < desiredOrder.Count; ++index)
            {
                var currentIndex = Media.IndexOf(desiredOrder[index]);
                if (currentIndex != index)
                    Media.Move(currentIndex, index);
            }

            UpdateSimilarityGroupMarkers();
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to reverse images", ex);
        }
    }

    public Task SortByVisualSimilarityAsync()
    {
        return SortByVisualSimilarityWithModeAsync(VisualSimilaritySortMode.Paired);
    }

    public Task SortByVisualSimilarityGroupedAsync()
    {
        return SortByVisualSimilarityWithModeAsync(VisualSimilaritySortMode.Grouped);
    }

    public async Task SortByVisualSimilarityWithModeAsync(VisualSimilaritySortMode mode)
    {
        if (backendAPI == null || windowService == null || Media.Count < 2)
            return;

        try
        {
            var operationId = await backendAPI.StartImportSectionVisualSimilaritySort(id, mode);
            windowService.ShowOperationStatus(operationId);
            _ = WaitForSimilarityGroupsAsync(operationId);
        }
        catch (Exception ex)
        {
            windowService.ShowErrorWindow("Failed to sort import section", ex);
        }
    }

    /// <summary>
    ///   Removes the similarity group markers until the next visual similarity sort
    /// </summary>
    public void ClearSimilarityGroups()
    {
        CancelSimilarityGroupsWait();
        similarityGroups = null;
        SimilarityGroupsText = null;
        OnPropertyChanged(nameof(HasSimilarityGroups));
        UpdateSimilarityGroupMarkers();
    }

    public async Task MoveMediaAsync(ImportMediaDragData dragData, int index, bool copy)
    {
        if (databaseService == null)
            return;

        var mediaIds = dragData.MediaIds
            .Where(mediaId => dragData.SourceSection.Media.Any(media =>
                ((ServerMediaSource)media.MediaToShow!).ServerId == mediaId))
            .Distinct()
            .ToList();
        if (mediaIds.Count == 0)
            return;

        if (ReferenceEquals(dragData.SourceSection, this))
        {
            if (copy)
                return;

            var currentIds = Media
                .Select(media => ((ServerMediaSource)media.MediaToShow!).ServerId)
                .ToList();
            var movedIds = currentIds.Where(mediaIds.Contains).ToList();
            var originalIndex = Math.Clamp(index, 0, currentIds.Count);
            index -= currentIds.Take(originalIndex).Count(mediaIds.Contains);
            currentIds.RemoveAll(mediaIds.Contains);
            index = Math.Clamp(index, 0, currentIds.Count);
            currentIds.InsertRange(index, movedIds);

            try
            {
                await databaseService.ReorderUploadSectionAsync(id, currentIds);
                await RefreshContentsAsync();
            }
            catch (Exception ex)
            {
                windowService?.ShowErrorWindow("Failed to reorder images", ex);
            }

            return;
        }

        var targetIds = Media
            .Select(media => ((ServerMediaSource)media.MediaToShow!).ServerId)
            .ToList();

        try
        {
            var idsToAdd = mediaIds.Where(mediaId => !targetIds.Contains(mediaId)).ToList();
            foreach (var mediaId in idsToAdd)
                await databaseService.AddMediaToUploadSectionAsync(mediaId, id, targetIds.Count);

            index = Math.Clamp(index, 0, targetIds.Count);
            targetIds.InsertRange(index, idsToAdd);
            await databaseService.ReorderUploadSectionAsync(id, targetIds);
            if (!copy)
            {
                await dragData.SourceSection.databaseService!.RemoveMediaFromUploadSectionAsync(
                    dragData.SourceSection.id, mediaIds);
            }

            await RefreshContentsAsync();
            if (!copy)
                await dragData.SourceSection.RefreshContentsAsync();
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to move images", ex);
        }
    }

    public async Task RefreshDetailsAsync()
    {
        if (databaseService == null)
            return;

        var section = await databaseService.GetUploadSectionAsync(id);
        if (section == null)
            return;

        await Dispatcher.UIThread.InvokeAsync(() => ApplySectionDetails(section));
    }

    public async Task RefreshContentsAsync()
    {
        if (databaseService == null)
            return;

        var section = await databaseService.GetUploadSectionAsync(id);
        if (section == null)
            return;

        await Dispatcher.UIThread.InvokeAsync(() => ApplySectionContents(section));
    }

    public void UpdateFromServer(UploadSectionDTO section)
    {
        ApplySectionDetails(section);
        ApplySectionContents(section);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        isInitialized = false;
        foreach (var media in Media)
        {
            media.OnSelectionChanged -= OnMediaSelectionChanged;
            media.Dispose();
        }

        Media.Clear();
        FolderPicker.PropertyChanged -= OnFolderPickerPropertyChanged;
        FolderPicker.Dispose();
        DisposeSelectedImageViewer();
        CancelNameSave();
        CancelImportStatus();
        CancelSimilarityGroupsWait();

        try
        {
            folderPathInitializationCancellation?.Cancel();
            folderPathInitializationCancellation?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed
        }

        signalRService?.OnUploadSectionActiveChanged -= OnUploadSectionActiveChanged;
        signalRService?.OnUploadSectionUpdated -= OnUploadSectionUpdated;
        signalRService?.OnUploadSectionContentsUpdated -= OnUploadSectionContentsUpdated;
    }

    private async Task InitializeFolderPathAsync(long folderId)
    {
        if (databaseService == null)
            return;

        folderPathInitializationCancellation?.Cancel();
        folderPathInitializationCancellation?.Dispose();
        folderPathInitializationCancellation = new CancellationTokenSource();
        var cancellationToken = folderPathInitializationCancellation.Token;

        try
        {
            var path = folderId == MediaFolderInfo.RootFolderId
                ? "/"
                : await databaseService.GetMediaFolderPath(folderId);
            cancellationToken.ThrowIfCancellationRequested();

            ++folderPathInitializationCount;
            try
            {
                await FolderPicker.NavigateToPathAsync(path);
            }
            finally
            {
                --folderPathInitializationCount;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to resolve import target folder {FolderId}", folderId);
        }
    }

    private async void OnFolderPickerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (databaseService == null)
            return;

        if (e.PropertyName != nameof(FolderPickerViewModel.SelectedPath) || folderPathInitializationCount > 0)
            return;

        var selectedPath = FolderPicker.SelectedPath;
        var folder = await databaseService.GetMediaFolderFromPathAsync(selectedPath);
        if (selectedPath != FolderPicker.SelectedPath)
            return;

        TargetFolderId = folder?.Id ?? MediaFolderInfo.RootFolderId;
    }

    private void OnUploadSectionActiveChanged(long? activeSectionId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            isRefreshingActive = true;
            try
            {
                IsActive = activeSectionId == id;
            }
            finally
            {
                isRefreshingActive = false;
            }
        });
    }

    private void OnUploadSectionUpdated(long sectionId)
    {
        if (sectionId == id)
            _ = RefreshDetailsAsync();
    }

    private void OnUploadSectionContentsUpdated(long sectionId)
    {
        if (sectionId == id)
            _ = RefreshContentsAsync();
    }

    private void ApplySectionDetails(UploadSectionDTO section)
    {
        if (disposed)
            return;

        isInitialized = false;
        try
        {
            Name = section.Name;
            KeepEvenWhenEmpty = section.KeepTarget;
            RemoveAfterImport = section.RemoveAfterImport;
            PreventFullImport = section.PreventFullImport;
            TargetFolderId = section.TargetFolderId;
            IsActive = section.Selected;
        }
        finally
        {
            isInitialized = true;
        }

        _ = TagEditor.RefreshAsync();
        if (FolderPicker.CurrentFolderId != section.TargetFolderId)
            _ = InitializeFolderPathAsync(section.TargetFolderId);
    }

    private void ApplySectionContents(UploadSectionDTO section)
    {
        if (disposed)
            return;

        var existingViewers = Media.ToDictionary(item => ((ServerMediaSource)item.MediaToShow!).ServerId);
        var desiredViewers = new List<MediaViewerViewModel>();
        foreach (var media in section.Media)
        {
            if (existingViewers.Remove(media.Id, out var viewer))
            {
                viewer.Name = media.OriginalFileName;
            }
            else
            {
                viewer = CreateMediaViewer(media);
            }

            desiredViewers.Add(viewer);
        }

        foreach (var removedViewer in existingViewers.Values)
        {
            removedViewer.OnSelectionChanged -= OnMediaSelectionChanged;
            removedViewer.Dispose();
        }

        for (var index = 0; index < desiredViewers.Count; ++index)
        {
            if (index < Media.Count && ReferenceEquals(Media[index], desiredViewers[index]))
                continue;

            var currentIndex = Media.IndexOf(desiredViewers[index]);
            if (currentIndex >= 0)
            {
                Media.Move(currentIndex, index);
            }
            else
            {
                Media.Insert(index, desiredViewers[index]);
            }
        }

        while (Media.Count > desiredViewers.Count)
            Media.RemoveAt(Media.Count - 1);

        OnPropertyChanged(nameof(ImageCount));
        OnPropertyChanged(nameof(SelectedCount));
        UpdateSelectedImageViewer();
        UpdateSimilarityGroupMarkers();
    }

    private async Task WaitForSimilarityGroupsAsync(long operationId)
    {
        if (backendAPI == null)
            return;

        CancelSimilarityGroupsWait();
        var cancellation = new CancellationTokenSource();
        similarityGroupsCancellation = cancellation;
        var cancellationToken = cancellation.Token;

        try
        {
            while (true)
            {
                var status = await backendAPI.GetOperationStatus(operationId);

                // A lost operation is also an error, in which case the groups may still have been stored
                if (status.Completed || status.Error)
                    break;

                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }

            var groups = await backendAPI.GetImportSectionSimilarityGroups(id);
            cancellationToken.ThrowIfCancellationRequested();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (disposed || cancellationToken.IsCancellationRequested)
                    return;

                similarityGroups = groups;
                SimilarityGroupsText = groups != null ? FormatSimilarityGroupsSummary(groups) : null;
                OnPropertyChanged(nameof(HasSimilarityGroups));
                UpdateSimilarityGroupMarkers();
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to get visual similarity groups for import section {SectionId}", id);
        }
    }

    private void CancelSimilarityGroupsWait()
    {
        try
        {
            similarityGroupsCancellation?.Cancel();
            similarityGroupsCancellation?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed
        }

        similarityGroupsCancellation = null;
    }

    /// <summary>
    ///   Marks the items after which a similarity group ends. This is based on the current item order so the markers
    ///   stay correct even if items are moved after sorting.
    /// </summary>
    private void UpdateSimilarityGroupMarkers()
    {
        if (similarityGroups == null || !ShowSimilarityGroups)
        {
            foreach (var viewer in Media)
            {
                viewer.IsGroupEnd = false;
                viewer.GroupInfo = null;
            }

            return;
        }

        var groupOfMedia = new Dictionary<long, int>();
        for (var groupIndex = 0; groupIndex < similarityGroups.Groups.Count; ++groupIndex)
        {
            foreach (var mediaId in similarityGroups.Groups[groupIndex].MediaIds)
                groupOfMedia[mediaId] = groupIndex;
        }

        for (var index = 0; index < Media.Count; ++index)
        {
            var viewer = Media[index];
            var group = groupOfMedia.GetValueOrDefault(GetMediaId(viewer), -1);

            // Items not part of any group (for example added after sorting) are separated from everything
            var isLast = index == Media.Count - 1;
            var groupEnds = !isLast && (group < 0 ||
                group != groupOfMedia.GetValueOrDefault(GetMediaId(Media[index + 1]), -1));

            viewer.IsGroupEnd = groupEnds;
            viewer.GroupInfo = group >= 0
                ? FormatSimilarityGroupInfo(similarityGroups, group)
                : "Not part of any similarity group";
        }
    }

    private static string FormatSimilarityGroupsSummary(VisualSimilarityGroupsDTO groups)
    {
        var sizes = groups.Groups
            .GroupBy(g => g.MediaIds.Count)
            .OrderByDescending(g => g.Key)
            .Select(g => $"{g.Key}×{g.Count()}");

        return $"Similarity groups ({groups.Mode}): {groups.Groups.Count} groups, sizes {string.Join(", ", sizes)}, " +
            $"median score {groups.MedianScore:0.#####}";
    }

    private static string FormatSimilarityGroupInfo(VisualSimilarityGroupsDTO groups, int groupIndex)
    {
        var group = groups.Groups[groupIndex];
        var lines = new List<string>
        {
            $"Group {groupIndex + 1} of {groups.Groups.Count}: {group.MediaIds.Count} image(s)",
        };

        if (group.BiggestLinkScore != null)
            lines.Add($"Biggest link score: {group.BiggestLinkScore:0.#####}");

        if (group.RejectedCandidateScore != null)
        {
            lines.Add(group.MediaIds.Count == 1
                ? $"Ungrouped, closest other ungrouped image: {group.RejectedCandidateScore:0.#####} > " +
                $"group start threshold {group.RejectedCandidateThreshold:0.#####}"
                : $"Stopped by next candidate: {group.RejectedCandidateScore:0.#####} > threshold " +
                $"{group.RejectedCandidateThreshold:0.#####}");
        }

        lines.Add($"Median score: {groups.MedianScore:0.#####}");
        return string.Join(Environment.NewLine, lines);
    }

    private MediaViewerViewModel CreateMediaViewer(MediaFileDTO media)
    {
        var viewer = new MediaViewerViewModel(logger ?? NullLogger.Instance, windowService!)
        {
            Name = media.OriginalFileName,
            MediaToShow = new ServerMediaSource(new ConfiguredMediaInfo(media),
                serviceProvider ?? Program.ServiceProvider!),
            MediaOpenResources = new ShowMediaInSeparateWindow(windowService!, collectionBrowse),
            ShowingThumbnail = true,
            AllowSelection = true,
            Selected = false,
            CustomWidth = GetPreviewImageWidth(),
            CustomHeight = GetPreviewImageHeight(),
        };
        viewer.OnSelectionChanged += OnMediaSelectionChanged;
        return viewer;
    }

    private void SaveActiveImmediately()
    {
        _ = SaveActiveImmediatelyAsync();
    }

    private async Task SaveActiveImmediatelyAsync()
    {
        try
        {
            if (id >= 0)
                await SetActiveAsync();
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to update active import section");
        }
    }

    private void ScheduleNameSave()
    {
        CancelNameSave();
        nameSaveCancellation = new CancellationTokenSource();
        _ = SaveNameAfterDelayAsync(nameSaveCancellation.Token);
    }

    private async Task SaveNameAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            await SaveCurrentValuesAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to save import section name");
        }
    }

    private void SaveImmediately()
    {
        CancelNameSave();
        _ = SaveImmediatelyAsync();
    }

    private async Task SaveImmediatelyAsync()
    {
        try
        {
            await SaveCurrentValuesAsync();
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to save import section settings");
        }
    }

    private async Task SaveCurrentValuesAsync()
    {
        if (id < 0 || databaseService == null)
            return;

        await saveLock.WaitAsync();
        try
        {
            await databaseService.SaveUploadSectionAsync(new UploadSectionDTO
            {
                Id = id, Name = Name.Trim(), KeepTarget = KeepEvenWhenEmpty, RemoveAfterImport = RemoveAfterImport,
                PreventFullImport = PreventFullImport, TargetFolderId = TargetFolderId,
            });
        }
        finally
        {
            saveLock.Release();
        }
    }

    private void CancelNameSave()
    {
        nameSaveCancellation?.Cancel();
        nameSaveCancellation?.Dispose();
        nameSaveCancellation = null;
    }

    private void ShowImportStatus(string status)
    {
        CancelImportStatus();
        importStatusCancellation = new CancellationTokenSource();
        var cancellationToken = importStatusCancellation.Token;
        ImportStatusText = status;
        _ = ClearImportStatusAsync(cancellationToken);
    }

    private async Task ClearImportStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
            ImportStatusText = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void CancelImportStatus()
    {
        importStatusCancellation?.Cancel();
        importStatusCancellation?.Dispose();
        importStatusCancellation = null;
    }

    private void OnMediaSelectionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(SelectedCount));
        UpdateSelectedImageViewer();

        if (sender is MediaViewerViewModel viewer && viewer.MediaToShow is ServerMediaSource media &&
            collectionBrowse is IMediaSelectionBrowse selectionBrowse)
        {
            selectionBrowse.NotifySelectionChanged(media.ServerId, viewer.Selected);
        }
    }

    private void SetMediaSelected(long mediaId, bool selected)
    {
        var viewer = Media.FirstOrDefault(item => GetMediaId(item) == mediaId);
        if (viewer != null)
            viewer.Selected = selected;
    }

    private static long GetMediaId(MediaViewerViewModel viewer)
    {
        return ((ServerMediaSource)viewer.MediaToShow!).ServerId;
    }

    private void UpdateSelectedImageViewer()
    {
        OnPropertyChanged(nameof(SelectedMediaText));

        var selected = Media.Where(item => item.Selected).ToList();

        if (!ShowImageTagEditor || selected.Count == 0)
        {
            ImageTagEditor.ConfigureMedia([]);
            DisposeSelectedImageViewer();
            return;
        }

        ImageTagEditor.ConfigureMedia(selected.Select(item => ((ServerMediaSource)item.MediaToShow!).ServerId));

        var media = (ServerMediaSource)selected[0].MediaToShow!;
        if (SelectedImageViewer?.MediaToShow is ServerMediaSource current && current.ServerId == media.ServerId)
            return;

        DisposeSelectedImageViewer();
        var viewer = new MediaViewerViewModel(logger ?? NullLogger.Instance, windowService!)
        {
            Name = selected[0].Name,
            MediaToShow = new ServerMediaSource(media.Info, serviceProvider ?? Program.ServiceProvider!),
            MediaOpenResources = new ShowMediaInSeparateWindow(windowService!, collectionBrowse),
            ShowingThumbnail = false,
            AllowPanning = true,
            CustomWidth = double.NaN,
            CustomHeight = double.NaN,
        };
        SelectedImageViewer = viewer;
    }

    private void DisposeSelectedImageViewer()
    {
        var viewer = SelectedImageViewer;
        if (viewer == null)
            return;

        SelectedImageViewer = null;
        viewer.Dispose();
    }

    private double GetPreviewImageWidth() => BigPreviewImages
        ? NormalPreviewImageWidth * PreviewImageBigScale
        : NormalPreviewImageWidth;

    private double GetPreviewImageHeight() => BigPreviewImages
        ? NormalPreviewImageHeight * PreviewImageBigScale
        : NormalPreviewImageHeight;
}
