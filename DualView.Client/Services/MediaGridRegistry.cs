using DualView.Client.Components.Shared;

namespace DualView.Client.Services;

/// <summary>
///   Knows the grids that are currently shown, which is needed for dragging between them
/// </summary>
public class MediaGridRegistry
{
    private readonly Dictionary<string, MediaGrid> grids = new();

    public void Add(string id, MediaGrid grid)
    {
        grids[id] = grid;
    }

    public void Remove(string id)
    {
        grids.Remove(id);
    }

    public MediaGrid? Get(string id)
    {
        return grids.GetValueOrDefault(id);
    }
}
