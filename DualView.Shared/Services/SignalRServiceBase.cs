using DualView.Shared.Models;
using DualView.Shared.Models.DTO;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace DualView.Shared.Services;

/// <summary>
///   Helps in implementing the common signalR listeners.
/// </summary>
public abstract class SignalRServiceBase : ISignalRService
{
    public event Action? OnAppSettingsUpdated;

    public event Action? OnMediaFoldersUpdated;
    public event Action<long>? OnMediaFolderContentsUpdated;

    public event Action<long>? OnMediaUpdated;

    public event Action<long>? OnCollectionUpdated;
    public event Action<long>? OnCollectionContentsUpdated;

    public event Action<long?>? OnUploadSectionActiveChanged;
    public event Action? OnUploadSectionsUpdated;
    public event Action<long>? OnUploadSectionUpdated;
    public event Action<long>? OnUploadSectionContentsUpdated;
    public event Action<long>? OnTagUpdated;
    public event Action? OnTagsUpdated;
    public event Action? OnTagModifiersUpdated;
    public event Action? OnMissingTagsUpdated;
    public event Action<RemoteScanEventDTO>? OnRemoteScanEventRecorded;
    public event Action<string?, string?>? OnRemoteScanEventsAcknowledged;
    public event Action<long>? OnScannedCollectionUpdated;

    public event Action<OperationStatusUpdate>? OnBackgroundOperationStatusUpdate;

    public abstract event Action<bool>? OnConnectionStatusChanged;

    public event Action? OnConnectionRestored;

    protected readonly ILogger Logger;

    protected SignalRServiceBase(ILogger logger)
    {
        Logger = logger;
    }

    public abstract bool IsConnected { get; }

    public abstract Task StartConnectionAsync();

    protected void NotifyConnectionRestored()
    {
        NotifyListeners(OnConnectionRestored, l => l());
    }

    /// <summary>
    ///   Calls all listeners of an event even if some of them fail. Used for the state of the connection, as a problem
    ///   in a listener must not affect keeping the connection open.
    /// </summary>
    protected void NotifyListeners<T>(T? listeners, Action<T> call)
        where T : Delegate
    {
        foreach (var listener in Delegate.EnumerateInvocationList(listeners))
        {
            try
            {
                call(listener);
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Listener of connection state changes failed");
            }
        }
    }

    protected void RegisterBaseListeners(HubConnection hubConnection)
    {
        hubConnection.On(nameof(IDataHub.AppSettingsUpdated), () =>
        {
            Logger.LogInformation("Received general SettingsUpdated signal");
            OnAppSettingsUpdated?.Invoke();
        });

        hubConnection.On(nameof(IDataHub.MediaFoldersUpdated), () =>
        {
            Logger.LogInformation("Received media folder list update");
            OnMediaFoldersUpdated?.Invoke();
        });

        hubConnection.On(nameof(IDataHub.MediaFolderContentsUpdated), (long folderId) =>
        {
            Logger.LogInformation("Received media folder contents update");
            OnMediaFolderContentsUpdated?.Invoke(folderId);
        });

        hubConnection.On(nameof(IDataHub.MediaUpdated), (long id) =>
        {
            Logger.LogInformation("Received media update");
            OnMediaUpdated?.Invoke(id);
        });

        hubConnection.On(nameof(IDataHub.CollectionUpdated), (long id) =>
        {
            Logger.LogInformation("Received collection update");
            OnCollectionUpdated?.Invoke(id);
        });

        hubConnection.On(nameof(IDataHub.CollectionContentsUpdated), (long id) =>
        {
            Logger.LogInformation("Received collection contents update");
            OnCollectionContentsUpdated?.Invoke(id);
        });

        hubConnection.On(nameof(IDataHub.OperationStatusUpdated),
            (OperationStatusUpdate update) => { OnBackgroundOperationStatusUpdate?.Invoke(update); });

        hubConnection.On(nameof(IDataHub.UploadSectionActiveChanged), (long? sectionId) =>
        {
            Logger.LogInformation("Received upload section active update");
            OnUploadSectionActiveChanged?.Invoke(sectionId);
        });

        hubConnection.On(nameof(IDataHub.UploadSectionsUpdated), () =>
        {
            Logger.LogInformation("Received upload sections list update");
            OnUploadSectionsUpdated?.Invoke();
        });

        hubConnection.On(nameof(IDataHub.UploadSectionUpdated), (long sectionId) =>
        {
            Logger.LogInformation("Received upload section update");
            OnUploadSectionUpdated?.Invoke(sectionId);
        });

        hubConnection.On(nameof(IDataHub.UploadSectionContentsUpdated), (long sectionId) =>
        {
            Logger.LogInformation("Received upload section contents update");
            OnUploadSectionContentsUpdated?.Invoke(sectionId);
        });

        hubConnection.On(nameof(IDataHub.TagUpdated), (long tagId) =>
        {
            Logger.LogInformation("Received single tag update");
            OnTagUpdated?.Invoke(tagId);
        });

        hubConnection.On(nameof(IDataHub.TagsUpdated), () =>
        {
            Logger.LogInformation("Received tags list update");
            OnTagsUpdated?.Invoke();
        });

        hubConnection.On(nameof(IDataHub.TagModifiersUpdated), () =>
        {
            Logger.LogInformation("Received tag modifiers update");
            OnTagModifiersUpdated?.Invoke();
        });

        hubConnection.On(nameof(IDataHub.MissingTagsUpdated), () => OnMissingTagsUpdated?.Invoke());
        hubConnection.On(nameof(IDataHub.RemoteScanEventRecorded), (RemoteScanEventDTO scanEvent) =>
            OnRemoteScanEventRecorded?.Invoke(scanEvent));
        hubConnection.On(nameof(IDataHub.RemoteScanEventsAcknowledged), (string? mainUrl, string? referrerUrl) =>
            OnRemoteScanEventsAcknowledged?.Invoke(mainUrl, referrerUrl));
        hubConnection.On(nameof(IDataHub.ScannedCollectionUpdated), (long id) =>
            OnScannedCollectionUpdated?.Invoke(id));
    }
}
