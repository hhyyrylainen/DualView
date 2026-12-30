using DualView.Shared.Models.DTO;
using DualView.Shared.Services;
using DualView.Shared.Utils;

namespace DualView.Client.Components.Tags;

/// <summary>
///   Something that can have tags. Contains the ways to access the tags.
/// </summary>
public sealed class TagSource
{
    public static readonly TagSource Media = new((d, id) => d.GetMediaAppliedTagsAsync(id),
        (d, ids, tag) => d.AddParsedAppliedTagsToMediaAsync(ids.ToList(), [tag]),
        (d, id, tagId) => d.RemoveAppliedTagFromMediaAsync(id, tagId));

    public static readonly TagSource Collection = new((d, id) => d.GetCollectionAppliedTagsAsync(id),
        (d, ids, tag) => AddToEachAsync(ids, tag, d.GetCollectionAppliedTagsAsync,
            d.AddParsedAppliedTagToCollectionAsync),
        (d, id, tagId) => d.RemoveAppliedTagFromCollectionAsync(id, tagId));

    public static readonly TagSource UploadSection = new((d, id) => d.GetUploadSectionAppliedTagsAsync(id),
        (d, ids, tag) => AddToEachAsync(ids, tag, d.GetUploadSectionAppliedTagsAsync,
            d.AddParsedAppliedTagToUploadSectionAsync),
        (d, id, tagId) => d.RemoveAppliedTagFromUploadSectionAsync(id, tagId));

    private readonly Func<IClientDatabaseService, long, Task<List<AppliedTagDTO>>> load;
    private readonly Func<IClientDatabaseService, IReadOnlyList<long>, AppliedTagDTO, Task> add;
    private readonly Func<IClientDatabaseService, long, long, Task> remove;

    private TagSource(Func<IClientDatabaseService, long, Task<List<AppliedTagDTO>>> load,
        Func<IClientDatabaseService, IReadOnlyList<long>, AppliedTagDTO, Task> add,
        Func<IClientDatabaseService, long, long, Task> remove)
    {
        this.load = load;
        this.add = add;
        this.remove = remove;
    }

    public Task<List<AppliedTagDTO>> LoadAsync(IClientDatabaseService database, long id)
    {
        return load(database, id);
    }

    /// <summary>
    ///   Adds a tag to the targets that don't have it yet
    /// </summary>
    public Task AddAsync(IClientDatabaseService database, IReadOnlyList<long> ids, AppliedTagDTO tag)
    {
        return add(database, ids, tag);
    }

    public Task RemoveAsync(IClientDatabaseService database, long id, long appliedTagId)
    {
        return remove(database, id, appliedTagId);
    }

    private static async Task AddToEachAsync(IReadOnlyList<long> ids, AppliedTagDTO tag,
        Func<long, Task<List<AppliedTagDTO>>> load, Func<long, AppliedTagDTO, Task<long>> add)
    {
        var text = AppliedTagText.ToText(tag);

        foreach (var id in ids)
        {
            var existing = await load(id);

            if (!existing.Any(t => string.Equals(AppliedTagText.ToText(t), text, StringComparison.OrdinalIgnoreCase)))
                await add(id, tag);
        }
    }
}
