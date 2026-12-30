using DualView.Client.ProxyServices;
using DualView.Client.Services;
using DualView.Client.Utilities;
using DualView.Shared.Services;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Logging.AddProvider(new ServerLoggerProvider(builder.HostEnvironment.BaseAddress));

// There is only one user in the browser, so singleton and scoped mean the same thing
builder.Services.AddSingleton<LoginState>();
builder.Services.AddScoped(services => new HttpClient(new LoginRequiredHandler(
    services.GetRequiredService<LoginState>()))
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),

    // Uploading large files with a slow connection takes longer than the default
    Timeout = TimeSpan.FromMinutes(15),
});
builder.Services.AddScoped<LoginService>();
builder.Services.AddScoped<IClientDatabaseService, WebDatabaseProxy>();
builder.Services.AddScoped<IBackendAPI, WebAPIProxy>();
builder.Services.AddScoped<SignalRService>();
builder.Services.AddScoped<ISignalRService>(services => services.GetRequiredService<SignalRService>());
builder.Services.AddScoped<ScriptLoader>();
builder.Services.AddScoped<DialogService>();
builder.Services.AddScoped<IDialogService>(services => services.GetRequiredService<DialogService>());
builder.Services.AddScoped<ClipboardService>();
builder.Services.AddScoped<ViewerService>();
builder.Services.AddScoped<MediaVersions>();
builder.Services.AddScoped<MediaGridRegistry>();

await builder.Build().RunAsync();
