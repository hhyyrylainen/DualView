using Microsoft.AspNetCore.Components;

namespace DualView.Client.Components.Import;

/// <summary>
///   Base for the tabs of the importer page. All of the tabs exist all the time while the page is open.
/// </summary>
public abstract class ImporterTabBase : LiveComponentBase
{
    /// <summary>
    ///   False while another tab is shown
    /// </summary>
    [Parameter]
    public bool Active { get; set; }

    /// <summary>
    ///   Changes the title of the tab, for example to add a count to it
    /// </summary>
    [Parameter]
    public EventCallback<string> OnTitleChanged { get; set; }
}
