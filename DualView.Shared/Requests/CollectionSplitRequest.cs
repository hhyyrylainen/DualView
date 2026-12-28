namespace DualView.Shared.Requests;

/// <summary>
///   Moves media from one collection to multiple other collections in a single operation
/// </summary>
public sealed class CollectionSplitRequest
{
    public List<CollectionSplitTarget> Targets { get; set; } = new();
}

public sealed class CollectionSplitTarget
{
    /// <summary>
    ///   ID of an existing collection to move to. If null, then <see cref="CollectionName"/> is used instead.
    /// </summary>
    public long? CollectionId { get; set; }

    /// <summary>
    ///   Name of the collection to move to when no ID is known. Created if it doesn't exist.
    /// </summary>
    public string? CollectionName { get; set; }

    /// <summary>
    ///   Media to move, in the order they should be appended to the target collection
    /// </summary>
    public List<long> MediaIds { get; set; } = new();
}
