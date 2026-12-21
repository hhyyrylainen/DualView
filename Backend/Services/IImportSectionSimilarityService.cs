using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;

namespace Backend.Services;

public interface IImportSectionSimilarityService
{
    public Task<long> StartSortByVisualSimilarity(long sectionId, VisualSimilaritySortMode mode);

    /// <summary>
    ///   Gets the groups created by the latest visual similarity sort of a section (since the server started)
    /// </summary>
    /// <param name="sectionId">The section to get groups for</param>
    /// <returns>The groups or null if the section hasn't been sorted</returns>
    public VisualSimilarityGroupsDTO? GetLastSimilarityGroups(long sectionId);
}
