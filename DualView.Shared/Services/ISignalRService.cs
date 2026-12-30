using DualView.Shared.Models;
using DualView.Shared.Models.DTO;

namespace DualView.Shared.Services;

public interface ISignalRService
{
    // Events that components can subscribe to
    public event Action? OnAppSettingsUpdated;

    public event Action? OnMediaFoldersUpdated;
    public event Action<long>? OnMediaFolderContentsUpdated;

    public event Action<long>? OnMediaUpdated;

    public event Action<long>? OnCollectionUpdated;
    public event Action<long>? OnCollectionContentsUpdated;

    public event Action<OperationStatusUpdate>? OnBackgroundOperationStatusUpdate;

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

    // True = Connected, False = Disconnected
    public event Action<bool>? OnConnectionStatusChanged;

    /// <summary>
    ///   Triggered when the connection works again after a problem. Any number of updates may have been missed so
    ///   already loaded data should be refreshed.
    /// </summary>
    public event Action? OnConnectionRestored;

    public bool IsConnected { get; }

    public Task StartConnectionAsync();
}
