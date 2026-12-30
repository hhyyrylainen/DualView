using DualView.Shared.Models.Enums;

namespace DualView.Client.Components.TagManagement;

/// <summary>
///   Contents of the fields for creating or editing a tag
/// </summary>
/// <param name="Aliases">Aliases, one per line</param>
/// <param name="Implies">Implied tags, one per line</param>
public record TagFormData(string Name, TagCategory Category, string Description, string Aliases, string Implies)
{
    public static readonly TagFormData Empty = new(string.Empty, TagCategory.DescribeCharacterObject, string.Empty,
        string.Empty, string.Empty);

    public List<string> ParseAliases()
    {
        return SplitLines(Aliases).Select(a => a.ToLowerInvariant()).Distinct().ToList();
    }

    public string[] GetImpliedTexts()
    {
        return SplitLines(Implies);
    }

    private static string[] SplitLines(string text)
    {
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
