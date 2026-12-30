namespace DualView.Client.Components.TagManagement;

/// <summary>
///   What a tab of the tag manager shows. This is stored in the page address.
/// </summary>
/// <param name="Search">Text to search for</param>
/// <param name="Selected">Identifies the item that is being edited</param>
public record PanelLocation(string? Search, string? Selected);
