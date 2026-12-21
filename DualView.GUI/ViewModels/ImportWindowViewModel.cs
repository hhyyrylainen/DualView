using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Avalonia.Media;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;

namespace DualView.GUI.ViewModels;

public class ImportWindowViewModel : ViewModelBase, IDisposable
{
    private readonly ILogger<ImportWindowViewModel>? logger;
    private readonly IClientDatabaseService? databaseService;
    private readonly IWindowService? windowService;
    private readonly ILogger<FolderPickerViewModel>? folderPickerLogger;
    private readonly IServiceProvider? serviceProvider;
    private readonly ISignalRService? signalRService;
    private readonly IBackendAPI? backendAPI;

    private readonly SemaphoreSlim missingTagsReloadSemaphore = new(1, 1);
    private readonly Lock remoteScanEventLock = new();
    private readonly List<RemoteScanEventDTO> remoteScanEventsReceivedDuringLoad = new();
    private bool loadingRemoteScanEvents;
    private bool disposed;

    private List<RecentImportSectionDTO> loadedRecentSections = new();
    private List<MissingTagDTO> loadedMissingTags = new();

    public ImportWindowViewModel()
    {
        // Show some test items
        RecentNames.Add(new RecentImportSectionViewModel("Test 1", _ => { }));
        RecentNames.Add(new RecentImportSectionViewModel("Test 2", _ => { }));
        RecentNames.Add(new RecentImportSectionViewModel("Something else", _ => { }));

        Sections.Add(new ImportSectionViewModel());

        Hamburger = new HamburgerMenuViewModel();

        InitializeMenu();
    }

    [ActivatorUtilitiesConstructor]
    public ImportWindowViewModel(ILogger<ImportWindowViewModel> logger, IWindowService windowService,
        IClientDatabaseService databaseService, IBackendStatusService backendStatusService,
        ILogger<FolderPickerViewModel> folderPickerLogger, IServiceProvider serviceProvider,
        ISignalRService signalRService, IBackendAPI backendAPI)
    {
        this.logger = logger;
        this.windowService = windowService;
        this.databaseService = databaseService;
        this.folderPickerLogger = folderPickerLogger;
        this.serviceProvider = serviceProvider;
        this.signalRService = signalRService;
        this.backendAPI = backendAPI;
        Hamburger = new HamburgerMenuViewModel(backendStatusService);

        InitializeMenu();

        signalRService.OnUploadSectionsUpdated += OnUploadSectionsUpdated;
        signalRService.OnUploadSectionActiveChanged += OnUploadSectionActiveChanged;
        signalRService.OnMissingTagsUpdated += OnMissingTagsUpdated;
        signalRService.OnConnectionStatusChanged += OnConnectionStatusChanged;
        signalRService.OnRemoteScanEventRecorded += OnRemoteScanEventRecorded;
        signalRService.OnRemoteScanEventsAcknowledged += OnRemoteScanEventsAcknowledged;
        signalRService.OnScannedCollectionUpdated += OnScannedCollectionUpdated;

        _ = ReloadAsync();
        _ = LoadRemoteScanEventsAsync();
        _ = LoadScannedCollectionsAsync();
    }

    public ObservableCollection<ImportSectionViewModel> Sections { get; } = new();
    public ObservableCollection<RecentImportSectionViewModel> RecentNames { get; } = new();
    public HamburgerMenuViewModel Hamburger { get; }

    public string SearchText
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                RefreshRecentNames();
        }
    } = string.Empty;

    public bool SidePanelOpen
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public bool ImportTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public bool ScanTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool StatusTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool MissingTagsTabSelected
    {
        get;
        set => SetProperty(ref field, value);
    }

    public ObservableCollection<MissingTagViewModel> MissingTags { get; } = new();

    public ObservableCollection<RemoteScanEventViewModel> RemoteScanEvents { get; } = new();
    public ObservableCollection<ScannedCollectionViewModel> ScannedCollections { get; } = new();

    public string StatusHeader
    {
        get
        {
            var warningCount = RemoteScanEvents.Count(scanEvent =>
                scanEvent.IsWarningOrError && !scanEvent.IsAcknowledged);
            return warningCount == 0 ? "Status" : $"Status ({warningCount})";
        }
    }

    public Func<string, Task>? RequestCopyToClipboard { get; set; }

    public Func<string, Task>? RequestOpenUrl { get; set; }

    public string MissingTagsHeader => $"Missing Tags ({MissingTags.Count})";

    public bool SortMissingTagsByFrequency
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                UpdateMissingTags();
        }
    }

    public bool TargetNewSection
    {
        get;
        set
        {
            if (SetProperty(ref field, value) && value)
                _ = SetTargetNewSectionAsync();
        }
    }

    public void ToggleSidePanel()
    {
        SidePanelOpen = !SidePanelOpen;
    }

    public void SelectImportTab()
    {
        SelectTab(0);
    }

    public void SelectScanTab()
    {
        SelectTab(1);
    }

    public void SelectStatusTab()
    {
        SelectTab(2);
    }

    public void SelectMissingTagsTab()
    {
        SelectTab(3);
        _ = ReloadMissingTagsAsync();
    }

    public async Task ResetIgnoredTagsAsync()
    {
        if (databaseService == null)
            return;

        var proceed = windowService == null || await windowService.ShowConfirmationWindow(
            "Reset ignored tags?",
            "This will permanently clear ALL ignored tags, causing every previously ignored tag to be detected " +
            "as missing again. This cannot be undone. Continue?",
            true) == true;

        if (!proceed)
            return;

        await databaseService.ClearIgnoredTagsAsync();
        await ReloadMissingTagsAsync();
    }

    public async Task ClearCurrentMissingTagDetectionsAsync()
    {
        if (backendAPI == null)
            return;

        await backendAPI.ClearCurrentMissingTagDetections();
        await ReloadMissingTagsAsync();
    }

    public async Task ActivateOrCreateAsync(string name)
    {
        if (databaseService == null)
            return;

        name = name.Trim();
        if (name.Length == 0)
            return;

        try
        {
            var section = await databaseService.GetOrCreateUploadSectionAsync(name);
            await databaseService.SetUploadSectionActiveAsync(section.Id);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to activate import section {Name}", name);
        }
    }

    public void SearchOrCreate() => _ = ActivateOrCreateAsync(SearchText);

    public void ActivateOrCreate(object? value)
    {
        if (value is string name)
            _ = ActivateOrCreateAsync(name);
    }

    public void OpenUploadWindow() => windowService?.ShowWindow<UploadWindowViewModel>();

    public async Task ReloadAsync()
    {
        if (disposed || databaseService == null)
            return;

        try
        {
            var sectionsTask = databaseService.GetUploadSectionsAsync();
            var recentSectionsTask = databaseService.GetRecentImportSectionsAsync();
            var missingTagsTask = ReloadMissingTagsAsync();
            await Task.WhenAll(sectionsTask, recentSectionsTask, missingTagsTask);
            var sections = await sectionsTask;
            var recentSections = await recentSectionsTask;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (disposed)
                    return;

                loadedRecentSections = recentSections;
                var existingSections = Sections.ToDictionary(section => section.Id);
                var refreshedSections = sections.Select(section =>
                    existingSections.TryGetValue(section.Id, out var existingSection)
                        ? existingSection
                        : new ImportSectionViewModel(section, databaseService, logger, windowService,
                            folderPickerLogger, serviceProvider, signalRService, backendAPI)).ToList();

                foreach (var removedSection in existingSections.Values.Where(oldSection =>
                             refreshedSections.All(section => !ReferenceEquals(section, oldSection))))
                {
                    removedSection.Dispose();
                }

                for (var index = 0; index < refreshedSections.Count; ++index)
                {
                    var section = refreshedSections[index];
                    if (index < Sections.Count && ReferenceEquals(Sections[index], section))
                    {
                        section.UpdateFromServer(sections[index]);
                        continue;
                    }

                    var currentIndex = Sections.IndexOf(section);
                    if (currentIndex >= 0)
                        Sections.Move(currentIndex, index);
                    else
                        Sections.Insert(index, section);

                    section.UpdateFromServer(sections[index]);
                }

                while (Sections.Count > refreshedSections.Count)
                    Sections.RemoveAt(Sections.Count - 1);

                RefreshRecentNames();
            });
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to load import sections");
        }
    }

    public async Task LoadRemoteScanEventsAsync()
    {
        if (backendAPI == null)
            return;

        lock (remoteScanEventLock)
        {
            loadingRemoteScanEvents = true;
            remoteScanEventsReceivedDuringLoad.Clear();
        }

        try
        {
            var events = await backendAPI.GetRemoteScanEvents();
            List<RemoteScanEventDTO> eventsReceivedDuringLoad;
            lock (remoteScanEventLock)
            {
                loadingRemoteScanEvents = false;
                eventsReceivedDuringLoad = remoteScanEventsReceivedDuringLoad.ToList();
                remoteScanEventsReceivedDuringLoad.Clear();
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RemoteScanEvents.Clear();
                foreach (var scanEvent in events.TakeLast(1000))
                    RemoteScanEvents.Add(CreateRemoteScanEventViewModel(scanEvent));
                foreach (var scanEvent in eventsReceivedDuringLoad)
                    AddRemoteScanEvent(scanEvent);
                OnPropertyChanged(nameof(StatusHeader));
            });
        }
        catch (Exception ex)
        {
            lock (remoteScanEventLock)
                loadingRemoteScanEvents = false;
            logger?.LogError(ex, "Failed to load remote scan events");
        }
    }

    public async Task ClearRemoteScanEventsAsync()
    {
        if (backendAPI == null)
            return;

        try
        {
            await backendAPI.ClearRemoteScanEvents();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RemoteScanEvents.Clear();
                OnPropertyChanged(nameof(StatusHeader));
            });
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to clear remote scan events", ex);
        }
    }

    public async Task SkipCurrentDownloadRetriesAsync()
    {
        if (backendAPI == null)
            return;

        try
        {
            if (!await backendAPI.SkipCurrentRemoteDownloadRetries())
                logger?.LogInformation("No remote download was in progress to skip");
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to skip current download retries", ex);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        signalRService?.OnUploadSectionsUpdated -= OnUploadSectionsUpdated;
        signalRService?.OnUploadSectionActiveChanged -= OnUploadSectionActiveChanged;
        signalRService?.OnMissingTagsUpdated -= OnMissingTagsUpdated;
        signalRService?.OnConnectionStatusChanged -= OnConnectionStatusChanged;
        signalRService?.OnRemoteScanEventRecorded -= OnRemoteScanEventRecorded;
        signalRService?.OnRemoteScanEventsAcknowledged -= OnRemoteScanEventsAcknowledged;
        signalRService?.OnScannedCollectionUpdated -= OnScannedCollectionUpdated;
        foreach (var section in Sections)
            section.Dispose();

        Sections.Clear();

        foreach (var collection in ScannedCollections)
            collection.Dispose();

        ScannedCollections.Clear();
        Hamburger.Dispose();
    }

    private async Task IgnoreMissingTagAsync(string tag)
    {
        if (databaseService == null)
            return;
        await databaseService.AddIgnoredTagAsync(tag);
        await ReloadMissingTagsAsync();
    }

    private void CreateMissingTag(string tag)
    {
        var manager = windowService?.ShowSingletonWindow<TagManagerWindowViewModel>();
        if (manager != null)
            manager.BeginNewTag(tag);
    }

    private async Task QuickCreateMissingTagAsync(string tag, QuickTagType type)
    {
        if (backendAPI == null)
            return;

        try
        {
            await backendAPI.QuickCreateMissingTag(tag, type);
        }
        catch (Exception e)
        {
            logger?.LogWarning(e, "Failed to quick create tag {Tag} as {Type}", tag, type);
            windowService?.ShowErrorWindow($"Failed to create '{tag}' as {type.ToString().ToLowerInvariant()}", e);
            return;
        }

        await ReloadMissingTagsAsync();
    }

    private async Task SetTargetNewSectionAsync()
    {
        try
        {
            if (databaseService != null)
                await databaseService.SetUploadSectionActiveAsync(null);
        }
        catch (Exception ex)
        {
            windowService?.ShowErrorWindow("Failed to set upload section active", ex);
        }
    }

    private void SelectTab(int tab)
    {
        ImportTabSelected = tab == 0;
        ScanTabSelected = tab == 1;
        StatusTabSelected = tab == 2;
        MissingTagsTabSelected = tab == 3;
    }

    private void OnUploadSectionsUpdated()
    {
        _ = ReloadAsync();
    }

    private void OnUploadSectionActiveChanged(long? activeSectionId)
    {
        if (activeSectionId.HasValue)
            Dispatcher.UIThread.Post(() => TargetNewSection = false);
    }

    private void OnConnectionStatusChanged(bool connected)
    {
        if (connected)
            _ = ReloadMissingTagsAsync();
    }

    private void OnMissingTagsUpdated()
    {
        _ = ReloadMissingTagsAsync();
    }

    private void OnRemoteScanEventRecorded(RemoteScanEventDTO scanEvent)
    {
        lock (remoteScanEventLock)
        {
            if (loadingRemoteScanEvents)
            {
                remoteScanEventsReceivedDuringLoad.Add(scanEvent);
                return;
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            AddRemoteScanEvent(scanEvent);
            OnPropertyChanged(nameof(StatusHeader));
        });
    }

    private void OnRemoteScanEventsAcknowledged(string? mainUrl, string? referrerUrl)
    {
        Dispatcher.UIThread.Post(() => MarkMatchingRemoteScanEventsAcknowledged(mainUrl, referrerUrl));
    }

    private void AddRemoteScanEvent(RemoteScanEventDTO scanEvent)
    {
        RemoteScanEvents.Add(CreateRemoteScanEventViewModel(scanEvent));
        while (RemoteScanEvents.Count > 1000)
            RemoteScanEvents.RemoveAt(0);
    }

    private async Task LoadScannedCollectionsAsync()
    {
        if (databaseService == null)
            return;

        try
        {
            var collections = await databaseService.GetScannedCollectionsAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var collection in collections)
                {
                    AddOrUpdateScannedCollection(collection);
                }
            });
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Failed to load scanned galleries");
        }
    }

    private async void OnScannedCollectionUpdated(long collectionId)
    {
        if (databaseService == null)
            return;

        try
        {
            var collection = await databaseService.GetScannedCollectionAsync(collectionId);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (collection == null)
                {
                    var removed = ScannedCollections.FirstOrDefault(item => item.Id == collectionId);
                    if (removed == null)
                        return;
                    removed.Dispose();
                    ScannedCollections.Remove(removed);
                    return;
                }

                AddOrUpdateScannedCollection(collection);
            });
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Failed to refresh scanned gallery {GalleryId}", collectionId);
        }
    }

    private void AddOrUpdateScannedCollection(ScannedCollectionDTO collection)
    {
        if (disposed || backendAPI == null || serviceProvider == null || windowService == null)
            return;

        var existing = ScannedCollections.FirstOrDefault(item => item.Id == collection.Id);
        if (existing == null)
        {
            ScannedCollections.Add(new ScannedCollectionViewModel(collection, databaseService!, backendAPI,
                serviceProvider, logger!, windowService));
        }
        else
        {
            existing.UpdateFromServer(collection);
        }
    }

    private RemoteScanEventViewModel CreateRemoteScanEventViewModel(RemoteScanEventDTO scanEvent)
    {
        // Lambdas are used so that the callbacks set by the view after the view model creation are also used
        return new RemoteScanEventViewModel(scanEvent,
            text => RequestCopyToClipboard?.Invoke(text) ?? Task.CompletedTask,
            url => RequestOpenUrl?.Invoke(url) ?? Task.CompletedTask,
            AcknowledgeMatchingRemoteScanEvents);
    }

    /// <summary>
    ///   Acknowledges all events with the same main and referrer URLs so that retries of the same scan don't
    ///   need to be acknowledged one by one
    /// </summary>
    private void AcknowledgeMatchingRemoteScanEvents(RemoteScanEventViewModel source)
    {
        // Update the local state immediately for responsiveness, the server will also notify about this
        MarkMatchingRemoteScanEventsAcknowledged(source.MainUrl, source.ReferrerUrl);
        _ = SendRemoteScanEventsAcknowledgementAsync(source.MainUrl, source.ReferrerUrl);
    }

    private async Task SendRemoteScanEventsAcknowledgementAsync(string? mainUrl, string? referrerUrl)
    {
        if (backendAPI == null)
            return;

        try
        {
            await backendAPI.AcknowledgeRemoteScanEvents(mainUrl, referrerUrl);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to send remote scan event acknowledgement to the server");
            windowService?.ShowErrorWindow("Failed to save acknowledgement on the server", ex);
        }
    }

    private void MarkMatchingRemoteScanEventsAcknowledged(string? mainUrl, string? referrerUrl)
    {
        foreach (var scanEvent in RemoteScanEvents)
        {
            if (scanEvent.MainUrl == mainUrl && scanEvent.ReferrerUrl == referrerUrl)
                scanEvent.MarkAcknowledged();
        }

        OnPropertyChanged(nameof(StatusHeader));
    }

    private async Task ReloadMissingTagsAsync()
    {
        if (databaseService == null)
            return;

        // Include the UI update in the serialized operation so an older response cannot
        // overwrite tags fetched after a scan notification.
        await missingTagsReloadSemaphore.WaitAsync();
        try
        {
            var missingTags = await databaseService.GetMissingTagsAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                loadedMissingTags = missingTags;
                UpdateMissingTags();
            });
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to load missing tags");
        }
        finally
        {
            missingTagsReloadSemaphore.Release();
        }
    }

    private void UpdateMissingTags()
    {
        MissingTags.Clear();
        var groupedMissingTags = loadedMissingTags
            .GroupBy(tag => tag.Tag, StringComparer.Ordinal)
            .Select(group => (Tag: group.First(), Count: group.Count()));
        if (SortMissingTagsByFrequency)
            groupedMissingTags = groupedMissingTags.OrderByDescending(group => group.Count);

        foreach (var missingTag in groupedMissingTags)
        {
            MissingTags.Add(new MissingTagViewModel(missingTag.Tag, missingTag.Count,
                IgnoreMissingTagAsync, CreateMissingTag, QuickCreateMissingTagAsync));
        }

        OnPropertyChanged(nameof(MissingTagsHeader));
    }

    private void RefreshRecentNames()
    {
        var searchText = SearchText.Trim();
        var names = loadedRecentSections
            .Where(section => searchText.Length == 0 ||
                              section.Name.Contains(searchText, StringComparison.CurrentCultureIgnoreCase))
            .Select(section => section.Name)
            .ToList();

        RecentNames.Clear();
        foreach (var name in names)
        {
            RecentNames.Add(new RecentImportSectionViewModel(name,
                selectedName => _ = ActivateOrCreateAsync(selectedName)));
        }
    }

    private void InitializeMenu()
    {
        MainWindowViewModel.AddDefaultMenuItems(Hamburger);

        // TODO: add some items here like "Import All Sections"
        /*Hamburger.MenuItems.Add(new HamburgerMenuItem
            { Title = "Import All Sections", Command = new RelayCommand(StartImportAll) });*/

        MainWindowViewModel.AddTrailingMenuItems(Hamburger, windowService);
    }
}

public sealed class RemoteScanEventViewModel : ViewModelBase
{
    private readonly Func<string, Task>? requestCopyToClipboard;
    private readonly Func<string, Task>? requestOpenUrl;
    private readonly Action<RemoteScanEventViewModel>? acknowledged;

    public RemoteScanEventViewModel(RemoteScanEventDTO scanEvent, Func<string, Task>? requestCopyToClipboard,
        Func<string, Task>? requestOpenUrl, Action<RemoteScanEventViewModel>? acknowledged)
    {
        this.requestCopyToClipboard = requestCopyToClipboard;
        this.requestOpenUrl = requestOpenUrl;
        this.acknowledged = acknowledged;
        CreatedAt = scanEvent.CreatedAt.LocalDateTime;
        EventType = scanEvent.EventType;
        MainUrl = scanEvent.MainUrl;
        ReferrerUrl = scanEvent.ReferrerUrl;
        Detail = scanEvent.Detail;
        Attempt = scanEvent.Attempt;
        IsAcknowledged = IsWarningOrError && scanEvent.Acknowledged;
    }

    public DateTime CreatedAt { get; }
    public string EventType { get; }
    public string? MainUrl { get; }
    public string? ReferrerUrl { get; }
    public string? Detail { get; }
    public int? Attempt { get; }

    public bool IsAcknowledged
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(Background));
        }
    }

    public bool IsWarningOrError => EventType.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                                    EventType.Contains("retry", StringComparison.OrdinalIgnoreCase) ||
                                    EventType.Contains("warning", StringComparison.OrdinalIgnoreCase) ||
                                    EventType.Contains("error", StringComparison.OrdinalIgnoreCase);

    public IBrush Background => !IsWarningOrError
        ? Brushes.Transparent
        : IsAcknowledged
            ? Brushes.MistyRose
            : Brushes.LightCoral;

    public void Acknowledge()
    {
        if (!IsWarningOrError)
            return;

        IsAcknowledged = true;
        acknowledged?.Invoke(this);
    }

    public void OpenAndAcknowledge()
    {
        OpenMainUrl();
        Acknowledge();
    }

    /// <summary>
    ///   Marks this as acknowledged without notifying the parent (used when the parent acknowledges a group)
    /// </summary>
    public void MarkAcknowledged()
    {
        if (IsWarningOrError)
            IsAcknowledged = true;
    }

    public void OpenMainUrl()
    {
        if (!string.IsNullOrEmpty(MainUrl))
            _ = requestOpenUrl?.Invoke(MainUrl);
    }

    public void OpenReferrerUrl()
    {
        if (!string.IsNullOrEmpty(ReferrerUrl))
            _ = requestOpenUrl?.Invoke(ReferrerUrl);
    }

    public void CopyMainUrl()
    {
        if (!string.IsNullOrEmpty(MainUrl))
            _ = requestCopyToClipboard?.Invoke(MainUrl);
    }

    public void CopyReferrerUrl()
    {
        if (!string.IsNullOrEmpty(ReferrerUrl))
            _ = requestCopyToClipboard?.Invoke(ReferrerUrl);
    }
}

public sealed class RecentImportSectionViewModel(string name, Action<string> activate)
{
    public string Name { get; } = name;

    public void Activate()
    {
        activate(Name);
    }
}

public sealed class MissingTagViewModel
{
    private readonly Func<string, Task> ignore;
    private readonly Action<string> create;
    private readonly Func<string, QuickTagType, Task> quickCreate;
    private readonly string originalTag;

    public MissingTagViewModel(MissingTagDTO tag, int count, Func<string, Task> ignore, Action<string> create,
        Func<string, QuickTagType, Task> quickCreate)
    {
        originalTag = tag.Tag;
        Tag = count > 1 ? $"{tag.Tag} ({count})" : tag.Tag;
        Target = tag.Target.ToString();
        TargetId = tag.TargetId;
        this.ignore = ignore;
        this.create = create;
        this.quickCreate = quickCreate;
    }

    public string Tag { get; }
    public string Target { get; }
    public long TargetId { get; }

    public void Ignore() => _ = ignore(originalTag);

    public void Create() => create(originalTag);

    public void CreateAsArtist() => _ = quickCreate(originalTag, QuickTagType.Artist);

    public void CreateAsCharacter() => _ = quickCreate(originalTag, QuickTagType.Character);
}
