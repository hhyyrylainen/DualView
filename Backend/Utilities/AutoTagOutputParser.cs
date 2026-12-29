using System.Text.RegularExpressions;

namespace Backend.Utilities;

/// <summary>
///   Utilities for building prompts and extracting raw tag candidates from AI model text output.
/// </summary>
public static partial class AutoTagOutputParser
{
    private static readonly string[] LeadingLabels =
    [
        "additional tags:",
        "suggested tags:",
        "image tags:",
        "new tags:",
        "output:",
        "tags:",
    ];

    /// <summary>
    ///   Combines the base tagging prompt with existing tags on an image when re-tagging or appending tags.
    /// </summary>
    public static string BuildEffectivePrompt(string basePrompt, IReadOnlyCollection<string>? existingTags)
    {
        var trimmedPrompt = basePrompt.Trim();
        if (existingTags == null || existingTags.Count == 0)
            return trimmedPrompt;

        var cleanedExisting = existingTags
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (cleanedExisting.Count == 0)
            return trimmedPrompt;

        return $"{trimmedPrompt}\n\nExisting tags already on this image: {string.Join(", ", cleanedExisting)}\n" +
               "Only output additional relevant tags that are not already in the existing tags list.";
    }

    /// <summary>
    ///   Splits raw AI model output into cleaned, deduplicated tag candidate strings.
    /// </summary>
    public static List<string> SplitRawTagCandidates(string? rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
            return [];

        // Strip reasoning blocks (e.g. <think>...</think>) if a reasoning model emits them
        var cleaned = ThinkBlockRegex().Replace(rawOutput, string.Empty);

        // Strip markdown code fence lines while keeping their inner contents
        cleaned = CodeFenceRegex().Replace(cleaned, string.Empty);

        var lines = cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in lines)
        {
            var line = StripLeadingLabel(rawLine.Trim());
            if (line.Length == 0)
                continue;

            var parts = line.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawPart in parts)
            {
                var candidate = CleanTagToken(rawPart);
                if (candidate.Length == 0)
                    continue;

                if (seen.Add(candidate))
                    result.Add(candidate);
            }
        }

        return result;
    }

    private static string StripLeadingLabel(string line)
    {
        foreach (var label in LeadingLabels)
        {
            if (line.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                return line[label.Length..].Trim();
        }

        return line;
    }

    private static string CleanTagToken(string rawToken)
    {
        var token = rawToken.Trim();
        if (token.Length == 0)
            return string.Empty;

        // Strip leading bullet or list number markers (e.g. "- ", "* ", "• ", "1. ", "2) ")
        token = LeadingListMarkerRegex().Replace(token, string.Empty).Trim();

        // Strip leading label if it appeared inline after a separator
        token = StripLeadingLabel(token);

        // Strip surrounding quotes/backticks
        while (token.Length >= 2 &&
               ((token[0] == '"' && token[^1] == '"') ||
                (token[0] == '\'' && token[^1] == '\'') ||
                (token[0] == '`' && token[^1] == '`')))
        {
            token = token[1..^1].Trim();
        }

        // Strip leading hashtag(s)
        token = token.TrimStart('#').Trim();

        // Strip trailing sentence punctuation
        token = token.TrimEnd('.', '!', ':', ';').Trim();

        // Normalize internal whitespace
        token = WhitespaceRegex().Replace(token, " ");

        return token;
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"^\s*```[^\r\n]*$", RegexOptions.Multiline)]
    private static partial Regex CodeFenceRegex();

    [GeneratedRegex(@"^(?:[-*•]+|\d+[.)])\s*")]
    private static partial Regex LeadingListMarkerRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
