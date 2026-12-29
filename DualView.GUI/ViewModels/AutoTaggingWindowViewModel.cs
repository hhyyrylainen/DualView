using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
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

public sealed class AutoTaggingWindowViewModel : ViewModelBase, IDisposable
{
    public const int MaxConcurrentJobs = 2;

    private readonly ILogger<AutoTaggingWindowViewModel>? logger;
    private readonly IClientDatabaseService? databaseService;
    private readonly IBackendAPI? backendAPI;
    private readonly IWindowService? windowService;
    private readonly ISignalRService? signalRService;
    private readonly IServiceProvider? serviceProvider;

    private readonly SemaphoreSlim activeJobsSemaphore = new(MaxConcurrentJobs, MaxConcurrentJobs);
    private readonly Queue<AutoTaggingItemViewModel> jobQueue = new();
    private readonly Lock queueLock = new();
    private readonly List<AutoTaggingItemViewModel> allItems = new();

    private CancellationTokenSource? taggingCts;
    private Action? onTagsApplied;
    private string defaultPromptFromSettings = DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;
    private bool promptCustomizedInSession;
    private int activeJobCount;
    private int queuedJobCount;
    private bool isProcessingQueue;
    private bool disposed;

    // Design-time constructor
    public AutoTaggingWindowViewModel()
    {
        Title = "DualView - Automatic Tagging (Sample Collection)";
        IsCollectionMode = true;
        IsConfigured = true;
        SessionPrompt = DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;

        var sampleItem = new AutoTaggingItemViewModel();
        allItems.Add(sampleItem);
        VisibleItems.Add(sampleItem);
        Warnings.Add(new AutoTagWarningViewModel(1, "example_image.png", "overly specific phrase", null,
            _ => { }, _ => { }));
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
    }

    public ObservableCollection<AutoTaggingItemViewModel> VisibleItems { get; } = new();
    public ObservableCollection<AutoTagWarningViewModel> Warnings { get; } = new();
    public AutoTagFilterMode[] FilterOptions { get; } = Enum.GetValues<AutoTagFilterMode>();

    /// <summary>
    ///   Polling interval per active job. Defaults to 1 second as required.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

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

    public string SessionPrompt
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                promptCustomizedInSession = !string.Equals(value, defaultPromptFromSettings, StringComparison.Ordinal);
        }
    } = DualViewSettings.DefaultAIRunManagerImageTaggingPrompt;

    public AutoTagFilterMode FilterMode
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                RebuildVisibleItems();
        }
    } = AutoTagFilterMode.All;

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

    public int TotalPendingTagCount => allItems.Sum(item => item.PendingTags.Count);
    public int ImagesWithPendingTagsCount => allItems.Count(item => item.PendingTags.Count > 0);
    public int UntaggedSupportedImageCount => allItems.Count(item => item.IsSupportedImage && item.IsUntagged);

    public bool CanTagMissing =>
        IsConfigured && !IsLoading && !IsApplying &&
        allItems.Any(item => item.IsSupportedImage && item.IsUntagged && !item.IsQueuedOrRunning);

    public bool CanTagAll =>
        IsConfigured && !IsLoading && !IsApplying &&
        allItems.Any(item => item.IsSupportedImage && !item.IsQueuedOrRunning);

    public bool CanApply => !IsLoading && !IsApplying && TotalPendingTagCount > 0;

    public bool CanClearPending => !IsLoading && !IsApplying && TotalPendingTagCount > 0;

    public event EventHandler? CloseRequested;

    public async Task InitializeForCollectionAsync(long collectionId, string? collectionName = null,
        Action? appliedCallback = null)
    {
        if (databaseService == null)
            return;

        onTagsApplied = appliedCallback;
        await RunOnUiThreadAsync(() =>
        {
            IsCollectionMode = true;
            Title = $"DualView - Automatic Tagging ({collectionName ?? $"Collection {collectionId}"})";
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

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                if (collection != null)
                    Title = $"DualView - Automatic Tagging ({collection.Name})";

                ClearItems();
                foreach (var media in mediaFiles)
                {
                    var existing = mediaTags.TryGetValue(media.Id, out var tags) ? tags : [];
                    var item = CreateItemViewModel(media, existing, browse);
                    allItems.Add(item);
                }

                RebuildVisibleItems();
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

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                Title = $"DualView - Automatic Tagging ({media.OriginalFileName})";
                ClearItems();
                allItems.Add(CreateItemViewModel(media, existing, null));
                RebuildVisibleItems();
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

        EnqueueItems([nextItem]);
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

    public async Task ApplyPendingTagsAsync()
    {
        if (databaseService == null || IsApplying)
            return;

        var itemsWithPending = allItems.Where(item => item.PendingTags.Count > 0).ToList();
        if (itemsWithPending.Count == 0)
            return;

        await RunOnUiThreadAsync(() =>
        {
            IsApplying = true;
            StatusMessage = $"Applying tags to {itemsWithPending.Count} image(s)...";
        });

        var totalTagsApplied = 0;
        var updatedImages = 0;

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

                    item.PromotePendingTagsToExisting();
                    item.StatusText = "Applied";
                });
            }

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                StatusMessage = $"Applied {totalTagsApplied} tag(s) to {updatedImages} image(s).";
                RebuildVisibleItems();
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
                StatusMessage = updatedImages > 0
                    ? $"Applied tags to {updatedImages} image(s), then encountered an error."
                    : "Failed to apply tags.";
                UpdateSummaryProperties();
            });
        }
        finally
        {
            await RunOnUiThreadAsync(() => IsApplying = false);
        }
    }

    public void ClearAllPendingTags()
    {
        foreach (var item in allItems)
            item.ClearPendingTags();

        StatusMessage = "Cleared all pending tags.";
        RebuildVisibleItems();
        UpdateSummaryProperties();
    }

    public void TogglePromptPanel()
    {
        IsPromptPanelOpen = !IsPromptPanelOpen;
    }

    public void ToggleWarningsPanel()
    {
        IsWarningsPanelOpen = !IsWarningsPanelOpen;
    }

    public void ClearWarnings()
    {
        Warnings.Clear();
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
            signalRService.OnAppSettingsUpdated -= TriggerReloadSettings;

        StopTagging();
        ClearItems();
        activeJobsSemaphore.Dispose();
    }

    private AutoTaggingItemViewModel CreateItemViewModel(MediaFileDTO media, IEnumerable<AppliedTagDTO> existingTags,
        ICollectionBrowse? collectionBrowse)
    {
        MediaViewerViewModel viewer;
        if (Application.Current != null && logger != null && windowService != null && serviceProvider != null)
        {
            viewer = new MediaViewerViewModel(logger, windowService)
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
        else
        {
            viewer = new MediaViewerViewModel
            {
                Name = media.OriginalFileName,
                ShowingThumbnail = true,
                ShowName = false,
                AllowSelection = false,
                AllowSelectionOnClick = false,
            };
        }

        return new AutoTaggingItemViewModel(media, existingTags, viewer, databaseService,
            RequestSingleItemTag, OnItemPendingTagsChanged);
    }

    private void RequestSingleItemTag(AutoTaggingItemViewModel item)
    {
        if (!EnsureConfigured())
            return;

        if (!item.IsSupportedImage || item.IsQueuedOrRunning || IsApplying)
            return;

        EnqueueItems([item]);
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

    private void EnqueueItems(IReadOnlyList<AutoTaggingItemViewModel> items)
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

            foreach (var item in items)
            {
                if (!item.IsSupportedImage || item.IsQueuedOrRunning)
                    continue;

                item.State = AutoTagItemState.Queued;
                item.StatusText = "Queued...";
                item.ErrorText = null;
                jobQueue.Enqueue(item);
                ++queuedJobCount;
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
                    if (!cts.IsCancellationRequested && jobQueue.Count > 0)
                    {
                        nextItem = jobQueue.Dequeue();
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
            string? customPrompt = null;

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                item.State = AutoTagItemState.Submitting;
                item.StatusText = "Submitting...";
                item.ErrorText = null;
                existingTags = item.GetAllCurrentTagTexts();
                customPrompt = string.IsNullOrWhiteSpace(SessionPrompt) ? null : SessionPrompt.Trim();
            });

            var request = new AutoTagSubmitRequest
            {
                MediaId = item.MediaId,
                CustomPrompt = customPrompt,
                ExistingTags = existingTags.Count > 0 ? existingTags : null,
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

                        var addedCount = item.AppendPendingTags(status.ParsedTags, isManual: false);
                        item.SetUnparseableTags(status.UnparseableTags);

                        foreach (var unparseable in status.UnparseableTags)
                        {
                            AddWarning(item.MediaId, item.FileName, unparseable, null);
                        }

                        if (status.ParsedTags.Count == 0 && status.UnparseableTags.Count == 0)
                        {
                            AddWarning(item.MediaId, item.FileName, string.Empty,
                                $"AI model returned no tags for {item.FileName}");
                        }

                        item.State = AutoTagItemState.Completed;
                        item.StatusText = addedCount > 0
                            ? $"Done (+{addedCount} new)"
                            : "Done (no new tags)";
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

    private void AddWarning(long mediaId, string mediaName, string rawTag, string? customMessage)
    {
        Warnings.Add(new AutoTagWarningViewModel(mediaId, mediaName, rawTag, customMessage,
            OpenTagManagerForWarning, DismissWarning));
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
            OnPropertyChanged(nameof(HasWarnings));
            OnPropertyChanged(nameof(WarningsButtonText));
        }
    }

    private void TriggerReloadSettings()
    {
        _ = LoadSettingsAsync();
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
                if (!promptCustomizedInSession)
                {
                    SessionPrompt = effectivePrompt;
                    promptCustomizedInSession = false;
                }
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

        var supportedCount = allItems.Count(item => item.IsSupportedImage);
        var untaggedCount = UntaggedSupportedImageCount;
        var pendingTags = TotalPendingTagCount;
        var pendingImages = ImagesWithPendingTagsCount;

        var parts = new List<string>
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

        OnPropertyChanged(nameof(TotalPendingTagCount));
        OnPropertyChanged(nameof(ImagesWithPendingTagsCount));
        OnPropertyChanged(nameof(UntaggedSupportedImageCount));
        NotifyActionAvailabilityChanged();
    }

    private void NotifyActionAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanTagMissing));
        OnPropertyChanged(nameof(CanTagAll));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanClearPending));
        OnPropertyChanged(nameof(IsTaggingActive));
    }

    private void RebuildVisibleItems()
    {
        VisibleItems.Clear();
        foreach (var item in allItems)
        {
            var include = FilterMode switch
            {
                AutoTagFilterMode.Untagged => item.IsUntagged,
                AutoTagFilterMode.HasNewTags => item.HasPendingTags,
                _ => true,
            };

            if (include)
                VisibleItems.Add(item);
        }
    }

    private void ClearItems()
    {
        VisibleItems.Clear();
        foreach (var item in allItems)
            item.Dispose();

        allItems.Clear();
    }

    private static Task RunOnUiThreadAsync(Action action)
    {
        if (Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }
}
