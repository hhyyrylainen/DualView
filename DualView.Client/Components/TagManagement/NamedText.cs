namespace DualView.Client.Components.TagManagement;

/// <summary>
///   Something that only has a name and a longer text: a modifier with its description or a super alias with its
///   expansion
/// </summary>
public record NamedText(string Name, string Text)
{
    public static readonly NamedText Empty = new(string.Empty, string.Empty);
}

/// <param name="Key">Identifies this in the page address</param>
/// <param name="Data">The editable data</param>
public record NamedTextItem(string Key, NamedText Data);
