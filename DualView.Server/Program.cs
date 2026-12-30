using DualView.Server.Components;
using DualView.Server.Security;
using DualView.Server.Services;
using DualView.Shared.Models.Enums;
using DualView.Shared.Services;
using Backend.Database;
using Backend.Plugins;
using Backend.Services;
using ImageMagick;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using NLog;

// Toggle this to see or hide EF Core SQL command logs
bool suppressDbCommandLogs = true;

// Set up an initial logger for the bootstrap phase
var bootstrapLogger = new NLogLoggingService("Bootstrap");

var dataFolderService = new DataFolderService("DualView", bootstrapLogger);
dataFolderService.EnsureDataFoldersExist();

// Configure NLog
string logDirectory = dataFolderService.GetLogsFolderPath();
NLogConfigurator.Configure(logDirectory, AppComponent.Server);

// Update the logger after NLog is configured
var logger = new NLogLoggingService("Main");
logger.Info("Application server starting...");

var serverConfig = new ServerConfigurationService(logger, dataFolderService);

// Get the database file path
string dbFilePath = serverConfig.DatabaseFilePath ?? dataFolderService.GetDatabaseFilePath();
logger.Info($"Using database at: {dbFilePath}");

// Create a connection string with WAL mode enabled. Do not use SQLite shared-cache mode:
// shared cache uses table-level locks and can turn otherwise harmless concurrent reads/writes
// into SQLITE_LOCKED errors. WAL already provides the desired reader/writer concurrency.
var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = dbFilePath,
    Mode = SqliteOpenMode.ReadWriteCreate,
    DefaultTimeout = 30,
    // Ensures PRAGMA foreign_keys=ON for every connection created from this connection string
    ForeignKeys = true,
}.ToString();

// Create and configure the connection with WAL mode (using a temporary connection)
await using (var pragmaConnection = new SqliteConnection(connectionString))
{
    await pragmaConnection.OpenAsync();

    await using var command = pragmaConnection.CreateCommand();
    command.CommandText = "PRAGMA journal_mode=WAL;";
    command.ExecuteNonQuery();

    // Additional optimizations for concurrency
    command.CommandText = "PRAGMA synchronous=NORMAL;";
    command.ExecuteNonQuery();

    // Keep the initialization connection consistent with the connection-string timeout.
    command.CommandText = "PRAGMA busy_timeout=30000;";
    await command.ExecuteNonQueryAsync();
}

//
// Start of usual ASP.NET application
//

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

// Configure Microsoft logging with NLog
builder.Services.AddLogging(logBuilder =>
{
    logBuilder.ClearProviders();
    logBuilder.AddProvider(new NLogLoggerProvider());
    logBuilder.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Debug);

    if (suppressDbCommandLogs)
    {
        // Specifically suppress the noisy "Executed DbCommand" messages
        logBuilder.AddFilter("Microsoft.EntityFrameworkCore.Database.Command",
            Microsoft.Extensions.Logging.LogLevel.Warning);
    }
});

// Register our custom logging service
builder.Services.AddSingleton<ILoggingService>(_ =>
    new NLogLoggingService("DualView.Server"));

// Register DbContext using the connection string so each context gets its own connection
builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseSqlite(connectionString, sqliteOptions => { sqliteOptions.CommandTimeout(60); });
    options.UseAsyncSeeding(async (context, _, cancellation) =>
    {
        // Ensure foreign key constraints are enabled
        {
            await using var cmd = context.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys;";
            await context.Database.OpenConnectionAsync();
            var enabled = (long)(await cmd.ExecuteScalarAsync())!;
            await context.Database.CloseConnectionAsync();

            if (enabled != 1)
            {
                throw new Exception("Foreign key constraints are disabled");
            }
        }

        await AppDbContext.SeedData(context, cancellation);
    });
});

builder.Services.AddRazorComponents().AddInteractiveWebAssemblyComponents();

// Without this null is sent as an empty response, which clients can't read as JSON
builder.Services.AddControllers(options => options.OutputFormatters.RemoveType<HttpNoContentOutputFormatter>());

builder.Services.AddHttpClient();
builder.Services.AddScoped<ILegacyDatabaseImporter, LegacyDatabaseImporter>();
builder.Services.AddScoped<IAutoTaggingService, AutoTaggingService>();

builder.Services.AddSignalR(options => options.AddFilter<RevokedLoginHubFilter>());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IGUILauncher, GUILauncher>();
builder.Services.AddSingleton<ClientViewActivationService>();
builder.Services.AddSingleton<IClientViewActivationService>(sp =>
    sp.GetRequiredService<ClientViewActivationService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<ClientViewActivationService>());
builder.Services.AddSingleton<ViewTracker>();
builder.Services.AddSingleton<IViewTracker>(sp => sp.GetRequiredService<ViewTracker>());

// Register data folder service
builder.Services.AddSingleton<IDataFolderService>(dataFolderService);
builder.Services.AddSingleton<IServerConfigurationService>(serverConfig);

// Register other services
builder.Services.AddSingleton<IAppEvents, AppEvents>();
builder.Services.AddSingleton<IBackgroundJobs, BackgroundJobs>();
builder.Services.AddScoped<IDatabaseService, DatabaseService>();
builder.Services.AddScoped<ITagParser, TagParser>();
builder.Services.AddSingleton<ICachedIPResolver, CachedIPResolver>();
builder.Services.AddScoped<IEntityUpdateNotifier, EntityUpdateNotifier>();
builder.Services.AddScoped<IRealTimeDataHub, RealTimeUpdateNotifier>();
builder.Services.AddSingleton<IMaintenanceService, MaintenanceService>();
builder.Services.AddSingleton<ICollectionSimilarityService, CollectionSimilarityService>();
builder.Services.AddSingleton<IImportSectionSimilarityService, ImportSectionSimilarityService>();
builder.Services.AddSingleton<ISystemCheck, SystemCheck>();
builder.Services.AddScoped<IMediaImportHandler, MediaImportHandler>();
builder.Services.AddScoped<IMediaProcessingService, MediaProcessingService>();
builder.Services.AddSingleton<IOperationsStorage, OperationsStorage>();
builder.Services.AddSingleton<ITemporaryFolderService, TemporaryFolderService>();
builder.Services.AddSingleton<ICurlDownloadService, CurlDownloadService>();
builder.Services.AddSingleton<RemoteScanService>();
builder.Services.AddSingleton<IRemoteScanService>(sp =>
    sp.GetRequiredService<RemoteScanService>());
builder.Services.AddSingleton<IRemoteDownloadProvider>(sp => sp.GetRequiredService<RemoteScanService>());
builder.Services.AddSingleton<IRemoteDownloadService, RemoteDownloadService>();
builder.Services.AddSingleton<IRemoteGalleryMediaService, RemoteGalleryMediaService>();
builder.Services.AddSingleton<IRemoteGalleryScannerService, RemoteGalleryScannerService>();
builder.Services.AddSingleton<IMissingTagService, MissingTagService>();
builder.Services.AddScoped<BrowserPluginWebSocketHandler>();
builder.Services.AddSingleton<IPluginRegistry, PluginRegistry>();

builder.Services.AddWebLogin(dataFolderService);

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Obsolete since .NET 11 (VS and VS Code no longer need the debug proxy), but kept for now so that other IDEs
    // relying on the proxy (and the inspectUri in launchSettings.json) can still debug the Blazor client
    // (Rider is unconfirmed)
#pragma warning disable ASPDEPR011
    app.UseWebAssemblyDebugging();
#pragma warning restore ASPDEPR011
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    // app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// app.UseHttpsRedirection();

app.UsePlainAPIErrors();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.UseAntiforgery();

app.UseWebSockets();

// Everything needs access by default. The Blazor page and assets can be sent to anyone as they don't contain any data.
app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(DualView.Client._Imports).Assembly)
    .AllowAnonymous();

app.MapControllers();

app.Map("/api/{apiVersion}/browser-plugin", async context =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("A websocket connection is required");
        return;
    }

    var capturedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var header in context.Request.Headers)
    {
        if (!header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
            capturedHeaders[header.Key] = header.Value.ToString();
    }

    using var revokedCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted,
        context.RequestServices.GetRequiredService<IWebLoginService>().GetRevokedToken(context.User));

    var impersonationHeaders = new BrowserImpersonationHeaders(capturedHeaders);
    var socket = await context.WebSockets.AcceptWebSocketAsync();
    var handler = context.RequestServices.GetRequiredService<BrowserPluginWebSocketHandler>();
    await handler.HandleAsync(socket, context.Request.RouteValues["apiVersion"]?.ToString() ?? string.Empty,
        impersonationHeaders, revokedCancellation.Token);
});

app.MapHub<DataHub>("/hubs/runner");
app.MapHub<RealTimeDataHub>("/hubs/realtime");

var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();

var plugins = app.Services.GetRequiredService<IPluginRegistry>();

Task? operationsStop = null;

// Register shutdown actions before running
lifetime.ApplicationStopping.Register(() =>
{
    logger.Info("Performing application server shutdown actions...");
    var services = app.Services;

    try
    {
        var backgroundJobs = services.GetService<IBackgroundJobs>();
        var remoteDownloadService = services.GetService<IRemoteDownloadService>();
        var remoteScanService = services.GetService<IRemoteScanService>();
        var operations = app.Services.GetRequiredService<IOperationsStorage>();

        operationsStop = Task.Run(() => operations.OnAppShutdown());

        plugins.StopAllPlugins().Wait(TimeSpan.FromMinutes(1));

        backgroundJobs?.Stop(true, TimeSpan.FromMinutes(1));
        remoteDownloadService?.Stop(true, TimeSpan.FromMinutes(1));
        remoteScanService?.OnShutdown();
    }
    catch (Exception e)
    {
        logger.Error(e, "Failed to stop background jobs");
    }
});

// Set ImageMagick limits
ResourceLimits.LimitMemory(new Percentage(40));

// Limit to about 4 gigs at most
ulong reasonableMemoryLimit = 1024L * 1024 * 1024 * 4;

if (ResourceLimits.Memory >= reasonableMemoryLimit)
{
    ResourceLimits.Memory = reasonableMemoryLimit;
}

// Start core services
{
    var serviceScope = app.Services.CreateScope();

    var databaseService = serviceScope.ServiceProvider.GetRequiredService<IDatabaseService>();

    // Initialize the database
    await databaseService.InitializeDatabaseAsync();

    if (!string.IsNullOrWhiteSpace(serverConfig.LegacyDatabaseFilePath))
    {
        logger.LogInformation("Starting legacy database import from: {Path}\nThis might take a while!",
            serverConfig.DatabaseFilePath);
        var importer = serviceScope.ServiceProvider.GetRequiredService<ILegacyDatabaseImporter>();
        await importer.ImportAsync(serverConfig.LegacyDatabaseFilePath,
            serverConfig.LegacyCollectionRootPath ??
            Path.GetDirectoryName(Path.GetFullPath(serverConfig.LegacyDatabaseFilePath!))!);
        logger.LogInformation("Legacy import succeeded! Normal app startup will now happen");
    }
}

var backgroundJobs = app.Services.GetRequiredService<IBackgroundJobs>();
var remoteDownloadService = app.Services.GetRequiredService<IRemoteDownloadService>();
var remoteGalleryScannerService = app.Services.GetRequiredService<IRemoteGalleryScannerService>();
// Make sure some (optional services) are started so that info is available (almost) immediately
var maintenanceJobs = app.Services.GetRequiredService<IMaintenanceService>();

var viewTracker = app.Services.GetRequiredService<ViewTracker>();

// Flush views after the server has finished handling requests and before its services are disposed.
lifetime.ApplicationStopped.Register(() =>
{
    using var flushTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    try
    {
        viewTracker.FlushPendingViewsAsync(flushTimeout.Token).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException) when (flushTimeout.IsCancellationRequested)
    {
        logger.LogWarning("Timed out saving pending view timestamps during shutdown");
    }
});

backgroundJobs.Start();
remoteDownloadService.Start();
plugins.InitializeAllPlugins(app.Services).Wait(TimeSpan.FromMinutes(1));

//
// Main start of the application
//
if (!string.IsNullOrEmpty(serverConfig.ListenUrl))
{
    logger.Info($"Overriding listen URL to: {serverConfig.ListenUrl}");
    app.Run(serverConfig.ListenUrl);
}
else
{
    app.Run();
}

// Stop specific services that need some more care on shutdown
var maintenanceStop = maintenanceJobs.Stop(TimeSpan.FromSeconds(60));
remoteGalleryScannerService.StopAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
backgroundJobs.Stop(true, TimeSpan.FromSeconds(30));
remoteDownloadService.Stop(true, TimeSpan.FromSeconds(30));
maintenanceStop.Wait();
operationsStop?.Wait();

// Make sure services are disposed
await app.DisposeAsync();

logger.Info("Application server shutdown successfully completed");

// Flush and shutdown NLog
logger.Info("Shutting down NLog...");
LogManager.Shutdown();
