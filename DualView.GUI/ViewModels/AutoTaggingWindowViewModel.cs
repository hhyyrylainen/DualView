using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using DualView.GUI.Models;
using DualView.GUI.Services;
using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Requests;
using DualView.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DualView.GUI.ViewModels;

public enum AutoTagFilterMode
{
    All,
    Untagged,
    HasNewTags,
}

public sealed partial class AutoTaggingWindowViewModel : ViewModelBase, IDisposable
{
    public const int MaxConcurrentJobs = 2;
    public const int MaxExistingTagsInPrompt = 20;
    private const int ParseBatchChunkSize = 5000;

    public const string DefaultWindowPromptTemplate =
        "This image is part of collection '{0}' where the name may give clues as to the content. " +
        "Already known tags on the image are: {1}";

    public const string NoKnownTagsText = "no tags are yet known for this image";

    private readonly ILogger<AutoTaggingWindowViewModel>? logger;
    private readonly IClientDatabaseService? databaseService;
    private readonly IBackendAPI? backendAPI;
    private readonly IWindowService? windowService;
    private readonly ISignalRService? signalRService;
    private readonly IServiceProvider? serviceProvider;

    private readonly SemaphoreSlim activeJobsSemaphore = new(MaxConcurrentJobs, MaxConcurrentJobs);
    private readonly SemaphoreSlim warningReevaluationLock = new(1, 1);
    private readonly LinkedList<AutoTaggingItemViewModel> jobQueue = new();
    private readonly Lock queueLock = new();
    private readonly Lock reevaluationStateLock = new();
    private readonly Lock headlessUiLock = new();
    private readonly List<AutoTaggingItemViewModel> allItems = new();
    private readonly Dictionary<long, AutoTaggingItemViewModel> itemsByMediaId = new();
    private readonly List<AutoTaggingItemViewModel> filteredItems = new();
    private readonly Dictionary<long, HashSet<string>> warningRawTagsByMedia = new();

    private CancellationTokenSource? taggingCts;
    private Action? onTagsApplied;
    private string defaultPromptFromSettings = DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;
    private string collectionName = string.Empty;
    private int activeJobCount;
    private int queuedJobCount;
    private bool isProcessingQueue;
    private bool reevaluationScheduledOrRunning;
    private bool reevaluationRerunNeeded;
    private int pageSize = 25;
    private int currentPage = 1;
    private int totalPages = 1;
    private int totalItemCount;
    private int totalPendingTagCount;
    private int currentPagePendingTagCount;
    private int imagesWithPendingTagsCount;
    private int untaggedSupportedImageCount;
    private bool hasTagMissingCandidate;
    private bool hasTagAllCandidate;
    private bool canTagMissing;
    private bool canTagAll;
    private bool canApply;
    private bool canApplyCurrentPage;
    private bool canClearPending;
    private bool disposed;

    // Design-time constructor
    public AutoTaggingWindowViewModel()
    {
        Title = "DualView - Automatic Tagging (Sample Collection)";
        collectionName = "Sample Collection";
        IsCollectionMode = true;
        IsConfigured = true;

        var sampleItem = new AutoTaggingItemViewModel();
        allItems.Add(sampleItem);
        itemsByMediaId[sampleItem.MediaId] = sampleItem;
        RebuildFilteredItems(true);
        Warnings.Add(new AutoTagWarningViewModel(1, "example_image.png", "overly specific phrase", null,
            _ => { }, _ => { }));
        warningRawTagsByMedia[1] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "overly specific phrase", };
        IsWarningsPanelOpen = true;
        UpdateSummaryProperties();
    }

    [ActivatorUtilitiesConstructor]
    public AutoTaggingWindowViewModel(ILogger<AutoTaggingWindowViewModel> logger,
        IClientDatabaseService databaseService, IBackendAPI backendAPI, IWindowService windowService,
        ISignalRService signalRService, IServiceProvider serviceProvider)
    {
        this.logger = logger;
        this.databaseService = databaseService;
        this.backendAPI = backendAPI;
        this.windowService = windowService;
        this.signalRService = signalRService;
        this.serviceProvider = serviceProvider;

        signalRService.OnAppSettingsUpdated += TriggerReloadSettings;
        signalRService.OnTagsUpdated += TriggerReevaluateUnparseableWarnings;
        signalRService.OnTagUpdated += TriggerReevaluateUnparseableWarningsForTag;
        signalRService.OnTagModifiersUpdated += TriggerReevaluateUnparseableWarnings;
    }

    public BulkObservableCollection<AutoTaggingItemViewModel> VisibleItems { get; } = new();
    public BulkObservableCollection<AutoTagWarningViewModel> Warnings { get; } = new();
    public AutoTagFilterMode[] FilterOptions { get; } = Enum.GetValues<AutoTagFilterMode>();
    public int[] PageSizeOptions { get; } = [10, 25, 50, 100,];

    /// <summary>
    ///   Polling interval per active job. Defaults to 1 second as required.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    ///   Debounce delay for coalescing burst SignalR tag update notifications (such as OnTagUpdated + OnTagsUpdated).
    /// </summary>
    public TimeSpan ReevaluationDebounceDelay { get; set; } = TimeSpan.FromMilliseconds(50);

    /// <summary>
    ///   Collection this window was opened for, or null when tagging a single image
    /// </summary>
    public long? TargetCollectionId { get; private set; }

    /// <summary>
    ///   Media file this window was opened for, or null when tagging a collection
    /// </summary>
    public long? TargetMediaId { get; private set; }

    public string Title
    {
        get;
        private set => SetProperty(ref field, value);
    } = "DualView - Automatic Tagging";

    public bool IsCollectionMode
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(IsSingleImageMode));
        }
    }

    public bool IsSingleImageMode => !IsCollectionMode;

    public bool IsLoading
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                NotifyActionAvailabilityChanged();
        }
    }

    public bool IsApplying
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                NotifyActionAvailabilityChanged();
        }
    }

    public bool IsConfigured
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                NotifyActionAvailabilityChanged();
        }
    } = true;

    public bool IsPromptPanelOpen
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsWarningsPanelOpen
    {
        get;
        set => SetProperty(ref field, value);
    }

    public string WindowPromptTemplate
    {
        get;
        set => SetProperty(ref field, value);
    } = DefaultWindowPromptTemplate;

    public string PromptPlaceholderHelpText =>
        "Placeholders: {0} = collection name, {1} = first 20 already-known tags on the image " +
        $"(or \"{NoKnownTagsText}\" when none). Appended after a newline to the default prompt from Settings.";

    public AutoTagFilterMode FilterMode
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                RebuildFilteredItems(true);
        }
    } = AutoTagFilterMode.All;

    public int PageSize
    {
        get => pageSize;
        set
        {
            var clamped = Math.Max(1, value);
            if (SetProperty(ref pageSize, clamped))
                RebuildFilteredItems(true);
        }
    }

    public int CurrentPage
    {
        get => currentPage;
        set
        {
            var clamped = Math.Clamp(value, 1, totalPages);
            if (SetProperty(ref currentPage, clamped))
            {
                UpdateCurrentPageItems();
                ScrollToTopRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                NotifyPaginationPropertiesChanged();
            }
        }
    }

    public int TotalPages
    {
        get => totalPages;
        private set
        {
            if (SetProperty(ref totalPages, Math.Max(1, value)))
                NotifyPaginationPropertiesChanged();
        }
    }

    public bool CanNavigateBackwards => CurrentPage > 1;
    public bool CanNavigateForwards => CurrentPage < TotalPages;
    public string PageInfoText => $"Page {CurrentPage} / {TotalPages} ({filteredItems.Count} shown)";

    public string StatusMessage
    {
        get;
        private set => SetProperty(ref field, value);
    } = string.Empty;

    public string SummaryText
    {
        get;
        private set => SetProperty(ref field, value);
    } = string.Empty;

    public string PendingSummaryText
    {
        get;
        private set => SetProperty(ref field, value);
    } = "No pending tag changes.";

    public string WarningsButtonText => $"Warnings ({Warnings.Count})";

    public bool HasWarnings => Warnings.Count > 0;

    public bool IsTaggingActive
    {
        get
        {
            lock (queueLock)
            {
                return activeJobCount > 0 || queuedJobCount > 0;
            }
        }
    }

    public int TotalItemCount => totalItemCount;
    public int TotalPendingTagCount => totalPendingTagCount;
    public int CurrentPagePendingTagCount => currentPagePendingTagCount;
    public int ImagesWithPendingTagsCount => imagesWithPendingTagsCount;
    public int UntaggedSupportedImageCount => untaggedSupportedImageCount;

    public bool CanTagMissing => canTagMissing;

    public bool CanTagAll => canTagAll;

    public bool CanApply => canApply;

    public bool CanApplyCurrentPage => canApplyCurrentPage;

    public bool CanClearPending => canClearPending;

    public event EventHandler? CloseRequested;
    public event EventHandler? ScrollToTopRequested;

    public async Task InitializeForCollectionAsync(long collectionId, string? fallbackCollectionName = null,
        Action? appliedCallback = null)
    {
        if (databaseService == null)
            return;

        // These need to be set before the first await so that window recovery can read them when the window is shown
        TargetCollectionId = collectionId;
        TargetMediaId = null;

        onTagsApplied = appliedCallback;
        await RunOnUiThreadAsync(() =>
        {
            IsCollectionMode = true;
            collectionName = fallbackCollectionName ?? string.Empty;
            Title = $"DualView - Automatic Tagging ({fallbackCollectionName ?? $"Collection {collectionId}"})";
            IsLoading = true;
            StatusMessage = "Loading collection images and existing tags...";
        });

        try
        {
            await LoadSettingsAsync();

            var collection = await databaseService.GetCollectionAsync(collectionId);
            var mediaFiles = await databaseService.GetCollectionContents(collectionId);
            var mediaTags = await databaseService.GetCollectionMediaAppliedTagsAsync(collectionId);
            ICollectionBrowse? browse = serviceProvider != null
                ? new CollectionBrowse(collectionId, databaseService, serviceProvider)
                : null;

            // Construct lightweight item ViewModels off the UI thread; thumbnail viewers are created lazily per page
            var preparedItems = new List<AutoTaggingItemViewModel>(mediaFiles.Count);
            foreach (var media in mediaFiles)
            {
                var existing = mediaTags.TryGetValue(media.Id, out var tags) ? tags : [];
                preparedItems.Add(CreateItemViewModel(media, existing, browse));
            }

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                {
                    foreach (var item in preparedItems)
                        item.Dispose();
                    return;
                }

                if (collection != null)
                {
                    collectionName = collection.Name;
                    Title = $"DualView - Automatic Tagging ({collection.Name})";
                }
                else
                {
                    collectionName = fallbackCollectionName ?? string.Empty;
                }

                ClearItems();
                foreach (var item in preparedItems)
                {
                    allItems.Add(item);
                    itemsByMediaId[item.MediaId] = item;
                }

                RebuildFilteredItems(true);
                StatusMessage = allItems.Count == 0
                    ? "This collection has no images."
                    : $"Loaded {allItems.Count} item(s).";
                UpdateSummaryProperties();
            });
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to initialize automatic tagging for collection {CollectionId}", collectionId);
            windowService?.ShowErrorWindow("Failed to load collection for automatic tagging", e);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsLoading = false);
        }
    }

    public async Task InitializeForMediaAsync(long mediaId, Action? appliedCallback = null)
    {
        if (databaseService == null)
            return;

        // These need to be set before the first await so that window recovery can read them when the window is shown
        TargetCollectionId = null;
        TargetMediaId = mediaId;

        onTagsApplied = appliedCallback;
        await RunOnUiThreadAsync(() =>
        {
            IsCollectionMode = false;
            Title = "DualView - Automatic Tagging";
            IsLoading = true;
            StatusMessage = "Loading image and existing tags...";
        });

        try
        {
            await LoadSettingsAsync();

            var media = await databaseService.GetMediaFileAsync(mediaId);
            if (media == null)
            {
                await RunOnUiThreadAsync(() =>
                {
                    StatusMessage = "Media file was not found.";
                });
                return;
            }

            var existing = await databaseService.GetMediaAppliedTagsAsync(mediaId);
            var resolvedCollectionName = await ResolveMediaCollectionNameAsync(mediaId);
            var item = CreateItemViewModel(media, existing, null);

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                {
                    item.Dispose();
                    return;
                }

                collectionName = resolvedCollectionName;
                Title = $"DualView - Automatic Tagging ({media.OriginalFileName})";
                ClearItems();
                allItems.Add(item);
                itemsByMediaId[item.MediaId] = item;
                RebuildFilteredItems(true);
                StatusMessage = "Ready to tag image.";
                UpdateSummaryProperties();
            });
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to initialize automatic tagging for media {MediaId}", mediaId);
            windowService?.ShowErrorWindow("Failed to load image for automatic tagging", e);
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsLoading = false);
        }
    }

    public void GoToFirstPage() => CurrentPage = 1;
    public void GoToPreviousPage() => CurrentPage = CurrentPage - 1;
    public void GoToNextPage() => CurrentPage = CurrentPage + 1;
    public void GoToLastPage() => CurrentPage = TotalPages;

    public void TagNextUntagged()
    {
        if (!EnsureConfigured())
            return;

        var nextItem = allItems.FirstOrDefault(item =>
            item.IsSupportedImage && item.IsUntagged && !item.IsQueuedOrRunning);
        if (nextItem == null)
        {
            StatusMessage = "No untagged images remaining.";
            return;
        }

        EnqueueItems([nextItem], prioritize: true);

        // Jump to the page containing the image being tagged so the user can review it immediately
        if (IsCollectionMode)
        {
            var filteredIndex = filteredItems.IndexOf(nextItem);
            if (filteredIndex >= 0)
                CurrentPage = filteredIndex / PageSize + 1;
        }
    }

    public void TagAllMissing()
    {
        if (!EnsureConfigured())
            return;

        var missingItems = allItems
            .Where(item => item.IsSupportedImage && item.IsUntagged && !item.IsQueuedOrRunning)
            .ToList();

        if (missingItems.Count == 0)
        {
            StatusMessage = "No untagged images remaining.";
            return;
        }

        EnqueueItems(missingItems);
    }

    public void TagAll()
    {
        if (!EnsureConfigured())
            return;

        var itemsToTag = allItems
            .Where(item => item.IsSupportedImage && !item.IsQueuedOrRunning)
            .ToList();

        if (itemsToTag.Count == 0)
        {
            StatusMessage = "No supported images available to tag.";
            return;
        }

        EnqueueItems(itemsToTag);
    }

    public void StopTagging()
    {
        CancellationTokenSource? ctsToCancel;
        List<AutoTaggingItemViewModel> cancelledQueued;

        lock (queueLock)
        {
            ctsToCancel = taggingCts;
            taggingCts = null;
            cancelledQueued = jobQueue.ToList();
            jobQueue.Clear();
            queuedJobCount = 0;
        }

        try
        {
            ctsToCancel?.Cancel();
            ctsToCancel?.Dispose();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }

        foreach (var item in cancelledQueued)
        {
            if (item.State == AutoTagItemState.Queued)
            {
                item.State = AutoTagItemState.Idle;
                item.StatusText = "Stopped";
            }
        }

        StatusMessage = "Tagging stopped.";
        NotifyTaggingProgressChanged();
    }

    public void ApplyPendingTags()
    {
        _ = ApplyPendingTagsAsync();
    }

    public Task ApplyPendingTagsAsync()
    {
        var itemsWithPending = allItems.Where(item => item.PendingTags.Count > 0).ToList();
        return ApplyPendingTagsForItemsAsync(itemsWithPending, false);
    }

    public void ApplyCurrentPagePendingTags()
    {
        _ = ApplyCurrentPagePendingTagsAsync();
    }

    public Task ApplyCurrentPagePendingTagsAsync()
    {
        var itemsWithPending = VisibleItems.Where(item => item.PendingTags.Count > 0).ToList();
        return ApplyPendingTagsForItemsAsync(itemsWithPending, true);
    }

    public void ClearAllPendingTags()
    {
        foreach (var item in allItems)
            item.ClearPendingTagsWithoutNotification();

        StatusMessage = "Cleared all pending tags.";
        if (FilterMode != AutoTagFilterMode.All)
            RebuildFilteredItems(false);

        UpdateSummaryProperties();
    }

    /// <summary>
    ///   Re-checks all active unparseable tag warnings against the server's tag parser. Any tag that can now
    ///   be parsed (for example because the user created it or added an alias) is automatically added as a
    ///   pending tag on the corresponding image(s) and its warning is cleared.
    /// </summary>
    public async Task ReevaluateUnparseableWarningsAsync()
    {
        if (databaseService == null || disposed)
            return;

        try
        {
            await warningReevaluationLock.WaitAsync();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            List<string> rawTagsToCheck = [];
            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                var distinctTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mediaTags in warningRawTagsByMedia.Values)
                {
                    foreach (var rawTag in mediaTags)
                        distinctTags.Add(rawTag);
                }

                rawTagsToCheck = distinctTags.ToList();
            });

            if (rawTagsToCheck.Count == 0 || disposed)
                return;

            var resolvedByRawTag = await ParseRawTagsInBatchesAsync(rawTagsToCheck);
            if (resolvedByRawTag.Count == 0 || disposed)
                return;

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                var resolvedByMedia = new Dictionary<long, List<AppliedTagDTO>>();
                var resolvedRawTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var matchedWarningCount = 0;

                for (var i = 0; i < Warnings.Count; ++i)
                {
                    var warning = Warnings[i];
                    if (!warning.HasRawTag ||
                        !warningRawTagsByMedia.TryGetValue(warning.MediaId, out var trackedForMedia) ||
                        !trackedForMedia.Contains(warning.RawTag) ||
                        !resolvedByRawTag.TryGetValue(warning.RawTag, out var parsedTag))
                    {
                        continue;
                    }

                    ++matchedWarningCount;
                    resolvedRawTags.Add(warning.RawTag);

                    if (!resolvedByMedia.TryGetValue(warning.MediaId, out var tagsForMedia))
                    {
                        tagsForMedia = new List<AppliedTagDTO>();
                        resolvedByMedia[warning.MediaId] = tagsForMedia;
                    }

                    tagsForMedia.Add(parsedTag);
                }

                if (matchedWarningCount == 0)
                    return;

                var addedTagCount = 0;
                foreach (var pair in resolvedByMedia)
                {
                    var mediaId = pair.Key;
                    if (warningRawTagsByMedia.TryGetValue(mediaId, out var trackedTags))
                    {
                        trackedTags.ExceptWith(resolvedRawTags);
                        if (trackedTags.Count == 0)
                            warningRawTagsByMedia.Remove(mediaId);
                    }

                    if (itemsByMediaId.TryGetValue(mediaId, out var item))
                    {
                        addedTagCount += item.AppendPendingTags(pair.Value, isManual: false, notifyParent: false);
                        item.RemoveUnparseableTags(resolvedRawTags);
                    }
                }

                var removedWarnings = Warnings.RemoveAll(warning =>
                    warning.HasRawTag && resolvedRawTags.Contains(warning.RawTag));

                OnPropertyChanged(nameof(HasWarnings));
                OnPropertyChanged(nameof(WarningsButtonText));

                if (FilterMode == AutoTagFilterMode.HasNewTags)
                    RebuildFilteredItems(false);

                StatusMessage = addedTagCount > 0
                    ? $"Detected {resolvedByRawTag.Count} newly created tag(s) and added {addedTagCount} pending tag(s) across {resolvedByMedia.Count} image(s)."
                    : $"Cleared {removedWarnings} resolved tag warning(s).";

                UpdateSummaryProperties();
            });
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Failed to re-evaluate unparseable tag warnings after tag update");
        }
        finally
        {
            try
            {
                warningReevaluationLock.Release();
            }
            catch (ObjectDisposedException)
            {
                // Window was disposed while re-evaluating
            }
        }
    }

    public static string FormatWindowPrompt(string? windowPromptTemplate, string targetCollectionName,
        IReadOnlyCollection<string>? existingTags)
    {
        if (string.IsNullOrWhiteSpace(windowPromptTemplate))
            return string.Empty;

        var firstTags = existingTags == null
            ? []
            : existingTags
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(MaxExistingTagsInPrompt)
                .ToList();

        var tagsText = firstTags.Count > 0
            ? string.Join(", ", firstTags)
            : NoKnownTagsText;

        var safeCollectionName = targetCollectionName ?? string.Empty;

        return PromptPlaceholderRegex().Replace(windowPromptTemplate, match =>
            match.Groups[1].Value == "0" ? safeCollectionName : tagsText);
    }

    public static string BuildCombinedPrompt(string defaultSettingsPrompt, string? windowPromptTemplate,
        string targetCollectionName, IReadOnlyCollection<string>? existingTags)
    {
        var basePrompt = string.IsNullOrWhiteSpace(defaultSettingsPrompt)
            ? DualViewSettings.DefaultAIRunManagerImageTaggingPrompt
            : defaultSettingsPrompt.Trim();

        var formattedAddition = FormatWindowPrompt(windowPromptTemplate, targetCollectionName, existingTags).Trim();
        if (string.IsNullOrWhiteSpace(formattedAddition))
            return basePrompt;

        return $"{basePrompt}\n{formattedAddition}";
    }

    public void TogglePromptPanel()
    {
        IsPromptPanelOpen = !IsPromptPanelOpen;
    }

    public void ResetWindowPromptToDefault()
    {
        WindowPromptTemplate = DefaultWindowPromptTemplate;
    }

    public void ToggleWarningsPanel()
    {
        IsWarningsPanelOpen = !IsWarningsPanelOpen;
    }

    public void ClearWarnings()
    {
        warningRawTagsByMedia.Clear();
        Warnings.Clear();
        foreach (var item in allItems)
            item.ClearUnparseableTags();

        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsButtonText));
    }

    public void OpenSettings()
    {
        var settingsVm = windowService?.ShowSingletonWindow<SettingsWindowViewModel>();
        settingsVm?.SelectMisc();
    }

    public void OpenTagManager()
    {
        windowService?.ShowSingletonWindow<TagManagerWindowViewModel>();
    }

    public void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        if (signalRService != null)
        {
            signalRService.OnAppSettingsUpdated -= TriggerReloadSettings;
            signalRService.OnTagsUpdated -= TriggerReevaluateUnparseableWarnings;
            signalRService.OnTagUpdated -= TriggerReevaluateUnparseableWarningsForTag;
            signalRService.OnTagModifiersUpdated -= TriggerReevaluateUnparseableWarnings;
        }

        StopTagging();
        ClearItems();
        activeJobsSemaphore.Dispose();
        warningReevaluationLock.Dispose();
    }

    private async Task ApplyPendingTagsForItemsAsync(List<AutoTaggingItemViewModel> itemsWithPending,
        bool currentPageOnly)
    {
        if (databaseService == null || IsApplying || itemsWithPending.Count == 0)
            return;

        await RunOnUiThreadAsync(() =>
        {
            IsApplying = true;
            StatusMessage = currentPageOnly
                ? $"Applying current page tags to {itemsWithPending.Count} image(s)..."
                : $"Applying tags to {itemsWithPending.Count} image(s)...";
        });

        var totalTagsApplied = 0;
        var updatedImages = 0;
        var appliedMediaIds = new HashSet<long>();

        try
        {
            foreach (var item in itemsWithPending)
            {
                var tagsToAdd = item.PendingTags.Select(t => t.Tag).ToList();
                if (tagsToAdd.Count == 0)
                    continue;

                await databaseService.AddParsedAppliedTagsToMediaAsync([item.MediaId], tagsToAdd);
                totalTagsApplied += tagsToAdd.Count;
                ++updatedImages;

                await RunOnUiThreadAsync(() =>
                {
                    if (disposed)
                        return;

                    item.PromotePendingTagsToExisting(notifyParent: false);
                    item.ClearUnparseableTags();
                    item.ErrorText = null;
                    item.StatusText = "Applied";
                    warningRawTagsByMedia.Remove(item.MediaId);
                    appliedMediaIds.Add(item.MediaId);
                });
            }

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                RemoveWarningsForMediaIds(appliedMediaIds);

                StatusMessage = currentPageOnly
                    ? $"Applied {totalTagsApplied} tag(s) to {updatedImages} image(s) on page {CurrentPage}."
                    : $"Applied {totalTagsApplied} tag(s) to {updatedImages} image(s).";

                // Only rebuild the visible page when the active filter depends on tag counts / pending tags
                if (FilterMode != AutoTagFilterMode.All)
                    RebuildFilteredItems(false);

                UpdateSummaryProperties();
            });

            onTagsApplied?.Invoke();
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to apply pending automatic tags");
            windowService?.ShowErrorWindow("Failed to apply tags", e);
            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                RemoveWarningsForMediaIds(appliedMediaIds);

                StatusMessage = updatedImages > 0
                    ? $"Applied tags to {updatedImages} image(s), then encountered an error."
                    : "Failed to apply tags.";

                if (FilterMode != AutoTagFilterMode.All)
                    RebuildFilteredItems(false);

                UpdateSummaryProperties();
            });
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsApplying = false);
        }
    }

    private AutoTaggingItemViewModel CreateItemViewModel(MediaFileDTO media, IEnumerable<AppliedTagDTO> existingTags,
        ICollectionBrowse? collectionBrowse)
    {
        Func<MediaViewerViewModel> viewerFactory = () => CreateMediaViewer(media, collectionBrowse);
        return new AutoTaggingItemViewModel(media, existingTags, viewerFactory, databaseService,
            RequestSingleItemTag, OnItemPendingTagsChanged, DismissWarningsForItem);
    }

    private MediaViewerViewModel CreateMediaViewer(MediaFileDTO media, ICollectionBrowse? collectionBrowse)
    {
        if (Application.Current != null && logger != null && windowService != null && serviceProvider != null)
        {
            return new MediaViewerViewModel(logger, windowService)
            {
                Name = media.OriginalFileName,
                MediaToShow = new ServerMediaSource(new ConfiguredMediaInfo(media), serviceProvider),
                MediaOpenResources = new ShowMediaInSeparateWindow(windowService, collectionBrowse),
                ShowingThumbnail = true,
                ShowName = false,
                AllowSelection = false,
                AllowSelectionOnClick = false,
            };
        }

        return new MediaViewerViewModel
        {
            Name = media.OriginalFileName,
            ShowingThumbnail = true,
            ShowName = false,
            AllowSelection = false,
            AllowSelectionOnClick = false,
        };
    }

    private async Task<Dictionary<string, AppliedTagDTO>> ParseRawTagsInBatchesAsync(List<string> rawTagsToCheck)
    {
        var resolvedByRawTag = new Dictionary<string, AppliedTagDTO>(StringComparer.OrdinalIgnoreCase);
        if (databaseService == null || rawTagsToCheck.Count == 0)
            return resolvedByRawTag;

        for (var offset = 0; offset < rawTagsToCheck.Count; offset += ParseBatchChunkSize)
        {
            if (disposed)
                return resolvedByRawTag;

            var count = Math.Min(ParseBatchChunkSize, rawTagsToCheck.Count - offset);
            var chunk = offset == 0 && count == rawTagsToCheck.Count
                ? rawTagsToCheck
                : rawTagsToCheck.GetRange(offset, count);

            Dictionary<string, AppliedTagDTO>? batchResult = null;
            try
            {
                batchResult = await databaseService.ParseTagsBatchAsync(chunk, tryUnderscoreAsSpace: true);
            }
            catch (Exception e)
            {
                logger?.LogDebug(e, "Batch tag parse failed; falling back to single-tag parsing");
            }

            if (batchResult != null)
            {
                foreach (var pair in batchResult)
                    resolvedByRawTag[pair.Key] = pair.Value;
                continue;
            }

            // Fallback for mocks or older endpoints that do not implement ParseTagsBatchAsync
            foreach (var rawTag in chunk)
            {
                if (disposed)
                    return resolvedByRawTag;

                var parsed = await TryParseTagAsync(rawTag);
                if (parsed == null && rawTag.Contains('_'))
                    parsed = await TryParseTagAsync(rawTag.Replace('_', ' '));

                if (parsed != null)
                    resolvedByRawTag[rawTag] = parsed;
            }
        }

        return resolvedByRawTag;
    }

    private async Task<AppliedTagDTO?> TryParseTagAsync(string tagText)
    {
        if (databaseService == null)
            return null;

        try
        {
            return await databaseService.ParseTagAsync(tagText);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void RequestSingleItemTag(AutoTaggingItemViewModel item)
    {
        if (!EnsureConfigured())
            return;

        if (!item.IsSupportedImage || item.IsQueuedOrRunning || IsApplying)
            return;

        EnqueueItems([item], prioritize: true);
    }

    private bool EnsureConfigured()
    {
        if (IsConfigured)
            return true;

        StatusMessage = "Configure AIRunManager URL and API key in Settings first.";
        windowService?.ShowNoticeWindow(
            "Please configure the AIRunManager URL and API key in Settings (Misc. tab) before using automatic tagging.",
            "AIRunManager Not Configured");
        return false;
    }

    private void EnqueueItems(IReadOnlyList<AutoTaggingItemViewModel> items, bool prioritize = false)
    {
        if (backendAPI == null || items.Count == 0)
            return;

        CancellationTokenSource cts;
        bool shouldStartPump;

        lock (queueLock)
        {
            if (taggingCts == null || taggingCts.IsCancellationRequested)
                taggingCts = new CancellationTokenSource();

            cts = taggingCts;

            if (prioritize)
            {
                for (var i = items.Count - 1; i >= 0; --i)
                {
                    var item = items[i];
                    if (!item.IsSupportedImage || item.IsQueuedOrRunning)
                        continue;

                    item.State = AutoTagItemState.Queued;
                    item.StatusText = "Queued (priority)...";
                    item.ErrorText = null;
                    jobQueue.AddFirst(item);
                    ++queuedJobCount;
                }
            }
            else
            {
                foreach (var item in items)
                {
                    if (!item.IsSupportedImage || item.IsQueuedOrRunning)
                        continue;

                    item.State = AutoTagItemState.Queued;
                    item.StatusText = "Queued...";
                    item.ErrorText = null;
                    jobQueue.AddLast(item);
                    ++queuedJobCount;
                }
            }

            shouldStartPump = !isProcessingQueue && jobQueue.Count > 0;
            if (shouldStartPump)
                isProcessingQueue = true;
        }

        NotifyTaggingProgressChanged();

        if (shouldStartPump)
            _ = ProcessQueueLoopAsync(cts);
    }

    private async Task ProcessQueueLoopAsync(CancellationTokenSource cts)
    {
        try
        {
            while (!disposed)
            {
                lock (queueLock)
                {
                    if (jobQueue.Count == 0 || cts.IsCancellationRequested)
                    {
                        isProcessingQueue = false;
                        return;
                    }
                }

                try
                {
                    await activeJobsSemaphore.WaitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    lock (queueLock)
                    {
                        isProcessingQueue = false;
                    }

                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                AutoTaggingItemViewModel? nextItem = null;
                lock (queueLock)
                {
                    if (!cts.IsCancellationRequested && jobQueue.First != null)
                    {
                        nextItem = jobQueue.First.Value;
                        jobQueue.RemoveFirst();
                        --queuedJobCount;
                        ++activeJobCount;
                    }
                    else
                    {
                        isProcessingQueue = false;
                    }
                }

                if (nextItem == null)
                {
                    ReleaseSemaphoreSafely();
                    return;
                }

                NotifyTaggingProgressChanged();
                _ = RunSingleJobAsync(nextItem, cts.Token);
            }
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Unexpected error in automatic tagging queue loop");
            lock (queueLock)
            {
                isProcessingQueue = false;
            }

            NotifyTaggingProgressChanged();
        }
    }

    private async Task RunSingleJobAsync(AutoTaggingItemViewModel item, CancellationToken cancellationToken)
    {
        try
        {
            List<string> existingTags = [];
            string fullPrompt = string.Empty;

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                item.State = AutoTagItemState.Submitting;
                item.StatusText = "Submitting...";
                item.ErrorText = null;
                existingTags = item.GetAllCurrentTagTexts();
                fullPrompt = BuildCombinedPrompt(defaultPromptFromSettings, WindowPromptTemplate, collectionName,
                    existingTags);
            });

            var request = new AutoTagSubmitRequest
            {
                MediaId = item.MediaId,
                CustomPrompt = fullPrompt,
                ExistingTags = null,
            };

            var submission = await backendAPI!.SubmitAutoTagJobAsync(request, cancellationToken);

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                item.State = AutoTagItemState.Running;
                item.StatusText = $"Waiting ({submission.Status})...";
            });

            while (!cancellationToken.IsCancellationRequested && !disposed)
            {
                await Task.Delay(PollInterval, cancellationToken);

                var status = await backendAPI.GetAutoTagJobStatusAsync(submission.JobId, cancellationToken);

                if (status.IsFailed)
                {
                    var errorMessage = status.ErrorMessage ?? "Tagging job failed";
                    await RunOnUiThreadAsync(() =>
                    {
                        if (disposed)
                            return;

                        item.State = AutoTagItemState.Failed;
                        item.StatusText = "Failed";
                        item.ErrorText = errorMessage;
                        AddWarning(item.MediaId, item.FileName, string.Empty,
                            $"Failed to tag {item.FileName}: {errorMessage}");
                    });
                    return;
                }

                if (status.IsCompleted)
                {
                    await RunOnUiThreadAsync(() =>
                    {
                        if (disposed)
                            return;

                        var addedCount = item.AppendPendingTags(status.ParsedTags, isManual: false,
                            notifyParent: false);
                        item.SetUnparseableTags(status.UnparseableTags);

                        if (status.UnparseableTags.Count > 0)
                            AddWarningsBatch(item.MediaId, item.FileName, status.UnparseableTags);

                        if (status.ParsedTags.Count == 0 && status.UnparseableTags.Count == 0)
                        {
                            AddWarning(item.MediaId, item.FileName, string.Empty,
                                $"AI model returned no tags for {item.FileName}");
                        }

                        item.State = AutoTagItemState.Completed;
                        item.StatusText = addedCount > 0
                            ? $"Done (+{addedCount} new)"
                            : "Done (no new tags)";
                        UpdateSummaryProperties();
                    });
                    return;
                }

                await RunOnUiThreadAsync(() =>
                {
                    if (disposed)
                        return;

                    item.StatusText = $"Waiting ({status.Status})...";
                });
            }
        }
        catch (OperationCanceledException)
        {
            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                item.State = AutoTagItemState.Idle;
                item.StatusText = "Stopped";
            });
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Automatic tagging failed for media {MediaId}", item.MediaId);
            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                item.State = AutoTagItemState.Failed;
                item.StatusText = "Failed";
                item.ErrorText = e.Message;
                AddWarning(item.MediaId, item.FileName, string.Empty,
                    $"Error tagging {item.FileName}: {e.Message}");
            });
        }
        finally
        {
            lock (queueLock)
            {
                if (activeJobCount > 0)
                    --activeJobCount;
            }

            ReleaseSemaphoreSafely();
            NotifyTaggingProgressChanged();
        }
    }

    private void ReleaseSemaphoreSafely()
    {
        try
        {
            activeJobsSemaphore.Release();
        }
        catch (ObjectDisposedException)
        {
            // Window was disposed while jobs were unwinding
        }
    }

    private void AddWarningsBatch(long mediaId, string mediaName, IReadOnlyList<string> rawTags)
    {
        if (rawTags.Count == 0)
            return;

        if (!warningRawTagsByMedia.TryGetValue(mediaId, out var trackedForMedia))
        {
            trackedForMedia = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            warningRawTagsByMedia[mediaId] = trackedForMedia;
        }

        var newWarnings = new List<AutoTagWarningViewModel>(rawTags.Count);
        for (var i = 0; i < rawTags.Count; ++i)
        {
            var rawTag = rawTags[i];
            if (string.IsNullOrEmpty(rawTag) || !trackedForMedia.Add(rawTag))
                continue;

            newWarnings.Add(new AutoTagWarningViewModel(mediaId, mediaName, rawTag, null,
                OpenTagManagerForWarning, DismissWarning, DismissWarningInAll));
        }

        if (newWarnings.Count == 0)
        {
            if (trackedForMedia.Count == 0)
                warningRawTagsByMedia.Remove(mediaId);
            return;
        }

        var hadNoWarnings = Warnings.Count == 0;
        Warnings.AddRange(newWarnings);
        if (hadNoWarnings)
            IsWarningsPanelOpen = true;

        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsButtonText));
    }

    private void AddWarning(long mediaId, string mediaName, string rawTag, string? customMessage)
    {
        if (!string.IsNullOrEmpty(rawTag))
        {
            if (!warningRawTagsByMedia.TryGetValue(mediaId, out var trackedForMedia))
            {
                trackedForMedia = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                warningRawTagsByMedia[mediaId] = trackedForMedia;
            }

            if (!trackedForMedia.Add(rawTag))
                return;
        }

        var hadNoWarnings = Warnings.Count == 0;
        Warnings.Add(new AutoTagWarningViewModel(mediaId, mediaName, rawTag, customMessage,
            OpenTagManagerForWarning, DismissWarning, DismissWarningInAll));
        if (hadNoWarnings)
            IsWarningsPanelOpen = true;

        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningsButtonText));
    }

    private void OpenTagManagerForWarning(AutoTagWarningViewModel warning)
    {
        var manager = windowService?.ShowSingletonWindow<TagManagerWindowViewModel>();
        if (manager != null && warning.HasRawTag)
            manager.BeginNewTag(warning.RawTag);
    }

    private void DismissWarning(AutoTagWarningViewModel warning)
    {
        if (Warnings.Remove(warning))
        {
            if (warning.HasRawTag)
            {
                if (warningRawTagsByMedia.TryGetValue(warning.MediaId, out var trackedForMedia))
                {
                    trackedForMedia.Remove(warning.RawTag);
                    if (trackedForMedia.Count == 0)
                        warningRawTagsByMedia.Remove(warning.MediaId);
                }

                if (itemsByMediaId.TryGetValue(warning.MediaId, out var item))
                    item.RemoveUnparseableTag(warning.RawTag);
            }

            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }
    }

    private void DismissWarningInAll(AutoTagWarningViewModel warning)
    {
        if (!warning.HasRawTag)
        {
            DismissWarning(warning);
            return;
        }

        var targetTag = warning.RawTag;
        var emptyMediaIds = new List<long>();

        foreach (var pair in warningRawTagsByMedia)
        {
            if (!pair.Value.Remove(targetTag))
                continue;

            if (pair.Value.Count == 0)
                emptyMediaIds.Add(pair.Key);

            if (itemsByMediaId.TryGetValue(pair.Key, out var item))
                item.RemoveUnparseableTag(targetTag);
        }

        for (var i = 0; i < emptyMediaIds.Count; ++i)
            warningRawTagsByMedia.Remove(emptyMediaIds[i]);

        var removed = Warnings.RemoveAll(item =>
            item.HasRawTag && string.Equals(item.RawTag, targetTag, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
        {
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }
    }

    private void DismissWarningsForItem(AutoTaggingItemViewModel item)
    {
        item.ClearUnparseableTags();

        if (!warningRawTagsByMedia.Remove(item.MediaId))
            return;

        var removed = Warnings.RemoveAll(warning => warning.MediaId == item.MediaId && warning.HasRawTag);
        if (removed > 0)
        {
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }
    }

    private void RemoveWarningsForMediaIds(HashSet<long> mediaIds)
    {
        if (mediaIds.Count == 0 || Warnings.Count == 0)
            return;

        var removed = Warnings.RemoveAll(warning => mediaIds.Contains(warning.MediaId));
        if (removed > 0)
        {
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }
    }

    private void TriggerReloadSettings()
    {
        _ = LoadSettingsAsync();
    }

    private void TriggerReevaluateUnparseableWarnings()
    {
        ScheduleReevaluateUnparseableWarnings();
    }

    private void TriggerReevaluateUnparseableWarningsForTag(long tagId)
    {
        ScheduleReevaluateUnparseableWarnings();
    }

    private void ScheduleReevaluateUnparseableWarnings()
    {
        lock (reevaluationStateLock)
        {
            if (disposed)
                return;

            if (reevaluationScheduledOrRunning)
            {
                reevaluationRerunNeeded = true;
                return;
            }

            reevaluationScheduledOrRunning = true;
        }

        _ = RunScheduledReevaluationLoopAsync();
    }

    private async Task RunScheduledReevaluationLoopAsync()
    {
        try
        {
            while (!disposed)
            {
                var delay = ReevaluationDebounceDelay;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay);

                lock (reevaluationStateLock)
                {
                    reevaluationRerunNeeded = false;
                }

                if (disposed)
                    return;

                await ReevaluateUnparseableWarningsAsync();

                lock (reevaluationStateLock)
                {
                    if (!reevaluationRerunNeeded || disposed)
                    {
                        reevaluationScheduledOrRunning = false;
                        return;
                    }
                }
            }
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Scheduled warning re-evaluation loop failed");
        }
        finally
        {
            lock (reevaluationStateLock)
            {
                reevaluationScheduledOrRunning = false;
            }
        }
    }

    private async Task LoadSettingsAsync()
    {
        if (databaseService == null || disposed)
            return;

        try
        {
            var settings = await databaseService.GetAppSettingsAsync();
            var configured = !string.IsNullOrWhiteSpace(settings.AIRunManagerUrl) &&
                             !string.IsNullOrWhiteSpace(settings.AIRunManagerAccessKey);
            var effectivePrompt = !string.IsNullOrWhiteSpace(settings.AIRunManagerImageTaggingPrompt)
                ? settings.AIRunManagerImageTaggingPrompt
                : DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                IsConfigured = configured;
                defaultPromptFromSettings = effectivePrompt;
            });
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Failed to load settings for automatic tagging");
        }
    }

    private void OnItemPendingTagsChanged()
    {
        UpdateSummaryProperties();
    }

    private void NotifyTaggingProgressChanged()
    {
        _ = RunOnUiThreadAsync(() =>
        {
            if (disposed)
                return;

            OnPropertyChanged(nameof(IsTaggingActive));
            UpdateSummaryProperties();
        });
    }

    private void UpdateSummaryProperties()
    {
        int active;
        int queued;
        lock (queueLock)
        {
            active = activeJobCount;
            queued = queuedJobCount;
        }

        var supportedCount = 0;
        var untaggedCount = 0;
        var pendingTags = 0;
        var pendingImages = 0;
        var missingCandidate = false;
        var anyCandidate = false;

        for (var i = 0; i < allItems.Count; ++i)
        {
            var item = allItems[i];
            var itemPending = item.PendingTags.Count;
            if (itemPending > 0)
            {
                pendingTags += itemPending;
                ++pendingImages;
            }

            if (item.IsSupportedImage)
            {
                ++supportedCount;
                var untagged = item.IsUntagged;
                if (untagged)
                    ++untaggedCount;

                if (!item.IsQueuedOrRunning)
                {
                    anyCandidate = true;
                    if (untagged)
                        missingCandidate = true;
                }
            }
        }

        var pagePendingTags = 0;
        for (var i = 0; i < VisibleItems.Count; ++i)
            pagePendingTags += VisibleItems[i].PendingTags.Count;

        hasTagMissingCandidate = missingCandidate;
        hasTagAllCandidate = anyCandidate;

        var parts = new List<string>(3)
        {
            $"{untaggedCount} / {supportedCount} untagged",
        };

        if (active > 0 || queued > 0)
            parts.Add($"{active} active, {queued} queued");

        if (pendingTags > 0)
            parts.Add($"{pendingTags} pending tag(s)");

        SummaryText = string.Join(" | ", parts);
        PendingSummaryText = pendingTags == 0
            ? "No pending tag changes."
            : $"Pending changes: {pendingTags} new tag(s) across {pendingImages} image(s)";

        SetProperty(ref totalItemCount, allItems.Count, nameof(TotalItemCount));
        SetProperty(ref totalPendingTagCount, pendingTags, nameof(TotalPendingTagCount));
        SetProperty(ref currentPagePendingTagCount, pagePendingTags, nameof(CurrentPagePendingTagCount));
        SetProperty(ref imagesWithPendingTagsCount, pendingImages, nameof(ImagesWithPendingTagsCount));
        SetProperty(ref untaggedSupportedImageCount, untaggedCount, nameof(UntaggedSupportedImageCount));
        NotifyActionAvailabilityChanged();
    }

    private void NotifyActionAvailabilityChanged()
    {
        var readyForTagging = IsConfigured && !IsLoading && !IsApplying;
        var readyForMutations = !IsLoading && !IsApplying;

        SetProperty(ref canTagMissing, readyForTagging && hasTagMissingCandidate, nameof(CanTagMissing));
        SetProperty(ref canTagAll, readyForTagging && hasTagAllCandidate, nameof(CanTagAll));
        SetProperty(ref canApply, readyForMutations && totalPendingTagCount > 0, nameof(CanApply));
        SetProperty(ref canApplyCurrentPage, readyForMutations && currentPagePendingTagCount > 0,
            nameof(CanApplyCurrentPage));
        SetProperty(ref canClearPending, readyForMutations && totalPendingTagCount > 0, nameof(CanClearPending));
        OnPropertyChanged(nameof(IsTaggingActive));
    }

    private void NotifyPaginationPropertiesChanged()
    {
        OnPropertyChanged(nameof(CanNavigateBackwards));
        OnPropertyChanged(nameof(CanNavigateForwards));
        OnPropertyChanged(nameof(PageInfoText));
    }

    private void RebuildFilteredItems(bool resetPage)
    {
        filteredItems.Clear();
        foreach (var item in allItems)
        {
            var include = FilterMode switch
            {
                AutoTagFilterMode.Untagged => item.IsUntagged,
                AutoTagFilterMode.HasNewTags => item.HasPendingTags,
                _ => true,
            };

            if (include)
                filteredItems.Add(item);
        }

        var nextTotalPages = Math.Max(1, (int)Math.Ceiling((double)filteredItems.Count / PageSize));
        TotalPages = nextTotalPages;

        var nextPage = resetPage ? 1 : Math.Clamp(currentPage, 1, nextTotalPages);
        if (nextPage != currentPage)
        {
            currentPage = nextPage;
            OnPropertyChanged(nameof(CurrentPage));
        }

        UpdateCurrentPageItems();
        if (resetPage)
            ScrollToTopRequested?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateCurrentPageItems()
    {
        var startIndex = (currentPage - 1) * PageSize;
        var count = Math.Clamp(filteredItems.Count - startIndex, 0, PageSize);
        var nextPageItems = new List<AutoTaggingItemViewModel>(count);
        for (var i = 0; i < count; ++i)
            nextPageItems.Add(filteredItems[startIndex + i]);

        var nextPageSet = new HashSet<AutoTaggingItemViewModel>(nextPageItems);
        foreach (var oldItem in VisibleItems)
        {
            if (!nextPageSet.Contains(oldItem))
                oldItem.DeactivateViewer();
        }

        foreach (var item in nextPageItems)
            item.ActivateViewer();

        VisibleItems.ReplaceAll(nextPageItems);

        var pagePendingTags = 0;
        for (var i = 0; i < nextPageItems.Count; ++i)
            pagePendingTags += nextPageItems[i].PendingTags.Count;

        NotifyPaginationPropertiesChanged();
        SetProperty(ref currentPagePendingTagCount, pagePendingTags, nameof(CurrentPagePendingTagCount));
        SetProperty(ref canApplyCurrentPage, !IsLoading && !IsApplying && pagePendingTags > 0,
            nameof(CanApplyCurrentPage));
    }

    private void ClearItems()
    {
        foreach (var item in VisibleItems)
            item.DeactivateViewer();

        VisibleItems.Clear();
        filteredItems.Clear();
        itemsByMediaId.Clear();
        warningRawTagsByMedia.Clear();
        if (Warnings.Count > 0)
        {
            Warnings.Clear();
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }

        foreach (var item in allItems)
            item.Dispose();

        allItems.Clear();
        currentPage = 1;
        totalPages = 1;
        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(TotalPages));
        NotifyPaginationPropertiesChanged();
        UpdateSummaryProperties();
    }

    private async Task<string> ResolveMediaCollectionNameAsync(long mediaId)
    {
        if (databaseService == null)
            return string.Empty;

        try
        {
            var collectionIds = await databaseService.GetMediaCollectionsAsync(mediaId);
            if (collectionIds is { Count: > 0 })
            {
                var collection = await databaseService.GetCollectionAsync(collectionIds[0]);
                if (collection != null)
                    return collection.Name;
            }
        }
        catch (Exception e)
        {
            logger?.LogDebug(e, "Could not resolve collection name for media {MediaId}", mediaId);
        }

        return string.Empty;
    }

    [GeneratedRegex(@"\{([01])\}")]
    private static partial Regex PromptPlaceholderRegex();

    private Task RunOnUiThreadAsync(Action action)
    {
        if (Application.Current == null)
        {
            lock (headlessUiLock)
                action();
            return Task.CompletedTask;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }
}
