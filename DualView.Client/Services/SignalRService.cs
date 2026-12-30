using DualView.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.SignalR.Client;

namespace DualView.Client.Services;

public class SignalRService : SignalRServiceBase, IAsyncDisposable
{
    private readonly HubConnection hubConnection;

    private bool connectionWanted;

    /// <summary>
    ///   Set while trying to connect
    /// </summary>
    private CancellationTokenSource? connectCancellation;

    private Task connectTask = Task.CompletedTask;

    /// <summary>
    ///   True when there may be updates that were not received
    /// </summary>
    private bool missedUpdates;

    public override event Action<bool>? OnConnectionStatusChanged;

    /// <summary>
    ///   The server wants an importer to be shown. The parameter needs to be given to
    ///   <see cref="ReportImporterShownAsync"/> if one is.
    /// </summary>
    public event Action<Guid>? OnShowImporter;

    public SignalRService(ILogger<SignalRService> logger, NavigationManager navManager) : base(logger)
    {
        hubConnection = new HubConnectionBuilder()
            .WithUrl(navManager.ToAbsoluteUri("/hubs/runner"))
            .WithAutomaticReconnect(new RetryPolicy())
            .Build();

        // Register listeners specified in the interface
        RegisterBaseListeners(hubConnection);

        hubConnection.On(nameof(IDataHub.ShowImporter), (Guid requestId) => OnShowImporter?.Invoke(requestId));

        // Life cycle events

        hubConnection.Reconnecting += _ =>
        {
            // This is just information level as we don't want to send this to the server
            Logger.LogInformation("Connection lost. Reconnecting...");
            ReportDisconnected();
            return Task.CompletedTask;
        };

        hubConnection.Reconnected += _ =>
        {
            Logger.LogInformation("Connection re-established");
            ReportConnected();
            return Task.CompletedTask;
        };

        hubConnection.Closed += error =>
        {
            Logger.LogInformation(error, "Connection closed");
            ReportDisconnected();

            // The automatic reconnection doesn't handle all cases
            if (connectionWanted)
                _ = StartConnectionAsync();

            return Task.CompletedTask;
        };
    }

    public override bool IsConnected => hubConnection.State == HubConnectionState.Connected;

    /// <summary>
    ///   Connects to the server. If that doesn't work, this keeps retrying until <see cref="StopConnectionAsync"/>.
    /// </summary>
    public override Task StartConnectionAsync()
    {
        connectionWanted = true;

        // Already trying to connect
        if (connectCancellation != null)
            return Task.CompletedTask;

        connectCancellation = new CancellationTokenSource();
        connectTask = ConnectAsync(connectTask, connectCancellation);
        return connectTask;
    }

    public async Task StopConnectionAsync()
    {
        connectionWanted = false;
        CancelConnecting();
        await hubConnection.StopAsync();
    }

    public Task ReportImporterShownAsync(Guid requestId)
    {
        return hubConnection.InvokeAsync("ImporterShown", requestId);
    }

    public async ValueTask DisposeAsync()
    {
        connectionWanted = false;
        CancelConnecting();
        await hubConnection.DisposeAsync();
    }

    private async Task ConnectAsync(Task previousAttempt, CancellationTokenSource cancellation)
    {
        try
        {
            // A canceled attempt may still be using the connection
            await previousAttempt;

            for (var attempt = 0; hubConnection.State == HubConnectionState.Disconnected; ++attempt)
            {
                cancellation.Token.ThrowIfCancellationRequested();

                try
                {
                    await hubConnection.StartAsync(cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    ReportConnected();
                    return;
                }
                catch (Exception e) when (!cancellation.IsCancellationRequested)
                {
                    Logger.LogInformation(e, "Error starting SignalR connection");
                    ReportDisconnected();
                }

                await Task.Delay(RetryPolicy.GetDelay(attempt), cancellation.Token);
            }
        }
        catch (Exception e) when (cancellation.IsCancellationRequested)
        {
            Logger.LogDebug(e, "Connecting was canceled");
        }
        finally
        {
            // This has already been replaced if connecting was canceled and started again
            if (connectCancellation == cancellation)
                connectCancellation = null;
        }
    }

    private void CancelConnecting()
    {
        var cancellation = connectCancellation;
        connectCancellation = null;
        cancellation?.Cancel();
    }

    private void ReportDisconnected()
    {
        missedUpdates = true;
        NotifyListeners(OnConnectionStatusChanged, l => l(false));
    }

    private void ReportConnected()
    {
        NotifyListeners(OnConnectionStatusChanged, l => l(true));

        if (!missedUpdates)
            return;

        missedUpdates = false;
        NotifyConnectionRestored();
    }

    private class RetryPolicy : IRetryPolicy
    {
        public static TimeSpan GetDelay(long previousRetries)
        {
            return previousRetries switch
            {
                // Try every few seconds at first
                < 5 => TimeSpan.FromSeconds(2),
                < 30 => TimeSpan.FromSeconds(15),

                // Then infinitely retry once per minute
                _ => TimeSpan.FromMinutes(1),
            };
        }

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            return GetDelay(retryContext.PreviousRetryCount);
        }
    }
}
