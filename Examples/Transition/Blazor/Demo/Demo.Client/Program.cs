using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using VeloxDev.WebAssembly;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
var host = builder.Build();

// Core.WebAssembly attaches the browser frame clock, visibility clock, wait scheduler and the TS bridge.
await WebAssemblyCore.AttachAsync(host.Services.GetRequiredService<IJSRuntime>());
await host.RunAsync();
