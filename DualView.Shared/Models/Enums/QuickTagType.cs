namespace DualView.Shared.Models.Enums;

/// <summary>
///   Types of tags that can be quickly created from a missing tag with no further user input
/// </summary>
public enum QuickTagType
{
    /// <summary>
    ///   Creates a meta tag with "artist" as the description
    /// </summary>
    Artist,

    /// <summary>
    ///   Creates a character tag from a name like "name (series)" that implies the series tag
    /// </summary>
    Character,
}
