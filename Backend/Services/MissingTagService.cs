using DualView.Shared.Models.DTO;
using DualView.Shared.Models.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Backend.Services;

public sealed class MissingTagService : IMissingTagService, IDisposable
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly IAppEvents appEvents;
    private readonly ILogger<MissingTagService> logger;
    private readonly Lock lockObject = new();
    private readonly SemaphoreSlim applicationSemaphore = new(1, 1);
    private readonly List<MissingTagDTO> missingTags = new();

    public MissingTagService(IServiceScopeFactory scopeFactory, IAppEvents appEvents,
        ILogger<MissingTagService> logger)
    {
        this.scopeFactory = scopeFactory;
        this.appEvents = appEvents;
        this.logger = logger;
        appEvents.TagCreated += OnTagCreated;
        appEvents.TagUpdated += OnTagUpdated;
    }

    public async Task ReportTagAsync(string tag, MissingTagTarget target, long targetId)
    {
        tag = tag.Trim().ToLowerInvariant();
        if (tag.Length == 0)
            return;

        using var scope = scopeFactory.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
        if (await database.IsIgnoredTagAsync(tag))
            return;

        lock (lockObject)
        {
            if (missingTags.Any(item => item.Target == target && item.TargetId == targetId &&
                                        item.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            missingTags.Add(new MissingTagDTO { Tag = tag, Target = target, TargetId = targetId });

            // TODO: maybe this should have a max size like 5-10k items?
        }

        logger.LogWarning("Unknown tag '{Tag}' for {Target} {TargetId}", tag, target, targetId);
        await NotifyChangedAsync();
    }

    public Task<List<MissingTagDTO>> GetMissingTagsAsync()
    {
        lock (lockObject)
        {
            return Task.FromResult(missingTags.Select(item => new MissingTagDTO
            {
                Tag = item.Tag, Target = item.Target, TargetId = item.TargetId,
            }).ToList());
        }
    }

    public async Task IgnoreTagAsync(string tag)
    {
        using var scope = scopeFactory.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
        await database.AddIgnoredTagAsync(tag);
        lock (lockObject)
        {
            missingTags.RemoveAll(item => item.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase));
        }

        await NotifyChangedAsync();
    }

    public async Task ClearCurrentDetectionsAsync()
    {
        lock (lockObject)
        {
            missingTags.Clear();
        }

        await NotifyChangedAsync();
    }

    public async Task ResetIgnoredTagsAsync()
    {
        using var scope = scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDatabaseService>().ClearIgnoredTagsAsync();
        await NotifyChangedAsync();
    }

    public async Task QuickCreateTagAsync(string tag, QuickTagType type)
    {
        tag = tag.Trim();
        if (tag.Length == 0)
            throw new ArgumentException("Tag name is empty");

        using var scope = scopeFactory.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IDatabaseService>();

        switch (type)
        {
            case QuickTagType.Artist:
                await database.CreateTagWithDetailsAsync(tag, TagCategory.Meta, "artist", []);
                break;
            case QuickTagType.Character:
            {
                var seriesName = ParseCharacterSeriesName(tag);
                var series = await database.GetTagByNameOrAliasAsync(seriesName) ??
                    throw new ArgumentException(
                        $"Cannot create character '{tag}' as the tag it should imply ('{seriesName}') does not exist");

                await database.CreateTagWithDetailsAsync(tag, TagCategory.CharacterPerson, null, [series.Id]);
                break;
            }

            default:
                throw new ArgumentException($"Unknown quick tag type: {type}");
        }

        // Created tags are applied to (and removed from) the missing entries through the tag created event
        logger.LogInformation("Quick created tag '{Tag}' as {Type}", tag, type);
    }

    /// <summary>
    ///   Gets the series name from a character tag in the format "name (series)". Nested parentheses inside the
    ///   series part are allowed, for example "name (series (2010))" gives "series (2010)".
    /// </summary>
    /// <exception cref="ArgumentException">If the tag is not in the expected format</exception>
    public static string ParseCharacterSeriesName(string tag)
    {
        tag = tag.Trim();
        if (!tag.EndsWith(')'))
        {
            throw new ArgumentException(
                $"Character tag '{tag}' must end with the series it belongs to in parentheses, for example: " +
                "\"name (series)\"");
        }

        var depth = 0;
        var openIndex = -1;
        for (var i = tag.Length - 1; i >= 0; --i)
        {
            if (tag[i] == ')')
            {
                ++depth;
            }
            else if (tag[i] == '(')
            {
                --depth;
                if (depth == 0)
                {
                    openIndex = i;
                    break;
                }
            }
        }

        if (openIndex < 0)
            throw new ArgumentException($"Character tag '{tag}' has unbalanced parentheses");

        var characterName = tag[..openIndex].Trim();
        var seriesName = tag[(openIndex + 1)..^1].Trim();

        if (characterName.Length == 0)
            throw new ArgumentException($"Character tag '{tag}' is missing the character name before the parentheses");

        if (seriesName.Length == 0)
            throw new ArgumentException($"Character tag '{tag}' has an empty series name in the parentheses");

        return seriesName;
    }

    public void Dispose()
    {
        appEvents.TagCreated -= OnTagCreated;
        appEvents.TagUpdated -= OnTagUpdated;
    }

    private void OnTagCreated(string tagName, long tagId)
    {
        RunTagApplicationInBackground(() => ApplyCreatedTagAsync(tagName, tagId), tagId);
    }

    private void OnTagUpdated(long tagId)
    {
        RunTagApplicationInBackground(() => ApplyUpdatedTagAsync(tagId), tagId);
    }

    private void RunTagApplicationInBackground(Func<Task> operation, long tagId)
    {
        _ = Task.Run(async () =>
        {
            // Alias updates can arrive while an earlier update is still applying the same pending entries.
            // Serialize the entire operation so each job sees the entries removed by the previous one.
            await applicationSemaphore.WaitAsync();
            try
            {
                await operation();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to apply tag {TagId} to missing tag entries", tagId);
            }
            finally
            {
                applicationSemaphore.Release();
            }
        });
    }

    private async Task ApplyCreatedTagAsync(string tagName, long tagId)
    {
        List<MissingTagDTO> entries;
        lock (lockObject)
        {
            entries = missingTags.Where(item => item.Tag.Equals(tagName, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (entries.Count == 0)
            return;

        using var scope = scopeFactory.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
        var parser = scope.ServiceProvider.GetRequiredService<ITagParser>();
        var parsed = await parser.ParseTag(tagName);
        if (parsed == null)
        {
            logger.LogError("Failed to parse tag: {TagName} that should have been created!", tagName);
            return;
        }

        if (await ApplyParsedTagAsync(database, parsed.GetDTO(), entries))
        {
            RemoveAppliedEntries(entries);
        }

        await NotifyChangedAsync();
        logger.LogInformation("Applied newly created tag {TagId} to {Count} missing tag entries", tagId, entries.Count);
    }

    private async Task ApplyUpdatedTagAsync(long tagId)
    {
        using var scope = scopeFactory.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<IDatabaseService>();
        var parser = scope.ServiceProvider.GetRequiredService<ITagParser>();
        var tag = await database.GetTagAsync(tagId);
        if (tag == null)
            return;

        var names = (await database.GetTagAliasesAsync(tagId)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(tag.Name);

        List<MissingTagDTO> entries;
        lock (lockObject)
        {
            entries = missingTags.Where(item => names.Contains(item.Tag)).ToList();
        }

        foreach (var matchingEntries in entries.GroupBy(item => item.Tag, StringComparer.OrdinalIgnoreCase))
        {
            var parsed = await parser.ParseTag(matchingEntries.Key);
            var groupedEntries = matchingEntries.ToList();
            if (parsed == null || !await ApplyParsedTagAsync(database, parsed.GetDTO(), groupedEntries))
                continue;

            RemoveAppliedEntries(groupedEntries);
        }

        if (entries.Count > 0)
            await NotifyChangedAsync();
    }

    private async Task<bool> ApplyParsedTagAsync(IDatabaseService database, AppliedTagDTO parsedTag,
        List<MissingTagDTO> entries)
    {
        var mediaIds = new HashSet<long>();
        foreach (var entry in entries)
        {
            switch (entry.Target)
            {
                case MissingTagTarget.MediaFile:
                    mediaIds.Add(entry.TargetId);
                    break;
                case MissingTagTarget.MediaImportInfo:
                    var importInfo = await database.GetMediaImportInfoAsync(entry.TargetId);
                    if (importInfo != null)
                        mediaIds.Add(importInfo.MediaFileId);
                    break;
                case MissingTagTarget.DownloadGallery:
                    var gallery = await database.GetDownloadGalleryAsync(entry.TargetId);
                    if (gallery != null)
                    {
                        foreach (var import in gallery.AssociatedImports)
                            mediaIds.Add(import.MediaFileId);
                    }
                    break;
                case MissingTagTarget.UploadSection:
                    if (await database.GetUploadSectionAsync(entry.TargetId) != null)
                    {
                        await database.AddParsedAppliedTagToUploadSectionAsync(entry.TargetId, parsedTag);
                    }
                    break;
            }
        }

        if (mediaIds.Count == 0)
            return true;

        await database.AddParsedAppliedTagsToMediaAsync(mediaIds.ToList(), [parsedTag]);
        return true;
    }

    private void RemoveAppliedEntries(IEnumerable<MissingTagDTO> entries)
    {
        var entrySet = entries.ToHashSet();
        lock (lockObject)
        {
            missingTags.RemoveAll(entrySet.Contains);
        }
    }

    private async Task NotifyChangedAsync()
    {
        using var scope = scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IEntityUpdateNotifier>().NotifyMissingTagsUpdated();
    }
}
