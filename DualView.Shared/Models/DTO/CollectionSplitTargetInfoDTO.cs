namespace DualView.Shared.Models.DTO;

/// <summary>
///   Info needed to preview how splitting media into a collection would affect it
/// </summary>
public class CollectionSplitTargetInfoDTO
{
    /// <summary>
    ///   Null when the collection doesn't exist yet
    /// </summary>
    public long? CollectionId { get; set; }

    public string Name { get; set; } = string.Empty;

    public int ImageGroupSize { get; set; } = 1;

    public int ItemCount { get; set; }

    public bool IsDeleted { get; set; }

    /// <summary>
    ///   Media in the collection being split that the target already contains
    /// </summary>
    public List<long> AlreadyContainedMediaIds { get; set; } = new();
}
