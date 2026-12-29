using System.ComponentModel.DataAnnotations;

namespace DualView.Shared.Models;

public class DualViewSettings
{
    public const string DefaultAIRunManagerImageTaggingPrompt =
        "You are an expert image tagger. " +
        "Analyze this image and reply with ONLY a comma-separated list of concise, lowercase descriptive tags " +
        "(single words or short phrases). Do not include explanations, sentences, numbering, bullet points, or any " +
        "other text. For example partial tagging of an outdoors scene could be: " +
        "1girl, outdoors, forest, summer dress, green dress, shoes, ponytail, red hair";

    public int Id { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [MaxLength(500)]
    public string? LocalMediaStorageLocation { get; set; }

    [MaxLength(500)]
    public string? GUIStartupCommand { get; set; }

    [MaxLength(500)]
    public string? AIRunManagerUrl { get; set; }

    [MaxLength(500)]
    public string? AIRunManagerAccessKey { get; set; }

    [MaxLength(10000)]
    public string? AIRunManagerImageTaggingPrompt { get; set; } = DefaultAIRunManagerImageTaggingPrompt;

    [MaxLength(36)]
    public string? BrowserPluginAccessKey { get; set; }

    public int AudioBufferingMs { get; set; } = 60;

    public bool HoldPurge { get; set; }

    public bool UseCurlForRemoteDownloads { get; set; }

    public void UpdateFromClient(DualViewSettings newSettings)
    {
        if (newSettings.LocalMediaStorageLocation != null)
            LocalMediaStorageLocation = newSettings.LocalMediaStorageLocation;

        if (newSettings.GUIStartupCommand != null)
            GUIStartupCommand = newSettings.GUIStartupCommand;

        if (newSettings.AIRunManagerUrl != null)
            AIRunManagerUrl = newSettings.AIRunManagerUrl;

        if (newSettings.AIRunManagerAccessKey != null)
            AIRunManagerAccessKey = newSettings.AIRunManagerAccessKey;

        if (newSettings.AIRunManagerImageTaggingPrompt != null)
            AIRunManagerImageTaggingPrompt = newSettings.AIRunManagerImageTaggingPrompt;

        AudioBufferingMs = newSettings.AudioBufferingMs;
        HoldPurge = newSettings.HoldPurge;
        UseCurlForRemoteDownloads = newSettings.UseCurlForRemoteDownloads;
    }
}
