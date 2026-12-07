<div align="center">

<img src="Assets/veloxdev-logo.png" width="96" height="96" alt="VeloxDev logo">

# VeloxDev

**Backend-first node & dataflow workflow engine for .NET.**

[![NuGet](https://img.shields.io/nuget/v/VeloxDev.Core?logo=nuget&label=NuGet)](https://www.nuget.org/packages/VeloxDev.Core)
[![Claude Code](https://img.shields.io/badge/Claude%20Code-skills-d97757)](skills/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)

<img src="Assets/veloxdev-promo.gif" width="100%" alt="VeloxDev tour: graph, view model, four layers, telemetry, agent, CLI, adapters">

<sub>**The VeloxDev tour**</sub>

</div>

## Skills

Install or update every skill in one line:

```powershell
irm https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -OutFile fetch_skills.py; py -3 fetch_skills.py --dest $HOME\.claude\skills
```

The manifest makes later runs incremental: rerun the same line to add new skills, update changed ones and remove ones that left the repository.

## CLI (MCP)

```powershell
dotnet tool install --global VeloxDev.Cli || dotnet tool update --global VeloxDev.Cli
```

`veloxdev init --archive workflow.vxwf` creates the archive, `veloxdev mcp --archive workflow.vxwf` exposes the same graph over MCP, and `veloxdev doctor` checks the host.

Claude Code reads the server from `mcpServers`. The `command` / `args` form below is **stdio**: the client starts `veloxdev` as a child process. Put this in `.mcp.json` at the project root (drop `--assembly` when the archive and manifest already carry the components):

```json
{
  "mcpServers": {
    "veloxdev": {
      "command": "veloxdev",
      "args": [
        "mcp",
        "--archive", "C:/work/workflow.vxwf",
        "--assembly", "C:/work/lib/MyNodes.dll",
        "--workspace", "C:/work",
        "--allow-execution"
      ]
    }
  }
}
```

`--archive` is required for `mcp` and `run`; `doctor` can run without it. The other flags are optional.

| Argument                                             | Required                            | Meaning                                                                                                                                                                     |
| ---------------------------------------------------- | ----------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `--archive <path>`                                 | **Yes** for `mcp` / `run` | The workflow document produced by the library's serializer. `mcp` and `run` only load an existing archive; `veloxdev init --archive <path>` creates one.              |
| `--manifest <path>`                                | No                                  | Archive manifest; defaults to `<archive>.manifest.json` when that file exists. It carries assemblies, packages, allowed commands and permissions.                         |
| `--assembly <path>`                                | No, repeatable                      | A dependency assembly loaded before the archive is read. Use it when the archive references component types not already in the manifest. Loading an assembly runs its code. |
| `--workspace <dir>`                                | No                                  | Require every user file path (archive, manifest, assemblies, checkpoint, log, save) to stay inside this existing directory.                                                 |
| `--allow-execution`                                | No                                  | Expose the tools that run node business code. Without it (or `allowExecution` in the manifest), execution tools are absent.                                               |
| `--read-only` / `--allow-tool` / `--deny-tool` | No                                  | Static MCP tool-surface policy; `--deny-tool` wins over `--allow-tool`.                                                                                                 |
| `--http` / `--http-token-file <path>`            | No                                  | Serve Streamable HTTP/SSE instead of stdio. `--http` requires a bearer token.                                                                                             |

### HTTP transport

Run the server in its own process (it is not spawned by the client):

```powershell
veloxdev mcp --http --archive C:/work/workflow.vxwf --http-token-file C:/work/veloxdev-token.txt --workspace C:/work --allow-execution
```

It binds `127.0.0.1:8787` by default. The MCP endpoint is `/`; `/health` and `/ready` are unauthenticated, while the MCP endpoint and `/metrics` require `Authorization: Bearer <token>`.

Claude Code `.mcp.json` for the HTTP transport:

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

Set `VELOXDEV_MCP_TOKEN` in the client environment to the first line of the token file, so both sides present the same token. For HTTPS or a non-loopback bind, add `--http-cert` (PKCS#12) or `--http-cert-pem` + `--http-key-pem`, and use the `https://` URL.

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
public partial class BiasNodeViewModel
{
    public BiasNodeViewModel() => InitializeWorkflow();

    [VeloxProperty] public partial SlotViewModel Input { get; set; }
    [VeloxProperty] public partial SlotViewModel Output { get; set; }
}
```

### Helper

```csharp
public sealed class BiasNodeHelper : NodeHelper<BiasNodeViewModel>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>(context.Data);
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
    workflow.RuntimeServices.AddSingleton(new WorkflowRuntimeOptions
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
app.Services.UseVeloxDev();
using var run = WorkflowApp.CreateRun(tree);
```

Each block registers services at the lifetime that owns them; the node class and helper are ordinary code, and the view is an item template.

## License

Released under the [MIT License](LICENSE.txt). © 2025 Axvser
