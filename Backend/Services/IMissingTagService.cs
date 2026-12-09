using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;

namespace Backend.Services;

public interface IMissingTagService
{
    public Task ReportTagAsync(string tag, MissingTagTarget target, long targetId);
    public Task<List<MissingTagDTO>> GetMissingTagsAsync();
    public Task IgnoreTagAsync(string tag);
    public Task ClearCurrentDetectionsAsync();
    public Task ResetIgnoredTagsAsync();

    /// <summary>
    ///   Creates a tag of a common kind from a missing tag name with no further input needed
    /// </summary>
    /// <exception cref="ArgumentException">If the name is not valid for the type or an implied tag is missing</exception>
    /// <exception cref="InvalidOperationException">If the name conflicts with an existing tag or alias</exception>
    public Task QuickCreateTagAsync(string tag, QuickTagType type);
}
