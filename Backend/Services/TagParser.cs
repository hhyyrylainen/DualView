using Backend.Models;

namespace Backend.Services;

public class TagParser : ITagParser
{
    private readonly IDatabaseService databaseService;

    public TagParser(IDatabaseService databaseService)
    {
        this.databaseService = databaseService;
    }

    public async Task<AppliedTag?> ParseTag(string tagString)
    {
        var str = tagString.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(str))
            return null;

        // 1. Exact match (Tags/Aliases)
        var existingTag = await databaseService.GetTagByNameOrAliasAsync(str);
        if (existingTag != null)
        {
            return new AppliedTag(existingTag.Id)
            {
                Tag = existingTag,
            };
        }

        // 2. Super aliases
        var expanded = await databaseService.GetTagSuperAliasAsync(str);
        if (!string.IsNullOrEmpty(expanded))
        {
            // Note: C++ recursive call. In C# we should probably handle multiple tags if super alias expands to multiple,
            // but AppliedTag is a single tag with modifiers.
            // Wait, C++ ParseTagFromString returns std::shared_ptr<AppliedTag>.
            // If it expands to multiple, how does it handle it?
            // "Parse the replacement tag" -> ParseTagFromString(expanded)
            return await ParseTag(expanded);
        }

        // 3. Modifiers
        var modifiedTag = await ParseTagWithOnlyModifiers(str);
        if (modifiedTag != null)
            return modifiedTag;

        // 4. Composites
        var composite = await ParseTagWithComposite(str);
        if (composite != null)
            return composite;

        // 5. Break rules
        var breakRule = await databaseService.GetTagBreakRuleByStrAsync(str);
        if (breakRule != null)
        {
            var applied = new AppliedTag(breakRule.ActualTagId)
            {
                Tag = await databaseService.GetTagAsync(breakRule.ActualTagId) ?? null!,
            };
            foreach (var mod in breakRule.Modifiers)
            {
                applied.Modifiers.Add(mod);
            }

            return applied;
        }

        // 6. Retry without a trailing 's' or ')'
        if (str.Length > 1 && str[^1] is 's' or ')')
        {
            return await ParseTag(str[..^1]);
        }

        return null;
    }

    public async Task<Dictionary<string, AppliedTag>> ParseTagsBatchAsync(IReadOnlyCollection<string> tagStrings,
        bool tryUnderscoreAsSpace = false)
    {
        var results = new Dictionary<string, AppliedTag>(StringComparer.OrdinalIgnoreCase);
        if (tagStrings.Count == 0)
            return results;

        var lookup = await databaseService.GetTagParseLookupDataAsync();
        var cache = new Dictionary<string, AppliedTag?>(StringComparer.Ordinal);
        var activeStrings = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawTag in tagStrings)
        {
            if (string.IsNullOrWhiteSpace(rawTag) || results.ContainsKey(rawTag))
                continue;

            var parsed = ParseTagFromLookup(rawTag, lookup, cache, activeStrings);
            if (parsed == null && tryUnderscoreAsSpace && rawTag.Contains('_'))
                parsed = ParseTagFromLookup(rawTag.Replace('_', ' '), lookup, cache, activeStrings);

            if (parsed != null)
                results[rawTag] = CloneAppliedTag(parsed);
        }

        return results;
    }

    public async Task<Tag?> FindTag(string name)
    {
        return await databaseService.GetTagByNameOrAliasAsync(name);
    }

    public async Task<List<string>> GetSuggestions(string tagString, int maxCount = 100)
    {
        var str = tagString.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(str))
            return [];

        var result = new List<string>();

        // Consume valid parts from the front to build a prefix
        var words = str.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var prefix = "";
        var currentPart = "";
        var tagAllowed = true;
        var modifierAllowed = true;

        var i = 0;
        while (i < words.Length)
        {
            var word = words[i];
            var nextPart = string.IsNullOrEmpty(currentPart) ? word : currentPart + " " + word;

            bool partIsValid = false;

            // Try to match nextPart as a tag, modifier, break rule, or super alias
            if (tagAllowed)
            {
                var tag = await databaseService.GetTagByNameOrAliasAsync(nextPart);
                if (tag != null)
                {
                    tagAllowed = false;
                    modifierAllowed = false;
                    partIsValid = true;
                }
            }

            if (!partIsValid && modifierAllowed)
            {
                var mod = await databaseService.GetTagModifierByNameAsync(nextPart);
                if (mod != null)
                {
                    modifierAllowed = false;
                    tagAllowed = true;
                    partIsValid = true;
                }
            }

            if (!partIsValid)
            {
                var rule = await databaseService.GetTagBreakRuleByStrAsync(nextPart);
                if (rule != null)
                {
                    modifierAllowed = false;
                    tagAllowed = true;
                    partIsValid = true;
                }
            }

            if (!partIsValid)
            {
                var expanded = await databaseService.GetTagSuperAliasAsync(nextPart);
                if (!string.IsNullOrEmpty(expanded))
                {
                    modifierAllowed = false;
                    tagAllowed = true;
                    partIsValid = true;
                }
            }

            if (partIsValid)
            {
                prefix = string.IsNullOrEmpty(prefix) ? nextPart : prefix + " " + nextPart;
                currentPart = "";
                // If we found a valid part, we might want to check for combines, but for now we just continue
            }
            else
            {
                currentPart = nextPart;
            }

            i++;
        }

        if (!string.IsNullOrEmpty(prefix))
            prefix += " ";

        // currentPart now contains the unparsed tail
        if (string.IsNullOrEmpty(currentPart))
        {
            // The whole string was valid
            try
            {
                var parsed = await ParseTag(str);
                if (parsed != null)
                    result.Add(str);
            }
            catch
            {
                // Not actually a tag
            }

            // Also get longer tags that start with the same thing
            var matches = await RetrieveTagsMatching(str);
            foreach (var m in matches)
                result.Add(m);
        }
        else
        {
            // Find suggestions for the unparsed part
            var matches = await RetrieveTagsMatching(currentPart);
            foreach (var m in matches)
            {
                result.Add(prefix + m);
            }

            // Handles combines (multi-word logic)
            // If the first word of currentPart didn't match anything, try finding suggestions for the rest
            var spaceIndex = currentPart.IndexOf(' ');
            if (spaceIndex != -1)
            {
                var tail = currentPart[(spaceIndex + 1)..];
                var tailPrefix = prefix + currentPart[..(spaceIndex + 1)];
                var tailSuggestions = await GetSuggestions(tail, maxCount);
                foreach (var s in tailSuggestions)
                {
                    result.Add(tailPrefix + s);
                }
            }
        }

        // Sort and deduplicate. Prefer an exact match, then suggestions that start with the
        // complete search text, before suggestions that only contain it.
        return result.Distinct()
            .OrderBy(s => GetSuggestionMatchRank(s, str))
            .ThenBy(s => s.Length)
            .ThenBy(s => s, StringComparer.Ordinal)
            .Take(maxCount)
            .ToList();
    }

    private static int GetSuggestionMatchRank(string suggestion, string search)
    {
        if (suggestion.Equals(search, StringComparison.Ordinal))
            return 0;

        if (suggestion.StartsWith(search, StringComparison.Ordinal))
            return 1;

        return 2;
    }

    private async Task<List<string>> RetrieveTagsMatching(string str)
    {
        var result = new List<string>();
        result.AddRange(await databaseService.SelectTagNamesWildcardAsync(str));
        result.AddRange(await databaseService.SelectTagAliasesWildcardAsync(str));
        result.AddRange(await databaseService.SelectTagModifierNamesWildcardAsync(str));
        result.AddRange(await databaseService.SelectTagBreakRulesByStrWildcardAsync(str));
        result.AddRange(await databaseService.SelectTagSuperAliasWildcardAsync(str));
        return result;
    }

    private async Task<AppliedTag?> ParseTagWithOnlyModifiers(string str)
    {
        var words = str.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            return null;

        // Try to find a tag in the words
        for (var tagStart = 1; tagStart < words.Length; ++tagStart)
        {
            // Let's try matching the suffix as a tag and the prefix as modifiers
            var tagCandidate = string.Join(' ', words.Skip(tagStart));
            var tag = await databaseService.GetTagByNameOrAliasAsync(tagCandidate);

            if (tag != null)
            {
                var modifiers = await ParseModifierSequenceAsync(words, 0, tagStart);
                if (modifiers != null)
                {
                    var applied = new AppliedTag(tag.Id)
                    {
                        Tag = tag,
                    };
                    foreach (var mod in modifiers)
                        applied.Modifiers.Add(mod);
                    return applied;
                }
            }

            // Also try prefix as tag and suffix as modifiers
            var tagEnd = tagStart + 1;
            tagCandidate = string.Join(' ', words.Take(tagEnd));
            tag = await databaseService.GetTagByNameOrAliasAsync(tagCandidate);

            if (tag != null)
            {
                var modifiers = await ParseModifierSequenceAsync(words, tagEnd, words.Length - tagEnd);
                if (modifiers != null)
                {
                    var applied = new AppliedTag(tag.Id)
                    {
                        Tag = tag,
                    };
                    foreach (var mod in modifiers)
                        applied.Modifiers.Add(mod);
                    return applied;
                }
            }
        }

        return null;
    }

    private async Task<List<TagModifier>?> ParseModifierSequenceAsync(IReadOnlyList<string> words, int start,
        int count)
    {
        if (count == 0)
            return [];

        for (var modifierWordCount = count; modifierWordCount > 0; --modifierWordCount)
        {
            var modifierName = string.Join(' ', words.Skip(start).Take(modifierWordCount));
            var modifier = await databaseService.GetTagModifierByNameAsync(modifierName);
            if (modifier == null)
                continue;

            var remainingModifiers = await ParseModifierSequenceAsync(words, start + modifierWordCount,
                count - modifierWordCount);
            if (remainingModifiers == null)
                continue;

            remainingModifiers.Insert(0, modifier);
            return remainingModifiers;
        }

        return null;
    }

    private async Task<AppliedTag?> ParseTagWithComposite(string str)
    {
        var words = str.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 3)
            return null;

        for (int i = 1; i < words.Length - 1; ++i)
        {
            var leftStr = string.Join(' ', words.Take(i));
            var rightStr = string.Join(' ', words.Skip(i + 1));
            var middle = words[i];

            var left = await ParseTag(leftStr);
            if (left == null) continue;

            var right = await ParseTag(rightStr);
            if (right == null) continue;

            // Combine
            left.CombinedWith = right;
            // but we might need to save 'right' first or handle it differently.
            // In C++: parsedleft->SetCombineWith(middle, parsedright);

            // Wait, AppliedTag in C# has CombinedWithId and CombineWord.
            // But we don't have the ID for 'right' yet as it's not saved.

            // For now, let's just return left and hope the caller handles saving.
            // Actually, we might need a way to return a composite object that isn't fully saved.

            left.CombineWord = middle;
            return left;
        }

        return null;
    }

    private static AppliedTag? ParseTagFromLookup(string tagString, TagParseLookupData lookup,
        Dictionary<string, AppliedTag?> cache, HashSet<string> activeStrings)
    {
        var str = tagString.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(str))
            return null;

        if (cache.TryGetValue(str, out var cached))
            return cached;

        if (!activeStrings.Add(str))
            return null;

        try
        {
            AppliedTag? result = null;

            // 1. Exact match (Tags/Aliases)
            if (lookup.TagsByNameOrAlias.TryGetValue(str, out var existingTag))
            {
                result = new AppliedTag(existingTag.Id)
                {
                    Tag = existingTag,
                };
            }
            // 2. Super aliases
            else if (lookup.SuperAliasesByAlias.TryGetValue(str, out var expanded) &&
                     !string.IsNullOrEmpty(expanded))
            {
                result = ParseTagFromLookup(expanded, lookup, cache, activeStrings);
            }
            else
            {
                // 3. Modifiers
                result = ParseTagWithOnlyModifiersFromLookup(str, lookup);

                // 4. Composites
                result ??= ParseTagWithCompositeFromLookup(str, lookup, cache, activeStrings);

                // 5. Break rules
                if (result == null && lookup.BreakRulesByString.TryGetValue(str, out var breakRule))
                {
                    lookup.TagsById.TryGetValue(breakRule.ActualTagId, out var actualTag);
                    var applied = new AppliedTag(breakRule.ActualTagId)
                    {
                        Tag = actualTag ?? breakRule.ActualTag,
                    };
                    foreach (var mod in breakRule.Modifiers)
                        applied.Modifiers.Add(mod);

                    result = applied;
                }

                // 6. Retry without a trailing 's' or ')'
                if (result == null && str.Length > 1 && str[^1] is 's' or ')')
                {
                    result = ParseTagFromLookup(str[..^1], lookup, cache, activeStrings);
                }
            }

            cache[str] = result;
            return result;
        }
        finally
        {
            activeStrings.Remove(str);
        }
    }

    private static AppliedTag? ParseTagWithOnlyModifiersFromLookup(string str, TagParseLookupData lookup)
    {
        var words = str.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
            return null;

        for (var tagStart = 1; tagStart < words.Length; ++tagStart)
        {
            // Suffix as tag, prefix as modifiers
            var tagCandidate = JoinWords(words, tagStart, words.Length - tagStart);
            if (lookup.TagsByNameOrAlias.TryGetValue(tagCandidate, out var tag))
            {
                var modifiers = ParseModifierSequenceFromLookup(words, 0, tagStart, lookup);
                if (modifiers != null)
                {
                    var applied = new AppliedTag(tag.Id)
                    {
                        Tag = tag,
                    };
                    foreach (var mod in modifiers)
                        applied.Modifiers.Add(mod);

                    return applied;
                }
            }

            // Prefix as tag, suffix as modifiers
            var tagEnd = tagStart + 1;
            tagCandidate = JoinWords(words, 0, tagEnd);
            if (lookup.TagsByNameOrAlias.TryGetValue(tagCandidate, out tag))
            {
                var modifiers = ParseModifierSequenceFromLookup(words, tagEnd, words.Length - tagEnd, lookup);
                if (modifiers != null)
                {
                    var applied = new AppliedTag(tag.Id)
                    {
                        Tag = tag,
                    };
                    foreach (var mod in modifiers)
                        applied.Modifiers.Add(mod);

                    return applied;
                }
            }
        }

        return null;
    }

    private static List<TagModifier>? ParseModifierSequenceFromLookup(string[] words, int start, int count,
        TagParseLookupData lookup)
    {
        if (count == 0)
            return [];

        for (var modifierWordCount = count; modifierWordCount > 0; --modifierWordCount)
        {
            var modifierName = JoinWords(words, start, modifierWordCount);
            if (!lookup.ModifiersByName.TryGetValue(modifierName, out var modifier))
                continue;

            var remainingModifiers = ParseModifierSequenceFromLookup(words, start + modifierWordCount,
                count - modifierWordCount, lookup);
            if (remainingModifiers == null)
                continue;

            remainingModifiers.Insert(0, modifier);
            return remainingModifiers;
        }

        return null;
    }

    private static AppliedTag? ParseTagWithCompositeFromLookup(string str, TagParseLookupData lookup,
        Dictionary<string, AppliedTag?> cache, HashSet<string> activeStrings)
    {
        var words = str.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 3)
            return null;

        for (var i = 1; i < words.Length - 1; ++i)
        {
            var leftStr = JoinWords(words, 0, i);
            var rightStr = JoinWords(words, i + 1, words.Length - i - 1);
            var middle = words[i];

            var left = ParseTagFromLookup(leftStr, lookup, cache, activeStrings);
            if (left == null)
                continue;

            var right = ParseTagFromLookup(rightStr, lookup, cache, activeStrings);
            if (right == null)
                continue;

            var combined = CloneAppliedTag(left);
            combined.CombinedWith = CloneAppliedTag(right);
            combined.CombineWord = middle;
            return combined;
        }

        return null;
    }

    private static string JoinWords(string[] words, int start, int count)
    {
        return count == 1 ? words[start] : string.Join(' ', words, start, count);
    }

    private static AppliedTag CloneAppliedTag(AppliedTag source)
    {
        var clone = new AppliedTag(source.TagId)
        {
            Id = source.Id,
            Tag = source.Tag,
            CombinedWithId = source.CombinedWithId,
            CombineWord = source.CombineWord,
            CombinedWith = source.CombinedWith != null ? CloneAppliedTag(source.CombinedWith) : null,
        };

        foreach (var modifier in source.Modifiers)
            clone.Modifiers.Add(modifier);

        return clone;
    }
}
