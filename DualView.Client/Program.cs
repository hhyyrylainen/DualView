using DualView.Client.ProxyServices;
using DualView.Client.Services;
using DualView.Shared.Services;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<IClientDatabaseService, WebDatabaseProxy>();
builder.Services.AddScoped<ISignalRService, SignalRService>();

await builder.Build().RunAsync();
