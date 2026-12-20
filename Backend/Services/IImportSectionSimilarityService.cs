using DualView.Shared.Models.Enums;

namespace Backend.Services;

public interface IImportSectionSimilarityService
{
    public Task<long> StartSortByVisualSimilarity(long sectionId, VisualSimilaritySortMode mode);
}
