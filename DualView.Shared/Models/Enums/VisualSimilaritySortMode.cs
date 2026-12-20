namespace DualView.Shared.Models.Enums;

/// <summary>
///   How images are arranged when sorting by visual similarity
/// </summary>
public enum VisualSimilaritySortMode
{
    /// <summary>
    ///   The most similar images are placed next to each other as pairs
    /// </summary>
    Paired,

    /// <summary>
    ///   Similar images are collected into groups of any size, so a long sequence of similar images stays together
    /// </summary>
    Grouped,
}
