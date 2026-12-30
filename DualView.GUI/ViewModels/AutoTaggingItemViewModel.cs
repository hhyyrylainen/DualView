using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using DualView.GUI.Models;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Services;
using DualView.Shared.Utils;

namespace DualView.GUI.ViewModels;

public enum AutoTagItemState
{
    Idle,
    Queued,
    Submitting,
    Running,
    Completed,
    Failed,
    Unsupported,
}

public sealed class AutoTagExistingTagViewModel(string text) : ViewModelBase
{
    public string Text { get; } = text;
}

public sealed class AutoTagPendingTagViewModel : ViewModelBase
{
    private readonly Action<AutoTagPendingTagViewModel> removeAction;

    public AutoTagPendingTagViewModel(AppliedTagDTO tag, string text, bool isManual,
        Action<AutoTagPendingTagViewModel> removeAction)
    {
        Tag = tag;
        Text = text;
        IsManual = isManual;
        this.removeAction = removeAction;
    }

    public AppliedTagDTO Tag { get; }
    public string Text { get; }
    public bool IsManual { get; }

    public string ToolTipText => IsManual
        ? "Manually added tag (pending apply). Click ✕ or right-click to remove."
        : "AI-suggested tag (pending apply). Click ✕ or right-click to reject.";

    public void Remove()
    {
        removeAction(this);
    }
}

public sealed class AutoTagWarningViewModel : ViewModelBase
{
    private readonly Action<AutoTagWarningViewModel> openTagManagerAction;
    private readonly Action<AutoTagWarningViewModel> dismissAction;
    private readonly Action<AutoTagWarningViewModel>? dismissInAllAction;

    public AutoTagWarningViewModel(long mediaId, string mediaName, string rawTag, string? customMessage,
        Action<AutoTagWarningViewModel> openTagManagerAction, Action<AutoTagWarningViewModel> dismissAction,
        Action<AutoTagWarningViewModel>? dismissInAllAction = null)
    {
        MediaId = mediaId;
        MediaName = mediaName;
        RawTag = rawTag;
        Message = customMessage ?? $"Unparseable tag \"{rawTag}\" on {mediaName}";
        this.openTagManagerAction = openTagManagerAction;
        this.dismissAction = dismissAction;
        this.dismissInAllAction = dismissInAllAction;
    }

    public long MediaId { get; }
    public string MediaName { get; }
    public string RawTag { get; }
    public string Message { get; }
    public bool HasRawTag => !string.IsNullOrEmpty(RawTag);

    public void CreateInTagManager()
    {
        openTagManagerAction(this);
    }

    public void Dismiss()
    {
        dismissAction(this);
    }

    public void DismissInAll()
    {
        dismissInAllAction?.Invoke(this);
    }
}

public sealed class AutoTaggingItemViewModel : ViewModelBase, IDisposable
{
    private readonly IClientDatabaseService? databaseService;
    private readonly Func<MediaViewerViewModel>? viewerFactory;
    private readonly Action<AutoTaggingItemViewModel>? requestAutoTag;
    private readonly Action<AutoTaggingItemViewModel>? dismissUnparseableTags;
    private readonly Action? onPendingTagsChanged;
    private readonly List<string> unparseableTags = new();

    private MediaViewerViewModel? viewer;
    private int suggestionVersion;
    private bool hadExistingTags;
    private bool hadPendingTags;
    private bool isAddingTag;
    private bool disposed;

    // Design-time constructor
    public AutoTaggingItemViewModel()
    {
        MediaId = 1;
        FileName = "example_image.png";
        MediaType = MediaType.Png;
        DimensionsText = "1024x768";
        viewer = new MediaViewerViewModel
        {
            Name = FileName,
            ShowingThumbnail = true,
            ShowName = false,
            AllowSelection = false,
            AllowSelectionOnClick = false,
        };
        ExistingTags.Add(new AutoTagExistingTagViewModel("outdoor"));
        ExistingTags.Add(new AutoTagExistingTagViewModel("blue sky"));
        PendingTags.Add(new AutoTagPendingTagViewModel(
            new AppliedTagDTO(0, 1) { Tag = new TagDTO("clouds") { Id = 1 }, },
            "clouds", false, RemovePendingTag));
        PendingTags.Add(new AutoTagPendingTagViewModel(
            new AppliedTagDTO(0, 2) { Tag = new TagDTO("sunny") { Id = 2 }, },
            "sunny", false, RemovePendingTag));
        hadExistingTags = ExistingTags.Count > 0;
        hadPendingTags = PendingTags.Count > 0;
        StatusText = "Done (+2 new)";
        State = AutoTagItemState.Completed;
    }

    public AutoTaggingItemViewModel(MediaFileDTO media, IEnumerable<AppliedTagDTO> existingTags,
        Func<MediaViewerViewModel>? viewerFactory, IClientDatabaseService? databaseService,
        Action<AutoTaggingItemViewModel>? requestAutoTag, Action? onPendingTagsChanged,
        Action<AutoTaggingItemViewModel>? dismissUnparseableTags = null)
    {
        MediaId = media.Id;
        FileName = media.OriginalFileName;
        MediaType = media.MediaType;
        DimensionsText = media.Width > 0 && media.Height > 0
            ? $"{media.Width}x{media.Height}"
            : media.MediaType.ToString();
        this.viewerFactory = viewerFactory;
        this.databaseService = databaseService;
        this.requestAutoTag = requestAutoTag;
        this.dismissUnparseableTags = dismissUnparseableTags;
        this.onPendingTagsChanged = onPendingTagsChanged;

        var initialExisting = existingTags
            .Select(AppliedTagText.ToText)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(tagText => new AutoTagExistingTagViewModel(tagText))
            .ToList();

        if (initialExisting.Count > 0)
            ExistingTags.AddRange(initialExisting);

        hadExistingTags = ExistingTags.Count > 0;
        hadPendingTags = PendingTags.Count > 0;

        if (!IsSupportedImage)
        {
            State = AutoTagItemState.Unsupported;
            StatusText = $"Unsupported ({MediaType})";
        }
    }

    public long MediaId { get; }
    public string FileName { get; }
    public MediaType MediaType { get; }
    public string DimensionsText { get; }

    public MediaViewerViewModel? Viewer
    {
        get => viewer;
        private set => SetProperty(ref viewer, value);
    }

    public BulkObservableCollection<AutoTagExistingTagViewModel> ExistingTags { get; } = new();
    public BulkObservableCollection<AutoTagPendingTagViewModel> PendingTags { get; } = new();

    public bool IsSupportedImage => MediaType.IsImage();
    public bool HasExistingTags => ExistingTags.Count > 0;
    public bool HasPendingTags => PendingTags.Count > 0;
    public bool HasAnyTags => ExistingTags.Count > 0 || PendingTags.Count > 0;
    public bool HasNoTags => !HasAnyTags;
    public bool IsUntagged => ExistingTags.Count == 0 && PendingTags.Count == 0;

    public AutoTagItemState State
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(IsQueuedOrRunning));
                OnPropertyChanged(nameof(CanAutoTag));
                OnPropertyChanged(nameof(StatusBrush));
            }
        }
    } = AutoTagItemState.Idle;

    public bool IsQueuedOrRunning =>
        State is AutoTagItemState.Queued or AutoTagItemState.Submitting or AutoTagItemState.Running;

    public bool CanAutoTag => IsSupportedImage && !IsQueuedOrRunning;

    public IBrush StatusBrush => State switch
    {
        AutoTagItemState.Failed => Brushes.Firebrick,
        AutoTagItemState.Completed => Brushes.ForestGreen,
        AutoTagItemState.Queued or AutoTagItemState.Submitting or AutoTagItemState.Running => Brushes.RoyalBlue,
        _ => Brushes.DimGray,
    };

    public string StatusText
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public string? ErrorText
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public string UnparseableSummary
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(HasUnparseableSummary));
        }
    } = string.Empty;

    public bool HasUnparseableSummary => !string.IsNullOrEmpty(UnparseableSummary);

    public string TagInputText
    {
        get;
        set => SetProperty(ref field, value);
    } = string.Empty;

    public List<string> Suggestions
    {
        get;
        private set => SetProperty(ref field, value);
    } = new();

    public string? SelectedSuggestion
    {
        get;
        set => SetProperty(ref field, value);
    }

    public IBrush InputBackground => IsInputInvalid ? Brushes.LightCoral : Brushes.Transparent;

    public bool IsInputInvalid
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(InputBackground));
        }
    }

    /// <summary>
    ///   Lazily creates the thumbnail viewer only when this item is visible on the active page.
    /// </summary>
    public void ActivateViewer()
    {
        if (disposed)
            return;

        if (viewer == null && viewerFactory != null)
            Viewer = viewerFactory();
    }

    /// <summary>
    ///   Marks the thumbnail viewer invisible when leaving the active page so off-page bitmaps are unloaded.
    /// </summary>
    public void DeactivateViewer()
    {
        if (viewer != null)
            viewer.IsVisible = false;
    }

    public void RequestAutoTag()
    {
        if (!CanAutoTag)
            return;

        requestAutoTag?.Invoke(this);
    }

    public void ClearPendingTags()
    {
        if (PendingTags.Count == 0)
            return;

        PendingTags.Clear();
        NotifyTagStateChanged(true);
    }

    public void ClearPendingTagsWithoutNotification()
    {
        if (PendingTags.Count == 0)
            return;

        PendingTags.Clear();
        NotifyTagStateChanged(false);
    }

    public List<string> GetAllCurrentTagTexts()
    {
        return ExistingTags.Select(t => t.Text)
            .Concat(PendingTags.Select(t => t.Text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public int AppendPendingTags(IEnumerable<AppliedTagDTO> tags, bool isManual, bool notifyParent = true)
    {
        var existingSet = new HashSet<string>(ExistingTags.Count + PendingTags.Count,
            StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ExistingTags.Count; ++i)
            existingSet.Add(ExistingTags[i].Text);
        for (var i = 0; i < PendingTags.Count; ++i)
            existingSet.Add(PendingTags[i].Text);

        var newTags = new List<AutoTagPendingTagViewModel>();
        foreach (var tag in tags)
        {
            var text = AppliedTagText.ToText(tag);
            if (string.IsNullOrWhiteSpace(text) || !existingSet.Add(text))
                continue;

            newTags.Add(new AutoTagPendingTagViewModel(tag, text, isManual, RemovePendingTag));
        }

        if (newTags.Count > 0)
        {
            PendingTags.AddRange(newTags);
            NotifyTagStateChanged(notifyParent);
        }

        return newTags.Count;
    }

    public void PromotePendingTagsToExisting(bool notifyParent = true)
    {
        if (PendingTags.Count == 0)
            return;

        var combined = ExistingTags.Select(t => t.Text)
            .Concat(PendingTags.Select(t => t.Text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(tagText => new AutoTagExistingTagViewModel(tagText))
            .ToList();

        ExistingTags.ReplaceAll(combined);
        PendingTags.Clear();
        NotifyTagStateChanged(notifyParent);
    }

    public void SetUnparseableTags(IReadOnlyList<string> tags)
    {
        unparseableTags.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            if (!string.IsNullOrWhiteSpace(tag) && seen.Add(tag))
                unparseableTags.Add(tag);
        }

        RefreshUnparseableSummary();
    }

    public bool RemoveUnparseableTag(string rawTag)
    {
        var removed = unparseableTags.RemoveAll(t => string.Equals(t, rawTag, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
            return false;

        RefreshUnparseableSummary();
        return true;
    }

    public bool RemoveUnparseableTags(IReadOnlySet<string> rawTags)
    {
        if (unparseableTags.Count == 0 || rawTags.Count == 0)
            return false;

        var removed = unparseableTags.RemoveAll(rawTags.Contains);
        if (removed == 0)
            return false;

        RefreshUnparseableSummary();
        return true;
    }

    public void ClearUnparseableTags()
    {
        if (unparseableTags.Count == 0)
            return;

        unparseableTags.Clear();
        RefreshUnparseableSummary();
    }

    public void DismissUnparseableTags()
    {
        if (dismissUnparseableTags != null)
        {
            dismissUnparseableTags(this);
        }
        else
        {
            ClearUnparseableTags();
        }
    }

    public async Task LoadSuggestionsAsync(string search)
    {
        var version = ++suggestionVersion;
        if (databaseService == null || search.Trim().Length == 0)
        {
            Suggestions = [];
            return;
        }

        try
        {
            var found = await databaseService.GetTagSuggestionsAsync(search, 50);
            if (version != suggestionVersion || disposed)
                return;

            await RunOnUiThreadAsync(() =>
            {
                if (version == suggestionVersion && !disposed)
                    Suggestions = found;
            });
        }
        catch (Exception)
        {
            // Ignore transient suggestion errors while typing
        }
    }

    public void AddManualTag()
    {
        _ = AddManualTagAsync(TagInputText);
    }

    public async Task AddManualTagAsync(string text)
    {
        if (isAddingTag || databaseService == null || string.IsNullOrWhiteSpace(text))
            return;

        isAddingTag = true;
        try
        {
            AppliedTagDTO? parsedTag;
            try
            {
                parsedTag = await databaseService.ParseTagAsync(text.Trim());
                if (parsedTag == null)
                {
                    await FlashInvalidAsync();
                    return;
                }
            }
            catch (Exception)
            {
                await FlashInvalidAsync();
                return;
            }

            await RunOnUiThreadAsync(() =>
            {
                if (disposed)
                    return;

                AppendPendingTags([parsedTag], isManual: true);
                TagInputText = string.Empty;
                SelectedSuggestion = null;
            });
        }
        finally
        {
            isAddingTag = false;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        viewer?.Dispose();
        viewer = null;
    }

    private void RemovePendingTag(AutoTagPendingTagViewModel tag)
    {
        if (PendingTags.Remove(tag))
            NotifyTagStateChanged(true);
    }

    private void RefreshUnparseableSummary()
    {
        UnparseableSummary = unparseableTags.Count == 0
            ? string.Empty
            : "Unparseable AI tags: " + string.Join(", ", unparseableTags);
    }

    private void NotifyTagStateChanged(bool notifyParent)
    {
        var hasExisting = ExistingTags.Count > 0;
        var hasPending = PendingTags.Count > 0;
        var hadAny = hadExistingTags || hadPendingTags;
        var hasAny = hasExisting || hasPending;

        if (hasExisting != hadExistingTags)
        {
            hadExistingTags = hasExisting;
            OnPropertyChanged(nameof(HasExistingTags));
        }

        if (hasPending != hadPendingTags)
        {
            hadPendingTags = hasPending;
            OnPropertyChanged(nameof(HasPendingTags));
        }

        if (hasAny != hadAny)
        {
            OnPropertyChanged(nameof(HasAnyTags));
            OnPropertyChanged(nameof(HasNoTags));
            OnPropertyChanged(nameof(IsUntagged));
        }

        if (notifyParent)
            onPendingTagsChanged?.Invoke();
    }

    private async Task FlashInvalidAsync()
    {
        for (var flash = 0; flash < 2; ++flash)
        {
            await RunOnUiThreadAsync(() => IsInputInvalid = true);
            await Task.Delay(250);
            await RunOnUiThreadAsync(() => IsInputInvalid = false);
            if (flash == 0)
                await Task.Delay(150);
        }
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
