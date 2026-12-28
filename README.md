<div align="center">

<img src="Assets/veloxdev-logo.png" width="96" height="96" alt="VeloxDev logo">

# VeloxDev

**Backend-first node & dataflow workflow engine for .NET.**

[![GitHub](https://img.shields.io/github/stars/Axvser/VeloxDev?logo=github&label=GitHub)](https://github.com/Axvser/VeloxDev)
[![NuGet](https://img.shields.io/nuget/v/VeloxDev.Core?logo=nuget&label=NuGet)](https://www.nuget.org/packages/VeloxDev.Core)
[![Claude Code](https://img.shields.io/badge/Claude%20Code-skills-d97757)](skills/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)

<img src="Assets/veloxdev-promo.gif" width="100%" alt="VeloxDev tour: graph, view model, four layers, telemetry, agent, CLI, adapters">

<sub>**The VeloxDev tour**</sub>

</div>

## Setup

Install the CLI — `dotnet tool` works on Windows, macOS and Linux; it requires the .NET 10 or newer SDK:

```powershell
dotnet tool install --global VeloxDev.Cli
```

The CLI also installs skills and item templates; its commands and options are documented in [Src/Cli/VeloxDev.Cli/README.md](Src/Cli/VeloxDev.Cli/README.md).

## MCP

### stdio

`veloxdev mcp --workspace C:/work` speaks MCP over stdio; put it in `.mcp.json` at the project root:

```json
{
  "mcpServers": {
    "veloxdev": {
      "command": "veloxdev",
      "args": ["mcp", "--workspace", "C:/work", "--allow-execution"]
    }
  }
}
```

### Remote (Streamable HTTP)

Server side — run it in its own process:

```powershell
veloxdev mcp --workspace C:/work --http --http-token-file C:/work/veloxdev-token.txt --allow-execution
```

It binds `127.0.0.1:8787` by default and accepts `Authorization: Bearer <token>` using the first non-empty line of the token file. Add `--http-cert` (PKCS#12) or `--http-cert-pem` + `--http-key-pem` for HTTPS; a non-loopback bind needs `--strict-security`.

Client side — `.mcp.json`:

```json
{
  "mcpServers": {
    "veloxdev": {
      "type": "http",
      "url": "http://127.0.0.1:8787/",
      "headers": {
        "Authorization": "Bearer ${VELOXDEV_MCP_TOKEN}"
      }
    }
  }
}
```

Set `VELOXDEV_MCP_TOKEN` in the client environment to the same token.

## Quick start

```powershell
dotnet add package VeloxDev.WPF
dotnet add package VeloxDev.Extensions.DependencyInjection
dotnet add package VeloxDev.Extensions.Telemetry
```

**Component** · **Helper** · **View** · **DI**

### Component

```csharp
[WorkflowBuilder.Node<BiasNodeHelper>]
public partial class BiasNodeViewModel : ICompileEntryPoint
{
    public BiasNodeViewModel()
    {
        InitializeWorkflow();   // registers the instance with the entry-point registry
        OpenEntryPoint();       // valid from construction; call CloseEntryPoint when it stops being one
    }

    [VeloxProperty] public partial SlotViewModel Input { get; set; }
    [VeloxProperty] public partial SlotViewModel Output { get; set; }
}
```

### Helper

```csharp
public sealed class BiasNodeHelper : NodeHelper<BiasNodeViewModel>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>(context.Input.Value);
}
```

### View

```powershell
dotnet new install VeloxDev.WPF.Templates
dotnet new wpf-v-node -n NodeView -ns MyApp.Views
```

### DI

```csharp
builder.Services.AddVeloxDev(workflow =>
{
    // Application — process-wide services
    workflow.ApplicationServices.AddSingleton<MyClock>();
    workflow.ApplicationServices.AddSingleton<MyTelemetryContext>();

    // Graph — per-tree caches, locators and session state
    workflow.GraphServices.AddSingleton<IHelperLocator, MyHelperLocator>();
    workflow.GraphServices.AddSingleton<IBindingLocator, MyBindingLocator>();
    workflow.GraphServices.AddScoped<MySession>();

    // Runtime — per compiled run
    workflow.RuntimeServices.AddScoped<IExecutionCheckpointStore>(
        _ => new FileCheckpointStore("run.checkpoint.json"));
    workflow.RuntimeServices.AddSingleton(new RuntimeOptions
    {
        MaxParallelBranches = 8,
        RunTimeout = TimeSpan.FromMinutes(10),
        NodeTimeout = TimeSpan.FromSeconds(30),
    });

    // Compile — per CompileAsync call
    workflow.CompileTimeServices.AddTransient<MyCompileCache>();
    workflow.CompileTimeServices.AddSingleton<MyCompilePolicy>();
});

// The same container also owns the OTLP exporter.
builder.Services.AddVeloxTelemetry(o =>
    o.OtlpEndpoint = new Uri("http://localhost:4318"));

var app = builder.Build();
tree.Services(app.Services);

var graphs = await WorkflowEngine.CompileAsync(tree);
using var run = tree.CreateRunContext(); // 等价于 WorkflowRunContext.Create(tree)
var outcome = await WorkflowEngine.RunAsync(graphs[0], run.Context);
```

Each block registers services at the lifetime that owns them; the node class and helper are ordinary code, and the view is an item template.

## License

Released under the [MIT License](LICENSE.txt). © 2025 Axvser
