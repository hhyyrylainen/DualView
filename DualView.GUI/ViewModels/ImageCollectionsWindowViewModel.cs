using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using DualView.GUI.Models;
using DualView.GUI.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DualView.GUI.ViewModels;

/// <summary>
///   View model for showing all collections that contain a specific image and allowing opening them
/// </summary>
public sealed class ImageCollectionsWindowViewModel : ViewModelBase, IDisposable
{
    private readonly ILogger<ImageCollectionsWindowViewModel>? logger;
    private readonly IClientDatabaseService? databaseService;
    private readonly IWindowService? windowService;
    private readonly ISignalRService? signalRService;
    private readonly IServiceProvider? serviceProvider;
    private readonly object headlessUiLock = new();

    private int loadVersion;
    private bool disposed;

    // Design-time constructor
    public ImageCollectionsWindowViewModel()
    {
        HeaderText = "Collections containing example.png";
        StatusMessage = "Double-click a collection to open it.";
        Collections.Add(new MediaViewerViewModel { Name = "Example Collection", });
    }

    [ActivatorUtilitiesConstructor]
    public ImageCollectionsWindowViewModel(ILogger<ImageCollectionsWindowViewModel> logger,
        IClientDatabaseService databaseService, IWindowService windowService, ISignalRService signalRService,
        IServiceProvider serviceProvider)
    {
        this.logger = logger;
        this.databaseService = databaseService;
        this.windowService = windowService;
        this.signalRService = signalRService;
        this.serviceProvider = serviceProvider;

        signalRService.OnCollectionUpdated += OnCollectionChanged;
        signalRService.OnCollectionContentsUpdated += OnCollectionChanged;
        signalRService.OnMediaUpdated += OnMediaUpdated;
        signalRService.OnConnectionRestored += OnConnectionRestored;
    }

    public ObservableCollection<MediaViewerViewModel> Collections { get; } = new();

    public long MediaId
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public string Title
    {
        get;
        private set => SetProperty(ref field, value);
    } = "DualView - Image Collections";

    public string HeaderText
    {
        get;
        private set => SetProperty(ref field, value);
    } = "Collections containing this image";

    public string StatusMessage
    {
        get;
        private set => SetProperty(ref field, value);
    } = "Loading collections...";

    public bool IsLoading
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public bool IsEmpty
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public async Task InitializeAsync(long mediaId, string? mediaName = null)
    {
        MediaId = mediaId;
        if (!string.IsNullOrWhiteSpace(mediaName))
        {
            Title = $"DualView - Collections for {mediaName}";
            HeaderText = $"Collections containing {mediaName}";
        }
        else
        {
            Title = "DualView - Image Collections";
            HeaderText = "Collections containing this image";
        }

        await RefreshAsync();
    }

    public void Refresh()
    {
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (disposed || databaseService == null || logger == null || windowService == null ||
            serviceProvider == null || MediaId == 0)
        {
            return;
        }

        var currentVersion = ++loadVersion;
        await RunOnUiThreadAsync(() =>
        {
            if (disposed || currentVersion != loadVersion)
                return;

            IsLoading = true;
            IsEmpty = false;
            StatusMessage = "Loading collections...";
        });

        try
        {
            var collections = await databaseService.GetCollectionsContainingMediaAsync(MediaId);
            if (disposed || currentVersion != loadVersion)
                return;

            var newItems = new List<MediaViewerViewModel>(collections.Count);
            foreach (var collection in collections)
            {
                var info = new ConfiguredMediaInfo(collection.Name, collection.Id, 0, MediaType.Png, 512, 512)
                {
                    IsCollection = true,
                };

                newItems.Add(new MediaViewerViewModel(logger, windowService)
                {
                    Name = collection.Name,
                    MediaToShow = new ServerMediaSource(info, serviceProvider),
                    MediaOpenResources = new CollectionItemActions(this, windowService),
                    ShowingThumbnail = true,
                    AllowSelection = false,
                });
            }

            await RunOnUiThreadAsync(() =>
            {
                if (disposed || currentVersion != loadVersion)
                {
                    foreach (var item in newItems)
                        item.Dispose();

                    return;
                }

                ClearCollectionItems();
                foreach (var item in newItems)
                    Collections.Add(item);

                IsLoading = false;
                IsEmpty = Collections.Count == 0;
                StatusMessage = IsEmpty
                    ? "This image is not in any collection."
                    : "Double-click a collection to open it.";
            });
        }
        catch (Exception e)
        {
            logger?.LogError(e, "Failed to load collections for media {MediaId}", MediaId);

            if (disposed || currentVersion != loadVersion)
                return;

            await RunOnUiThreadAsync(() =>
            {
                if (disposed || currentVersion != loadVersion)
                    return;

                IsLoading = false;
                IsEmpty = Collections.Count == 0;
                StatusMessage = "Failed to load collections.";
            });

            windowService?.ShowErrorWindow("Failed to load collections", e);
        }
    }

    public void OpenCollection(long collectionId, string? collectionName)
    {
        windowService?.ShowWindow<MediaCollectionWindowViewModel>(collectionWindow =>
        {
            _ = collectionWindow.Initialize(collectionId, collectionName);
        });
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;

        if (signalRService != null)
        {
            signalRService.OnCollectionUpdated -= OnCollectionChanged;
            signalRService.OnCollectionContentsUpdated -= OnCollectionChanged;
            signalRService.OnMediaUpdated -= OnMediaUpdated;
            signalRService.OnConnectionRestored -= OnConnectionRestored;
        }

        _ = RunOnUiThreadAsync(ClearCollectionItems);
    }

    private void ClearCollectionItems()
    {
        foreach (var item in Collections)
            item.Dispose();

        Collections.Clear();
    }

    private void OnCollectionChanged(long collectionId)
    {
        if (!disposed && MediaId != 0)
            _ = RefreshAsync();
    }

    private void OnMediaUpdated(long mediaId)
    {
        if (!disposed && mediaId == MediaId)
            _ = RefreshAsync();
    }

    private void OnConnectionRestored()
    {
        if (!disposed && MediaId != 0)
            _ = RefreshAsync();
    }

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

    private sealed class CollectionItemActions : IMediaAssociatedWindows
    {
        private readonly ImageCollectionsWindowViewModel viewModel;
        private readonly IWindowService? windowService;

        public CollectionItemActions(ImageCollectionsWindowViewModel viewModel, IWindowService? windowService)
        {
            this.viewModel = viewModel;
            this.windowService = windowService;
        }

        public IMediaAssociatedWindows.DoubleClickAction DefaultDoubleClickAction =>
            IMediaAssociatedWindows.DoubleClickAction.OpenView;

        public bool HasViewAction => true;
        public bool HasThumbnailAction => false;
        public bool HasEditAction => false;
        public bool HasMoveToFolderAction => false;
        public bool HasAddToFolderAction => false;
        public bool HasManageFoldersAction => true;

        public void RefreshAvailableOptions(IVisualMediaSource? mediaSource)
        {
        }

        public void ShowView(IVisualMediaSource? mediaSource)
        {
            if (mediaSource is ServerMediaSource serverSource && serverSource.Info.IsCollection)
                viewModel.OpenCollection(serverSource.ServerId, serverSource.Info.Name);
        }

        public void Activate(IVisualMediaSource mediaSource)
        {
            ShowView(mediaSource);
        }

        public void ShowThumbnail(IVisualMediaSource mediaSource)
        {
            throw new NotSupportedException();
        }

        public void StartEditAction(IVisualMediaSource mediaSource)
        {
            throw new NotSupportedException();
        }

        public void StartMoveAction(IVisualMediaSource mediaSource)
        {
            throw new NotSupportedException();
        }

        public void StartAddToFolderAction(IVisualMediaSource mediaSource)
        {
            throw new NotSupportedException();
        }

        public void StartManageFoldersAction(IVisualMediaSource mediaSource)
        {
            if (mediaSource is ServerMediaSource serverSource)
                windowService?.ShowEditMediaFolders(serverSource.Info);
        }
    }
}
