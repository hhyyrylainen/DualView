namespace DualView.Client.Components.TagManagement;

/// <summary>
///   Something from the server that is being edited. Makes sure that updates from the server don't overwrite unsaved
///   changes.
/// </summary>
/// <typeparam name="T">The edited data. Needs to be immutable and compare by value.</typeparam>
public class EditState<T>
    where T : class, IEquatable<T>
{
    private T original;

    public EditState(T loaded)
    {
        original = loaded;
        Current = loaded;
    }

    /// <summary>
    ///   The data with the changes by the user
    /// </summary>
    public T Current { get; set; }

    /// <summary>
    ///   Data on the server when that has changed after the user started to make changes
    /// </summary>
    public T? Newer { get; private set; }

    public bool HasChanges => !Current.Equals(original);

    /// <summary>
    ///   Call with the latest data from the server
    /// </summary>
    public void Update(T latest)
    {
        if (!HasChanges || latest.Equals(Current))
        {
            Replace(latest);
        }
        else
        {
            Newer = latest.Equals(original) ? null : latest;
        }
    }

    /// <summary>
    ///   Discards the changes by the user and uses the data from the server
    /// </summary>
    public void UseNewer()
    {
        if (Newer != null)
            Replace(Newer);
    }

    private void Replace(T latest)
    {
        original = latest;
        Current = latest;
        Newer = null;
    }
}
