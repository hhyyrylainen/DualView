using DualView.Client.Services;
using DualView.Shared.Services;
using Microsoft.AspNetCore.Components;

namespace DualView.Client.Components;

/// <summary>
///   Base for pages and other components that show data from the server. Handles showing errors and listening to
///   updates.
/// </summary>
public abstract class LiveComponentBase : ComponentBase, IDisposable
{
    private bool subscribed;

    [Inject]
    protected IClientDatabaseService Database { get; set; } = null!;

    [Inject]
    protected IBackendAPI BackendAPI { get; set; } = null!;

    [Inject]
    protected ISignalRService SignalR { get; set; } = null!;

    [Inject]
    protected IDialogService Dialogs { get; set; } = null!;

    [Inject]
    protected NavigationManager Navigation { get; set; } = null!;

    protected bool Disposed { get; private set; }

    public override Task SetParametersAsync(ParameterView parameters)
    {
        if (!subscribed)
        {
            subscribed = true;
            SignalR.OnConnectionRestored += OnConnectionRestored;
            Subscribe();
        }

        return base.SetParametersAsync(parameters);
    }

    public void Dispose()
    {
        if (Disposed)
            return;

        Disposed = true;

        if (subscribed)
        {
            SignalR.OnConnectionRestored -= OnConnectionRestored;
            Unsubscribe();
        }

        OnDispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///   Add event listeners here. The handlers should use <see cref="RunInBackground"/>.
    /// </summary>
    protected virtual void Subscribe()
    {
    }

    /// <summary>
    ///   Remove all the listeners added in <see cref="Subscribe"/>
    /// </summary>
    protected virtual void Unsubscribe()
    {
    }

    protected virtual void OnDispose()
    {
    }

    /// <summary>
    ///   Called when the connection to the server works again. As updates may have been missed, everything that can
    ///   have changed should be loaded again here (without losing what the user is doing).
    /// </summary>
    protected virtual Task RefreshAsync()
    {
        return Task.CompletedTask;
    }

    /// <summary>
    ///   Runs an action the user started and shows an error if it fails
    /// </summary>
    /// <param name="errorTitle">Title of the error, for example "Failed to delete collection"</param>
    /// <param name="action">The action to run</param>
    /// <returns>True if successful</returns>
    protected async Task<bool> TryAsync(string errorTitle, Func<Task> action)
    {
        try
        {
            await action();
            return true;
        }
        catch (OperationCanceledException) when (Disposed)
        {
            return false;
        }
        catch (Exception e)
        {
            // Problems on a page that has already been left are not interesting
            if (!Disposed)
                Dialogs.ShowError(errorTitle, e);

            return false;
        }
    }

    /// <summary>
    ///   Checks if an address is the current page, for deciding whether to ask about losing unsaved changes. Opening and
    ///   closing the viewer only changes the end of the address.
    /// </summary>
    protected bool IsCurrentPage(string address)
    {
        return GetAddressWithoutFragment(address) == GetAddressWithoutFragment(Navigation.Uri);
    }

    /// <summary>
    ///   Runs an action that is not a response to an event of this component, for example in a SignalR event handler.
    ///   Can be called from anywhere. Updates the component afterward.
    /// </summary>
    protected void RunInBackground(string errorTitle, Func<Task> action)
    {
        _ = InvokeAsync(async () =>
        {
            if (Disposed)
                return;

            await TryAsync(errorTitle, action);

            if (!Disposed)
                StateHasChanged();
        });
    }

    private string GetAddressWithoutFragment(string address)
    {
        return Navigation.ToAbsoluteUri(address).GetLeftPart(UriPartial.Query);
    }

    private void OnConnectionRestored()
    {
        RunInBackground("Failed to refresh after reconnecting", RefreshAsync);
    }
}
