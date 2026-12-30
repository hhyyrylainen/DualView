using Backend.Services;

namespace DualView.Server.Services;

public class ServerConfigurationService : IServerConfigurationService
{
    private const string ConfigFileName = "server-config.yaml";

    private readonly ILogger logger;

    public string? GUILauncher { get; }

    public string? ListenUrl { get; }
    public string? DatabaseFilePath { get; }
    public string? LegacyDatabaseFilePath { get; }
    public string? LegacyCollectionRootPath { get; }
    public bool AlwaysRequireLogin { get; }

    public ServerConfigurationService(ILogger logger, IDataFolderService dataFolderService)
    {
        this.logger = logger;

        var expectedConfigFile = Path.Join(dataFolderService.GetDataFolderPath(), ConfigFileName);

        ConfigFileFormat tempConfig;

        if (File.Exists(expectedConfigFile))
        {
            try
            {
                var yaml = new YamlDotNet.Serialization.DeserializerBuilder().WithCaseInsensitivePropertyMatching()
                    .Build();
                tempConfig = yaml.Deserialize<ConfigFileFormat>(File.ReadAllText(expectedConfigFile));

                logger.LogInformation("Loaded server config from {Path}", expectedConfigFile);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Failed to parse server config file at {Path}", expectedConfigFile);

                // Do not start with bad config file as settings will be inconsistent
                throw;
            }
        }
        else
        {
            logger.LogInformation("Server config file doesn't exist at {Path}, using defaults", expectedConfigFile);
            tempConfig = new ConfigFileFormat();
        }

        GUILauncher = string.IsNullOrWhiteSpace(tempConfig.GUILauncher) ? null : tempConfig.GUILauncher;

        if (GUILauncher != null)
        {
            if (!File.Exists(GUILauncher))
            {
                throw new FileNotFoundException(
                    $"GUI launcher file not found at {GUILauncher}, set to empty if not wanted");
            }
        }

        if (!string.IsNullOrEmpty(tempConfig.ListenUrl))
            ListenUrl = tempConfig.ListenUrl;

        if (!string.IsNullOrEmpty(tempConfig.DatabaseFile))
            DatabaseFilePath = tempConfig.DatabaseFile;

        if (!string.IsNullOrEmpty(tempConfig.LegacyDatabaseFile))
            LegacyDatabaseFilePath = tempConfig.LegacyDatabaseFile;

        if (!string.IsNullOrEmpty(tempConfig.LegacyCollectionRoot))
            LegacyCollectionRootPath = tempConfig.LegacyCollectionRoot;

        AlwaysRequireLogin = tempConfig.AlwaysRequireLogin;
    }

    private class ConfigFileFormat
    {
        public string? GUILauncher { get; set; }

        public string? ListenUrl { get; set; }

        public string? DatabaseFile { get; set; }

        /// <summary>
        ///   When set, the server imports this DualView++ database before accepting requests.
        /// </summary>
        public string? LegacyDatabaseFile { get; set; }

        /// <summary>
        ///   Also needed when importing a legacy DualView++ database.
        /// </summary>
        public string? LegacyCollectionRoot { get; set; }

        /// <summary>
        ///   Needed if there is a reverse proxy on the same computer that doesn't add forwarding headers.
        /// </summary>
        public bool AlwaysRequireLogin { get; set; }
    }
}
