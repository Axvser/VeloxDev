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

Install or update every skill.

Windows PowerShell:

```powershell
irm https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -OutFile fetch_skills.py; python fetch_skills.py --dest $HOME\.claude\skills
```

macOS / Linux:

```bash
curl -fsSL https://raw.githubusercontent.com/Axvser/VeloxDev/master/skills/veloxdev-install-skills/scripts/fetch_skills.py -o fetch_skills.py
python3 fetch_skills.py --dest ~/.claude/skills
```

Requires Python 3.7+; on Windows `py -3` is equivalent when the Python launcher is installed. The manifest records which files it manages, so rerunning the same commands writes new and changed files and removes the files of skills that left the repository.

## CLI (MCP)

Windows PowerShell:

```powershell
dotnet tool install --global VeloxDev.Cli
if ($LASTEXITCODE -ne 0) { dotnet tool update --global VeloxDev.Cli }
```

macOS / Linux:

```bash
dotnet tool install --global VeloxDev.Cli || dotnet tool update --global VeloxDev.Cli
export PATH="$PATH:$HOME/.dotnet/tools"
```

Requires the .NET 8 or newer SDK to install; the tool runs on .NET 8 or newer. On Unix the global tool lands in `~/.dotnet/tools`; add it to `PATH` as shown.

`veloxdev mcp --workspace C:/work` starts the one MCP server. It is loaded once, exposes one static tool list, and routes every task-scoped call by `taskId` to an isolated worker. Tasks live under `C:/work/tasks/<uuid>/`; `ListTasks` and `CreateTask` manage them.

Claude Code reads the server from `mcpServers`. The `command` / `args` form below is **stdio**; put it in `.mcp.json` at the project root:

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

The task flow is:

1. `ListTasks` or `CreateTask`; the returned id is the task's identity.
2. Every graph tool takes `taskId`; there is no per-task tool list.
3. `SaveArchive(taskId)` writes the in-memory graph to `source/workflow.vxwf`.
4. `CloseTask(taskId, save)` evicts the worker; a crash loses unsaved edits.

| Argument                                                                                          | Required       | Meaning                                                                                                                                           |
| ------------------------------------------------------------------------------------------------- | -------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- |
| `--config <path>`                                                                                | No             | Optional host config JSON. Command-line options win; paths inside the file resolve from its directory. Host keys only: no archive/assembly keys, no inline token. |
| `--workspace <dir>`                                                                             | **Yes**  | The only path root. Tasks live under `<dir>/tasks/`; imports stay inside it unless `--import-root` adds a read-only source root.              |
| `--sandbox <mode>`                                                                              | No             | `auto`, `native`, `windows`, `docker` or `best-effort`. Native uses Job Objects on Windows, cgroups/rlimits on Linux, rlimits on macOS. |
| `--task-memory-mb`, `--task-cpu-percent`, `--task-max-processes`, `--task-max-open-files` | No             | Hard per-worker limits.                                                                                                                           |
| `--max-task-workers`, `--task-idle-minutes`, `--task-call-timeout-ms`                       | No             | Worker pool and watchdog settings.                                                                                                                |
| `--allow-execution`                                                                             | No             | Expose the tools that run node business code. A task manifest cannot grant this.                                                                  |
| `--allow-command <name>`                                                                        | No, repeatable | Expose the generic component-command tools.                                                                                                       |
| `--read-only` / `--allow-tool` / `--deny-tool`                                              | No             | Static MCP tool-surface policy; `--deny-tool` wins.                                                                                             |
| `--plugin-allowlist <path>` / `--plugin-signer <thumbprint>`                                  | No             | Host-side trust. Both are checked before a task import copies an assembly.                                                                        |
| `--http` / `--http-token-file <path>`                                                         | No             | Serve the Streamable HTTP transport instead of stdio. `--http` requires a bearer token.                                                         |

### HTTP transport

Run the server in its own process (it is not spawned by the client):

```powershell
veloxdev mcp --workspace C:/work --http --http-token-file C:/work/veloxdev-token.txt --allow-execution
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

Set `VELOXDEV_MCP_TOKEN` in the client environment to the first non-empty line of the token file, so both sides present the same token. To serve HTTPS, add `--http-cert` (PKCS#12) or `--http-cert-pem` + `--http-key-pem` and use the `https://` URL. A non-loopback bind works without TLS, but it exposes the unauthenticated probes and the bearer token; `--strict-security` requires HTTPS outside loopback.

### Task CLI

The same workspace can be managed without an MCP client:

```powershell
veloxdev task create --workspace C:/work --description "bias experiment" --source-archive C:/work/project/workflow.vxwf
veloxdev task list --workspace C:/work
veloxdev task import --workspace C:/work --id <task-id> --source-archive C:/work/project/workflow.vxwf --assembly C:/work/project/lib/MyNodes.dll
veloxdev task delete --workspace C:/work --id <task-id> --permanent
```

`task create` copies the archive, its sidecar manifest and every named assembly into `source/`; the worker loads a disposable copy under `runtime/`, so the original DLLs are never locked. The imported manifest carries `rootType` and package declarations, but not execution or command grants.

## Quick start

Windows (WPF):

```powershell
dotnet add package VeloxDev.WPF
dotnet add package VeloxDev.Extensions.DependencyInjection
dotnet add package VeloxDev.Extensions.Telemetry
```

macOS / Linux (Avalonia):

```bash
dotnet add package VeloxDev.Avalonia
dotnet add package VeloxDev.Extensions.DependencyInjection
dotnet add package VeloxDev.Extensions.Telemetry
```

WPF is Windows-only; the WPF packages and `wpf-v-*` templates are for Windows. On macOS/Linux use Avalonia and `ava-v-*`.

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

Windows (WPF):

```powershell
dotnet new install VeloxDev.WPF.Templates
dotnet new wpf-v-node -n NodeView -ns MyApp.Views
```

macOS / Linux (Avalonia):

```bash
dotnet new install VeloxDev.Avalonia.Templates
dotnet new ava-v-node -n NodeView -ns MyApp.Views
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
