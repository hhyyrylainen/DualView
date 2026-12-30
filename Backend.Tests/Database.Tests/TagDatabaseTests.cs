using Backend.Database;
using Backend.Models;
using Backend.Services;
using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using DualView.Shared.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Backend.Tests.Database.Tests;

public class TagDatabaseTests
{
    private readonly IEntityUpdateNotifier updateNotifier = Substitute.For<IEntityUpdateNotifier>();
    private readonly ILogger<DatabaseService> logger = Substitute.For<ILogger<DatabaseService>>();
    private readonly IAppEvents appEvents = Substitute.For<IAppEvents>();
    private readonly IDataFolderService dataFolderService = Substitute.For<IDataFolderService>();
    private readonly IMediaProcessingService mediaProcessingService = Substitute.For<IMediaProcessingService>();

    private AppDbContext CreateDbContext()
    {
        return SqliteTestHelpers.CreateContext();
    }

    [Fact]
    public async Task CreateTag_EnforcesLowercase()
    {
        // Arrange
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        // Act
        var tagId = await service.CreateTagAsync("TestTag", TagCategory.DescribeCharacterObject);

        // Assert
        var tag = await context.Tags.FindAsync([tagId], TestContext.Current.CancellationToken);
        Assert.NotNull(tag);
        Assert.Equal("testtag", tag.Name);
    }

    [Fact]
    public async Task CreateTagWithDetails_SavesDescriptionAndImplies()
    {
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);
        var seriesId = await service.CreateTagAsync("alice in wonderland", TagCategory.SeriesUniverse);

        var tagId = await service.CreateTagWithDetailsAsync("Alice (Alice in Wonderland)",
            TagCategory.CharacterPerson, "a description", [seriesId]);

        var tag = await context.Tags.FindAsync([tagId], TestContext.Current.CancellationToken);
        Assert.NotNull(tag);
        Assert.Equal("alice (alice in wonderland)", tag.Name);
        Assert.Equal("a description", tag.Description);
        Assert.Equal(TagCategory.CharacterPerson, tag.Category);
        var implies = await service.GetTagImpliesAsync(tagId);
        Assert.Equal(seriesId, Assert.Single(implies).Id);
        appEvents.Received(1).NotifyTagCreated("alice (alice in wonderland)", tagId);
    }

    [Fact]
    public async Task CreateTagWithDetails_RejectsConflicts()
    {
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);
        var existingId = await service.CreateTagAsync("existing", TagCategory.Meta);
        await service.CreateTagAliasAsync(existingId, "existing alias");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTagWithDetailsAsync("existing", TagCategory.Meta, "artist", []));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTagWithDetailsAsync("existing alias", TagCategory.Meta, "artist", []));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateTagWithDetailsAsync("new tag", TagCategory.CharacterPerson, null, [existingId + 100]));
        Assert.Null(await service.GetTagByNameAsync("new tag"));
    }

    [Fact]
    public async Task CreateAndUpdateTag_DisallowCommas()
    {
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CreateTagAsync("tag,withcomma", TagCategory.DescribeCharacterObject));

        var tagId = await service.CreateTagAsync("validtag", TagCategory.DescribeCharacterObject);
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateTagAsync(tagId, "tag,withcomma",
            null, null, null));
    }

    [Fact]
    public async Task CreateAndUpdateTagModifier_DisallowCommas()
    {
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateTagModifierAsync("modifier,withcomma"));

        var modifierId = await service.CreateTagModifierAsync("validmodifier");
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateTagModifierAsync(modifierId,
            "modifier,withcomma", null));
    }

    [Fact]
    public async Task CreateTagAlias_DisallowsCommas()
    {
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);
        var tagId = await service.CreateTagAsync("validtag", TagCategory.DescribeCharacterObject);

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateTagAliasAsync(tagId, "alias,withcomma"));
    }

    [Fact]
    public async Task SearchTagsWildcard_ReturnsMatchingTags()
    {
        // Arrange
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        await service.CreateTagAsync("Apple", TagCategory.DescribeCharacterObject);
        await service.CreateTagAsync("Apple Pie", TagCategory.DescribeCharacterObject);
        await service.CreateTagAsync("Banana", TagCategory.DescribeCharacterObject);
        await service.CreateTagAsync("Cherry", TagCategory.DescribeCharacterObject);
        await service.CreateTagAsync("Pineapple", TagCategory.DescribeCharacterObject);
        await service.CreateTagAsync("Zapple", TagCategory.DescribeCharacterObject);

        // Act
        var results = await service.SearchTagsWildcardAsync("apple");

        // Assert
        Assert.Equal(["apple", "apple pie", "zapple", "pineapple"], results.Select(tag => tag.Name));
    }

    [Fact]
    public async Task SearchTagsWildcard_ReturnsTagsMatchingAliases()
    {
        // Arrange
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        var tagId = await service.CreateTagAsync("Apple", TagCategory.DescribeCharacterObject);
        await service.CreateTagAliasAsync(tagId, "Malus domestica");

        // Act
        var results = await service.SearchTagsWildcardAsync("domestica");

        // Assert
        var result = Assert.Single(results);
        Assert.Equal(tagId, result.Id);
        Assert.Equal("apple", result.Name);
    }

    [Fact]
    public async Task GetTagByName_IsCaseInsensitive()
    {
        // Arrange
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        await service.CreateTagAsync("TestTag", TagCategory.DescribeCharacterObject);

        // Act
        var tag = await service.GetTagByNameAsync("TESTTAG");

        // Assert
        Assert.NotNull(tag);
        Assert.Equal("testtag", tag.Name);
    }

    [Fact]
    public async Task CreateTagAlias_EnforcesLowercase()
    {
        // Arrange
        using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);

        var tagId = await service.CreateTagAsync("Test", TagCategory.DescribeCharacterObject);

        // Act
        await service.CreateTagAliasAsync(tagId, "AliasName");

        // Assert
        var alias = await context.TagAliases.FirstOrDefaultAsync(a => a.TagId == tagId,
            TestContext.Current.CancellationToken);
        Assert.NotNull(alias);
        Assert.Equal("aliasname", alias.Name);
    }

    [Fact]
    public async Task CreateTag_DisallowsExistingAliasName()
    {
        await using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);
        var existingTagId = await service.CreateTagAsync("existing tag", TagCategory.DescribeCharacterObject);
        await service.CreateTagAliasAsync(existingTagId, "conflicting name");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTagAsync("Conflicting Name", TagCategory.DescribeCharacterObject));

        Assert.Null(await context.Tags.FirstOrDefaultAsync(tag => tag.Name == "conflicting name",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetTagIdByAlias_FindsOwnerCaseInsensitively()
    {
        await using var context = CreateDbContext();
        var service = new DatabaseService(logger, context, updateNotifier,
            appEvents, dataFolderService, mediaProcessingService);
        var tagId = await service.CreateTagAsync("owner tag", TagCategory.DescribeCharacterObject);
        await service.CreateTagAliasAsync(tagId, "used alias");

        Assert.Equal(tagId, await service.GetTagIdByAliasAsync("Used Alias"));
        Assert.Null(await service.GetTagIdByAliasAsync("unused alias"));
    }

    [Fact]
    public async Task ParsedAppliedTags_AreSharedAndRenderCompleteText()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var manTagId = await service.CreateTagAsync("man", TagCategory.DescribeCharacterObject);
        var tableTagId = await service.CreateTagAsync("table", TagCategory.DescribeCharacterObject);
        var youngModifierId = await service.CreateTagModifierAsync("young");
        var parser = new TagParser(service);

        var sharedTag = await parser.ParseTag("man");
        var modifiedTag = await parser.ParseTag("young man");
        var combinedTag = await parser.ParseTag("man on table");

        Assert.NotNull(sharedTag);
        Assert.NotNull(modifiedTag);
        Assert.NotNull(combinedTag);
        Assert.Equal(manTagId, sharedTag.TagId);
        Assert.Contains(modifiedTag.Modifiers, modifier => modifier.Id == youngModifierId);
        Assert.Equal(manTagId, combinedTag.TagId);
        Assert.NotNull(combinedTag.CombinedWith);
        Assert.Equal(tableTagId, combinedTag.CombinedWith.TagId);
        Assert.Equal("on", combinedTag.CombineWord);

        var collectionId = await service.CreateCollection("Tag sharing collection", MediaFolder.RootFolderId);
        var section = await service.GetOrCreateUploadSectionAsync("Tag import section");

        await service.AddParsedAppliedTagToCollectionAsync(collectionId, sharedTag.GetDTO());
        await service.AddParsedAppliedTagToUploadSectionAsync(section.Id, sharedTag.GetDTO());
        await service.AddParsedAppliedTagToCollectionAsync(collectionId, modifiedTag.GetDTO());
        await service.AddParsedAppliedTagToUploadSectionAsync(section.Id, combinedTag.GetDTO());
        var appliedTagCount = await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken);
        await service.AddParsedAppliedTagToUploadSectionAsync(section.Id, sharedTag.GetDTO());
        await service.AddParsedAppliedTagToUploadSectionAsync(section.Id, sharedTag.GetDTO());

        Assert.Equal(appliedTagCount, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));

        var collectionTags = (await service.GetCollectionAppliedTagsAsync(collectionId))
            .Select(tag => tag.GetDTO()).ToList();
        var sectionTags = (await service.GetUploadSectionAppliedTagsAsync(section.Id))
            .Select(tag => tag.GetDTO()).ToList();
        var sharedCollectionTag = Assert.Single(collectionTags, tag => tag.TagId == manTagId &&
                                                                       tag.Modifiers.Count == 0 &&
                                                                       tag.CombinedWith == null);
        var sharedSectionTag = Assert.Single(sectionTags, tag => tag.TagId == manTagId &&
                                                                 tag.Modifiers.Count == 0 && tag.CombinedWith == null);

        Assert.Equal(sharedCollectionTag.Id, sharedSectionTag.Id);
        Assert.Contains(collectionTags, tag => AppliedTagText.ToText(tag) == "young man");
        Assert.Contains(sectionTags, tag => AppliedTagText.ToText(tag) == "man on table");

        await service.RemoveAppliedTagFromCollectionAsync(collectionId, sharedCollectionTag.Id);

        Assert.DoesNotContain(await service.GetCollectionAppliedTagsAsync(collectionId),
            tag => tag.Id == sharedCollectionTag.Id);
        Assert.Contains(await service.GetUploadSectionAppliedTagsAsync(section.Id),
            tag => tag.Id == sharedSectionTag.Id);
        Assert.NotNull(await service.GetAppliedTagAsync(sharedCollectionTag.Id));
    }

    [Fact]
    public async Task Parser_ResolvesMultiWordModifierBeforeTag()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var modifierId = await service.CreateTagModifierAsync("very long");
        var tagId = await service.CreateTagAsync("hair", TagCategory.DescribeCharacterObject);
        var parser = new TagParser(service);
        var media = new MediaFile("hair.jpg", "hair-hash");
        context.MediaFiles.Add(media);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var parsed = await parser.ParseTag("very long hair");

        Assert.NotNull(parsed);
        Assert.Equal(tagId, parsed.TagId);
        Assert.Contains(parsed.Modifiers, modifier => modifier.Id == modifierId);

        await service.AddParsedAppliedTagToMediaAsync(media.Id, parsed.GetDTO());

        var mediaTags = await service.GetMediaAppliedTagsAsync(media.Id);
        var appliedTag = Assert.Single(mediaTags);
        Assert.Equal(tagId, appliedTag.TagId);
        Assert.Contains(appliedTag.Modifiers, modifier => modifier.Id == modifierId);
    }

    [Fact]
    public async Task Parser_RemovesTrailingClosingParenthesisAsFallback()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var buildingId = await service.CreateTagAsync("building", TagCategory.DescribeCharacterObject);
        var parser = new TagParser(service);

        var fallback = await parser.ParseTag("building)");

        Assert.NotNull(fallback);
        Assert.Equal(buildingId, fallback.TagId);

        var exactId = await service.CreateTagAsync("building)", TagCategory.DescribeCharacterObject);
        var exactMatch = await parser.ParseTag("building)");

        Assert.NotNull(exactMatch);
        Assert.Equal(exactId, exactMatch.TagId);
    }

    [Fact]
    public async Task UploadSection_MultipleAliasesApplyTagOnlyOnce()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var tagId = await service.CreateTagAsync("real tag", TagCategory.DescribeCharacterObject);
        await service.CreateTagAliasAsync(tagId, "first alias");
        await service.CreateTagAliasAsync(tagId, "second alias");
        var section = await service.GetOrCreateUploadSectionAsync("Alias section");
        var parser = new TagParser(service);

        foreach (var name in new[] { "real tag", "first alias", "second alias", })
        {
            var parsed = await parser.ParseTag(name);
            Assert.NotNull(parsed);
            await service.AddParsedAppliedTagToUploadSectionAsync(section.Id, parsed.GetDTO());
        }

        context.ChangeTracker.Clear();
        Assert.Single(await service.GetUploadSectionAppliedTagsAsync(section.Id));
        Assert.Equal(1, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UploadSection_DoesNotAddEquivalentAppliedTagTwice()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var tagId = await service.CreateTagAsync("duplicate test", TagCategory.DescribeCharacterObject);
        var section = await service.GetOrCreateUploadSectionAsync("Duplicate tag section");

        var firstAppliedTag = new AppliedTag(tagId);
        var secondAppliedTag = new AppliedTag(tagId);
        context.AppliedTags.AddRange(firstAppliedTag, secondAppliedTag);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        section.AppliedTags.Add(firstAppliedTag);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var returnedId = await service.AddAppliedTagToUploadSectionAsync(section.Id, tagId, null, null, null);
        var sectionTags = await service.GetUploadSectionAppliedTagsAsync(section.Id);

        Assert.Contains(returnedId, new[] { firstAppliedTag.Id, secondAppliedTag.Id });
        Assert.Single(sectionTags);
        Assert.Equal(2, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BulkMediaTagging_ReusesAppliedTagForOverlappingMedia()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var tagId = await service.CreateTagAsync("bulk tag", TagCategory.DescribeCharacterObject);

        var firstMedia = new MediaFile("first.jpg", "bulk-hash-1");
        var secondMedia = new MediaFile("second.jpg", "bulk-hash-2");
        var thirdMedia = new MediaFile("third.jpg", "bulk-hash-3");
        context.MediaFiles.AddRange(firstMedia, secondMedia, thirdMedia);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var tag = new AppliedTagDTO(0, tagId);
        await service.AddParsedAppliedTagsToMediaAsync(
            [firstMedia.Id, secondMedia.Id], [tag]);

        Assert.Equal(1, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));
        Assert.All(new[] { firstMedia.Id, secondMedia.Id }, mediaId =>
            Assert.Single(context.MediaFiles
                .Where(media => media.Id == mediaId)
                .SelectMany(media => media.AppliedTags)));

        await service.AddParsedAppliedTagsToMediaAsync(
            [firstMedia.Id, secondMedia.Id, thirdMedia.Id], [tag]);

        Assert.Equal(1, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));
        foreach (var mediaId in new[] { firstMedia.Id, secondMedia.Id, thirdMedia.Id })
        {
            var mediaTags = await service.GetMediaAppliedTagsAsync(mediaId);
            Assert.Single(mediaTags);
            Assert.Equal(tagId, mediaTags[0].TagId);
        }
    }

    [Fact]
    public async Task MergeTag_DoesNotDuplicateAppliedTagWhenMediaHasBothTags()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);
        var sourceTagId = await service.CreateTagAsync("source tag", TagCategory.DescribeCharacterObject);
        var targetTagId = await service.CreateTagAsync("target tag", TagCategory.DescribeCharacterObject);
        var media = new MediaFile("merge.jpg", "merge-hash");
        context.MediaFiles.Add(media);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        await service.AddParsedAppliedTagToMediaAsync(media.Id, new AppliedTagDTO(0, sourceTagId));
        await service.AddParsedAppliedTagToMediaAsync(media.Id, new AppliedTagDTO(0, targetTagId));

        await service.MergeTagAsync(sourceTagId, targetTagId);

        var mediaTags = await service.GetMediaAppliedTagsAsync(media.Id);
        Assert.Single(mediaTags);
        Assert.Equal(targetTagId, mediaTags[0].TagId);
        Assert.Equal(1, await context.AppliedTags.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TagParser_ParseTagsBatchAsync_MatchesSingleTagParsingAcrossAllRuleTypes()
    {
        await using var context = SqliteTestHelpers.CreateContext(seed: true);
        var service = SqliteTestHelpers.CreateService(context);

        var catId = await service.CreateTagAsync("cat", TagCategory.DescribeCharacterObject);
        var hatId = await service.CreateTagAsync("hat", TagCategory.DescribeCharacterObject);
        var blueSkyId = await service.CreateTagAsync("blue sky", TagCategory.DescribeCharacterObject);
        await service.CreateTagAliasAsync(catId, "kitty");
        var glowingModId = await service.CreateTagModifierAsync("glowing");
        var tinyModId = await service.CreateTagModifierAsync("tiny");
        await service.CreateTagSuperAliasAsync("supercat", "glowing cat");

        var breakRule = new TagBreakRule("specialcat", catId);
        var tinyMod = await context.TagModifiers.FindAsync([tinyModId], TestContext.Current.CancellationToken);
        Assert.NotNull(tinyMod);
        breakRule.Modifiers.Add(tinyMod);
        context.TagBreakRules.Add(breakRule);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var parser = new TagParser(service);
        var inputs = new List<string>
        {
            "cat",
            "kitty",
            "cats",
            "blue_sky",
            "glowing cat",
            "tiny glowing cat",
            "supercat",
            "cat with hat",
            "specialcat",
            "completely unknown phrase here",
        };

        // Add thousands of unparseable multi-word candidates to verify batch snapshot scales smoothly
        for (var i = 0; i < 3000; ++i)
            inputs.Add($"unparseable multi word phrase {i}");

        var batchResult = await parser.ParseTagsBatchAsync(inputs, tryUnderscoreAsSpace: true);

        Assert.Equal(9, batchResult.Count);
        Assert.Equal("cat", AppliedTagText.ToText(batchResult["cat"].GetDTO()));
        Assert.Equal("cat", AppliedTagText.ToText(batchResult["kitty"].GetDTO()));
        Assert.Equal("cat", AppliedTagText.ToText(batchResult["cats"].GetDTO()));
        Assert.Equal("blue sky", AppliedTagText.ToText(batchResult["blue_sky"].GetDTO()));
        Assert.Equal("glowing cat", AppliedTagText.ToText(batchResult["glowing cat"].GetDTO()));
        Assert.Equal("tiny glowing cat", AppliedTagText.ToText(batchResult["tiny glowing cat"].GetDTO()));
        Assert.Equal("glowing cat", AppliedTagText.ToText(batchResult["supercat"].GetDTO()));
        Assert.Equal("cat with hat", AppliedTagText.ToText(batchResult["cat with hat"].GetDTO()));
        Assert.Equal("tiny cat", AppliedTagText.ToText(batchResult["specialcat"].GetDTO()));

        // Verify composite parsing did not mutate cached "cat" result
        Assert.Null(batchResult["cat"].CombinedWith);
        Assert.False(batchResult.ContainsKey("completely unknown phrase here"));
        Assert.Equal(glowingModId, Assert.Single(batchResult["glowing cat"].Modifiers).Id);
    }
}
