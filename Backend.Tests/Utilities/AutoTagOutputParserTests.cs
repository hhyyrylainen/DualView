using Backend.Utilities;

namespace Backend.Tests.Utilities;

public class AutoTagOutputParserTests
{
    [Fact]
    public void SplitRawTagCandidates_HandlesCommaSeparatedOutput()
    {
        var tags = AutoTagOutputParser.SplitRawTagCandidates("cat, blue sky, outdoor, Cat");

        Assert.Equal(["cat", "blue sky", "outdoor",], tags);
    }

    [Fact]
    public void SplitRawTagCandidates_StripsFormattingArtifactsAndThinkBlocks()
    {
        var raw = """
                  <think>
                  Let me inspect the image carefully.
                  </think>
                  ```text
                  Tags:
                  1. "sunset",
                  2) #mountains.
                  - *forest*
                  • blue_sky;
                  ```
                  """;

        var tags = AutoTagOutputParser.SplitRawTagCandidates(raw);

        Assert.Equal(["sunset", "mountains", "*forest*", "blue_sky",], tags);
    }

    [Fact]
    public void SplitRawTagCandidates_ReturnsEmptyForWhitespace()
    {
        Assert.Empty(AutoTagOutputParser.SplitRawTagCandidates("   \r\n  "));
        Assert.Empty(AutoTagOutputParser.SplitRawTagCandidates(null));
    }

    [Fact]
    public void BuildEffectivePrompt_WithoutExistingTags_ReturnsTrimmedBasePrompt()
    {
        var prompt = AutoTagOutputParser.BuildEffectivePrompt("  List tags only.  ", null);

        Assert.Equal("List tags only.", prompt);
    }

    [Fact]
    public void BuildEffectivePrompt_WithExistingTags_IncludesDeduplicatedExistingTags()
    {
        var prompt = AutoTagOutputParser.BuildEffectivePrompt("List tags only.",
            ["cat", " outdoor ", "CAT", "",]);

        Assert.Contains("List tags only.", prompt);
        Assert.Contains("cat, outdoor", prompt);
        Assert.Contains("additional", prompt, StringComparison.OrdinalIgnoreCase);
    }
}
