namespace DualView.Server.Services;

public interface IServerConfigurationService
{
    public string? GUILauncher { get; }
    public string? ListenUrl { get; }
    public string? DatabaseFilePath { get; }
    public string? LegacyDatabaseFilePath { get; }
    public string? LegacyCollectionRootPath { get; }

    /// <summary>
    ///   When true even connections from this computer need to log in. For reverse proxies that don't add any headers
    ///   about forwarding.
    /// </summary>
    public bool AlwaysRequireLogin { get; }
}
