using DualView.Shared.Models;

namespace DualView.Client.Components.Settings;

/// <summary>
///   One setting that can be edited. Remembers the value on the server, so that only changes made here are saved, and so
///   that changes made elsewhere don't overwrite them.
/// </summary>
public interface ISettingsField
{
    public bool HasChanges { get; }

    /// <summary>
    ///   True when the server got a new value from elsewhere while this has an unsaved change
    /// </summary>
    public bool HasConflict { get; }

    /// <summary>
    ///   Takes a new value from the server. An unsaved change is kept.
    /// </summary>
    public void Load(DualViewSettings settings);

    /// <summary>
    ///   Forgets the unsaved change
    /// </summary>
    public void Reset();

    /// <summary>
    ///   Writes the unsaved change to the settings, does nothing without one
    /// </summary>
    public void ApplyTo(DualViewSettings settings);

    /// <summary>
    ///   Call after these settings have been saved. A change made during the saving is still unsaved.
    /// </summary>
    public void MarkSaved(DualViewSettings settings);
}

public sealed class SettingsField<T>(Func<DualViewSettings, T> get, Action<DualViewSettings, T> set, T initialValue)
    : ISettingsField
{
    private T saved = initialValue;

    public T Value { get; set; } = initialValue;

    public bool HasChanges => !EqualityComparer<T>.Default.Equals(Value, saved);

    public bool HasConflict
    {
        get => field && HasChanges;
        private set;
    }

    public void Load(DualViewSettings settings)
    {
        var newValue = get(settings);
        var changedElsewhere = !EqualityComparer<T>.Default.Equals(newValue, saved);

        if (!HasChanges)
        {
            Value = newValue;
            HasConflict = false;
        }
        else if (changedElsewhere)
        {
            HasConflict = true;
        }

        saved = newValue;
    }

    public void Reset()
    {
        Value = saved;
        HasConflict = false;
    }

    public void ApplyTo(DualViewSettings settings)
    {
        if (HasChanges)
            set(settings, Value);
    }

    public void MarkSaved(DualViewSettings settings)
    {
        saved = get(settings);
        HasConflict = false;
    }
}
