using DualView.Client.Components.Viewer;
using DualView.Client.Models;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace DualView.Client.Services;

/// <summary>
///   Shows the media viewer on top of the current page. Going back in the browser closes it.
/// </summary>
/// <remarks>
///   <para>
///     Use this when the viewer needs to work together with the page, for example to change the selection. Otherwise,
///     link to the address from <see cref="GetPageUrl"/>.
///   </para>
/// </remarks>
public sealed class ViewerService : IDisposable
{
    private const string AddressEnd = "#viewer";

    private readonly IDialogService dialogs;
    private readonly NavigationManager navigation;
    private readonly ScriptModule historyScript;

    private DialogReference? openViewer;

    public ViewerService(IDialogService dialogs, NavigationManager navigation, ScriptLoader scripts)
    {
        this.dialogs = dialogs;
        this.navigation = navigation;
        historyScript = scripts.Get("./js/history.js");
        navigation.LocationChanged += OnLocationChanged;
    }

    private bool AddressHasViewer => navigation.Uri.EndsWith(AddressEnd, StringComparison.Ordinal);

    /// <summary>
    ///   Address of the viewer page for media on the server
    /// </summary>
    /// <param name="mediaId">Media to show</param>
    /// <param name="collectionId">Collection to browse, if any</param>
    public static string GetPageUrl(long mediaId, long? collectionId = null)
    {
        return collectionId == null ? $"view/{mediaId}" : $"view/{mediaId}?collection={collectionId}";
    }

    public void Show(MediaItem item, IMediaBrowse? browse = null)
    {
        if (openViewer is { IsClosed: false })
            return;

        var viewer = dialogs.Show<ViewerDialog>(item.Name, new Dictionary<string, object?>
        {
            [nameof(ViewerDialog.Item)] = item,
            [nameof(ViewerDialog.Browse)] = browse,
        }, DialogSize.FullScreen);

        openViewer = viewer;
        navigation.NavigateTo(navigation.Uri.Split('#')[0] + AddressEnd);
        _ = HandleClosing(viewer);
    }

    /// <summary>
    ///   Needs to be called when the app starts. The address may still have the viewer after reloading the page or going
    ///   forward in the browser.
    /// </summary>
    public void CleanAddress()
    {
        _ = historyScript.InvokeVoidAsync("cleanAddress", AddressEnd);

        if (AddressHasViewer && openViewer is not { IsClosed: false })
            navigation.NavigateTo(navigation.Uri[..^AddressEnd.Length], replace: true);
    }

    public void Dispose()
    {
        navigation.LocationChanged -= OnLocationChanged;
    }

    private async Task HandleClosing(DialogReference viewer)
    {
        await viewer.Result;

        // Blazor doesn't update the address here when only the end of it changes, so this needs to be checked in the
        // browser. If this was closed by going back, then the address has already changed.
        await historyScript.InvokeVoidAsync("goBackFrom", AddressEnd);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs e)
    {
        if (!AddressHasViewer)
            openViewer?.Close();
    }
}
