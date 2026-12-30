namespace Backend.Models;

/// <summary>
///   In-memory snapshot of tag parsing tables used for high-throughput batch tag parsing.
/// </summary>
public sealed class TagParseLookupData
{
    public TagParseLookupData(
        Dictionary<long, Tag> tagsById,
        Dictionary<string, Tag> tagsByNameOrAlias,
        Dictionary<string, TagModifier> modifiersByName,
        Dictionary<string, string> superAliasesByAlias,
        Dictionary<string, TagBreakRule> breakRulesByString)
    {
        TagsById = tagsById;
        TagsByNameOrAlias = tagsByNameOrAlias;
        ModifiersByName = modifiersByName;
        SuperAliasesByAlias = superAliasesByAlias;
        BreakRulesByString = breakRulesByString;
    }

    public Dictionary<long, Tag> TagsById { get; }
    public Dictionary<string, Tag> TagsByNameOrAlias { get; }
    public Dictionary<string, TagModifier> ModifiersByName { get; }
    public Dictionary<string, string> SuperAliasesByAlias { get; }
    public Dictionary<string, TagBreakRule> BreakRulesByString { get; }
}
