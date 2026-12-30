namespace DualView.Client.Components.Restore;

/// <summary>
///   Common parts of the lists of deleted items: loading, restoring, and noticing changes made elsewhere
/// </summary>
/// <typeparam name="T">Type of the items</typeparam>
public abstract class DeletedItemsBase<T> : LiveComponentBase
{
    private const int RefreshDelayMilliseconds = 300;

    private readonly HashSet<long> restoring = [];

    private bool refreshScheduled;
    private int loadVersion;

    /// <summary>
    ///   Null until loaded
    /// </summary>
    protected IReadOnlyList<T>? Items { get; private set; }

    protected bool LoadFailed { get; private set; }

    /// <summary>
    ///   Used in error messages, for example "folder"
    /// </summary>
    protected abstract string ItemName { get; }

    protected override Task OnInitializedAsync()
    {
        return Load();
    }

    protected override async Task RefreshAsync()
    {
        var version = ++loadVersion;
        var newItems = await FetchAsync();

        if (version != loadVersion || Disposed)
            return;

        LoadFailed = false;
        Items = newItems;
        OnLoaded();
    }

    protected abstract Task<IReadOnlyList<T>> FetchAsync();

    protected abstract Task RestoreOnServerAsync(long id);

    /// <summary>
    ///   Called when <see cref="Items"/> has changed
    /// </summary>
    protected virtual void OnLoaded()
    {
    }

    /// <summary>
    ///   Called after something has been restored, before refreshing the list
    /// </summary>
    protected virtual Task OnRestoredAsync(long id)
    {
        return Task.CompletedTask;
    }

    protected async Task Load()
    {
        if (!await TryAsync($"Failed to load deleted {ItemName}s", RefreshAsync))
            LoadFailed = true;
    }

    protected bool IsRestoring(long id)
    {
        return restoring.Contains(id);
    }

    protected async Task Restore(long id)
    {
        if (!restoring.Add(id))
            return;

        if (await TryAsync($"Failed to restore {ItemName}", () => RestoreOnServerAsync(id)))
        {
            await OnRestoredAsync(id);
            await Load();
        }

        restoring.Remove(id);
    }

    /// <summary>
    ///   Refreshes after a short delay, as an action for multiple items sends an update for each of them
    /// </summary>
    protected void ScheduleRefresh()
    {
        if (refreshScheduled)
            return;

        refreshScheduled = true;
        RunInBackground($"Failed to load deleted {ItemName}s", async () =>
        {
            await Task.Delay(RefreshDelayMilliseconds);
            refreshScheduled = false;

            if (!Disposed)
                await RefreshAsync();
        });
    }
}
