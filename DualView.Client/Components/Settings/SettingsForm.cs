using DualView.Shared.Models;

namespace DualView.Client.Components.Settings;

/// <summary>
///   All settings that can be edited on the settings page
/// </summary>
public sealed class SettingsForm
{
    private readonly ISettingsField[] fields;

    public SettingsForm()
    {
        fields =
        [
            MediaFolder, AIRunManagerUrl, AIRunManagerAccessKey, ImageTaggingPrompt, AudioBufferingMs, HoldPurge,
            UseCurlForRemoteDownloads,
        ];
    }

    public SettingsField<string> MediaFolder { get; } = CreateText(s => s.LocalMediaStorageLocation,
        (s, v) => s.LocalMediaStorageLocation = v);

    public SettingsField<string> AIRunManagerUrl { get; } = CreateText(s => s.AIRunManagerUrl,
        (s, v) => s.AIRunManagerUrl = v);

    public SettingsField<string> AIRunManagerAccessKey { get; } = CreateText(s => s.AIRunManagerAccessKey,
        (s, v) => s.AIRunManagerAccessKey = v);

    public SettingsField<string> ImageTaggingPrompt { get; } = CreateText(
        s => s.AIRunManagerImageTaggingPrompt ?? DualViewSettings.DefaultAIRunManagerImageTaggingPrompt,
        (s, v) => s.AIRunManagerImageTaggingPrompt = v);

    public SettingsField<int> AudioBufferingMs { get; } = new(s => s.AudioBufferingMs,
        (s, v) => s.AudioBufferingMs = v, 0);

    public SettingsField<bool> HoldPurge { get; } = new(s => s.HoldPurge, (s, v) => s.HoldPurge = v, false);

    public SettingsField<bool> UseCurlForRemoteDownloads { get; } = new(s => s.UseCurlForRemoteDownloads,
        (s, v) => s.UseCurlForRemoteDownloads = v, false);

    /// <summary>
    ///   Set by the server, so this can't be edited
    /// </summary>
    public string BrowserPluginAccessKey { get; private set; } = string.Empty;

    public bool HasChanges => fields.Any(f => f.HasChanges);
    public bool HasConflicts => fields.Any(f => f.HasConflict);

    public void Load(DualViewSettings settings)
    {
        BrowserPluginAccessKey = settings.BrowserPluginAccessKey ?? string.Empty;

        foreach (var field in fields)
            field.Load(settings);
    }

    public void Reset()
    {
        foreach (var field in fields)
            field.Reset();
    }

    public void ApplyTo(DualViewSettings settings)
    {
        foreach (var field in fields)
            field.ApplyTo(settings);
    }

    public void MarkSaved(DualViewSettings settings)
    {
        foreach (var field in fields)
            field.MarkSaved(settings);
    }

    /// <summary>
    ///   Missing texts are the same as empty ones, so that just visiting a text field isn't a change
    /// </summary>
    private static SettingsField<string> CreateText(Func<DualViewSettings, string?> get,
        Action<DualViewSettings, string> set)
    {
        return new SettingsField<string>(s => get(s) ?? string.Empty, set, string.Empty);
    }
}
