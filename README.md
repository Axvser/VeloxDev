<div align="center">

<img src="Assets/veloxdev-logo.png" width="96" height="96" alt="VeloxDev logo">

# VeloxDev

**A node-editor and workflow-engine framework for .NET.**

[![NuGet](https://img.shields.io/nuget/v/VeloxDev.Core?logo=nuget&label=NuGet)](https://www.nuget.org/packages/VeloxDev.Core)
[![Claude Code](https://img.shields.io/badge/Claude%20Code-skills-d97757)](skills/)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)

<img src="Assets/veloxdev-promo.gif" width="100%" alt="VeloxDev: build a workflow graph, compile it, and run it through the CLI">

<sub>**VeloxDev in 18 seconds** · build the graph, compile it, run it from the terminal.</sub>

</div>

## Workflow — the core idea

A partial node class becomes a node card; slot channels limit the wiring; edits are commands; the compiler turns the tree into chain, branch and parallel segments. The same graph runs in the editor, in CI, and through the CLI/MCP server.

## Skills

Each capability ships as a Claude Code skill:

- [`veloxdev-create-workflow`](skills/veloxdev-create-workflow/) — trees, slots, links, compile and run.
- [`veloxdev-write-viewmodels`](skills/veloxdev-write-viewmodels/) — write the node, not the plumbing.
- [`veloxdev-create-animation`](skills/veloxdev-create-animation/) — motion as transitions.
- [`veloxdev-switch-themes`](skills/veloxdev-switch-themes/) — one palette, any surface.
- [`veloxdev-tick-loop`](skills/veloxdev-tick-loop/) — a frame loop for any class.
- [`veloxdev-add-aspects`](skills/veloxdev-add-aspects/) — cross-cutting behaviour without editing the member body.
- [`veloxdev-drive-workflow-with-ai`](skills/veloxdev-drive-workflow-with-ai/) — the Agent edits the same graph through the same commands.
- [`veloxdev-use-workflow-cli`](skills/veloxdev-use-workflow-cli/) — load, inspect, edit, compile and run from a terminal or CI.

## CLI and MCP

`veloxdev` loads a workflow archive with its component assemblies, exposes the native tools over stdio or authenticated HTTP MCP, compiles and runs the graph in an isolated worker, and manages redirects, checkpoints and logs. `veloxdev init` creates the first empty archive. See [`skills/veloxdev-use-workflow-cli`](skills/veloxdev-use-workflow-cli/).

## Security and operations

Hardening options for the CLI and its HTTP MCP transport:

- **HTTP transport** — `--http-host`, `--http-token-file`, `--http-rate-limit`, `--http-max-body-bytes`; TLS with `--http-cert` / `--http-cert-password`, or the PEM pair `--http-cert-pem` / `--http-key-pem`.
- **Access control** — `--read-only`, `--allow-tool`, `--deny-tool`.
- **Observability** — `--log-level`, `--log-format`, `--audit-file`, `--metrics`; the `/health`, `/ready` and `/metrics` endpoints.
- **Limits** — `--max-result-chars`, `--worker-max-memory-mb`, `--save-lock-timeout-ms`.
- **Packages** — `--strict-security` enables the stricter profile, including mandatory package signature verification.

See [SECURITY.md](SECURITY.md) for reporting and supported versions.

## Version and support

`veloxdev --version` prints the CLI version; `veloxdev doctor` checks the host environment. Release notes are in [CHANGELOG.md](CHANGELOG.md). Support routes are in [SUPPORT.md](SUPPORT.md), contribution rules in [CONTRIBUTING.md](CONTRIBUTING.md), and the archive manifest schema in [manifest.schema.json](Src/Cli/VeloxDev.Cli/manifest.schema.json).

## Packages

```powershell
dotnet add package VeloxDev.Core              # the graph model + engine, no UI
dotnet add package VeloxDev.WPF               # one adapter (brings Core)
dotnet add package VeloxDev.Extensions.Agent    # optional — the AI surface
dotnet add package VeloxDev.Extensions.Execution # optional — checkpoints and idempotency ledger
dotnet tool install --global VeloxDev.Cli     # optional — terminal host and MCP server
```

| Platform | Package               | Targets                                                                                |
| -------- | --------------------- | -------------------------------------------------------------------------------------- |
| WPF      | `VeloxDev.WPF`      | `netframework4.6.1` · `net5.0-windows` · `netcoreapp3.0` · `net8.0-windows` |
| Avalonia | `VeloxDev.Avalonia` | `netstandard2.0` · `net6.0` · `net8.0`                                         |
| WinUI    | `VeloxDev.WinUI`    | `net8.0-windows10.0.19041.0` · `net10.0-windows10.0.19041.0`                      |
| MAUI     | `VeloxDev.MAUI`     | `net10.0` · `net10.0-windows10.0.19041.0`                                         |
| WinForms | `VeloxDev.WinForms` | `netframework4.6.1` · `net5.0-windows` · `netcoreapp3.0` · `net8.0-windows` |
| Razor    | `VeloxDev.Razor`    | `net6.0` · `net8.0`                                                               |
| Jalium   | `VeloxDev.Jalium`   | `net10.0`                                                                            |

`VeloxDev.Core` targets `netstandard2.0` through `net8.0` and declares `IsAotCompatible` on `net8.0`; trimming and AOT remain per-platform realities.

### Generate the view suite

```powershell
dotnet new install VeloxDev.WPF.Templates
dotnet new wpf-v-node -n NodeView -ns MyApp.Views
```

<details>
<summary>All seven roles, and the prefix for each adapter</summary>

```powershell
dotnet new wpf-v-tree      -n WorkflowView     -ns MyApp.Views
dotnet new wpf-v-node      -n NodeView         -ns MyApp.Views
dotnet new wpf-v-slot      -n SlotView         -ns MyApp.Views
dotnet new wpf-v-link      -n LinkView         -ns MyApp.Views
dotnet new wpf-v-selector  -n TemplateSelector -ns MyApp.Views
dotnet new wpf-v-decorator -n GridDecorator    -ns MyApp.Views
dotnet new wpf-v-minimap   -n MinimapOverlay   -ns MyApp.Views
```

The other adapters use `ava-v-*`, `winui-v-*`, `maui-v-*`, `winforms-v-*`, `razor-v-*` and `jalium-v-*`.

</details>

## Workflow in code

The whole loop: a node, a wire, a compile and a run.

```csharp
[WorkflowBuilder.Node<BiasNodeHelper>]
public partial class BiasNodeViewModel
{
    public BiasNodeViewModel() => InitializeWorkflow();
    [VeloxProperty] public partial SlotViewModel Input { get; set; }
    [VeloxProperty] public partial SlotViewModel Output { get; set; }
}

tree.CreateNodeCommand.Execute(bias);
tree.SendConnectionCommand.Execute(ticker.Output);
tree.ReceiveConnectionCommand.Execute(bias.Input);

var compiler = new CompilerViewModel();
var graph = (await compiler.CompileAsync(ticker, CompileRole.Root)).Single();
var session = new RuntimeContext { Data = "seed" };
await new RuntimeEngine().RunAsync(graph, session, CancellationToken.None);
```

`BiasNodeHelper.ReceiveAsync` is the node's computation; the generator writes the rest.

- `CompileRole.Terminal` compiles the ancestor cone for one node instead of walking downstream.
- Branches compile to router segments, fan-out to parallel segments with keyed joins, and loops are redirects, not cycles.
- `ValidateConnection` is the host's rule; drag-time previews use it and report a reason.
- `SlotEnumerator<T>` + `[SlotSelectors]` rebuild a node's ports when its configuration changes.

## Also in Core

| Layer                   | What it gives you                                                                                                                                  |
| ----------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| **MVVM**          | Generated observable properties and async, cancellable commands — no `INotifyPropertyChanged` boilerplate                                       |
| **Transition**    | Timelines, easing, keyframes and scheduling — the animation engine the adapters share                                                              |
| **Theme**         | Runtime theme switching that animates between states instead of snapping                                                                           |
| **AOP**           | Generated aspect interfaces with runtime proxies — intercept a member without touching the class that declares it                                   |
| **Tickable**      | A frame-driven lifecycle loop with a fixed-step pump beside the variable one                                                                       |
| **Serialization** | A closed-world archiver with generated readers and writers — no reflection, and an unseen type fails loudly instead of serializing an empty shell |

<details>
<summary><b>Repository map</b></summary>

| Path                                                                    | What it holds                                                            |
| ----------------------------------------------------------------------- | ------------------------------------------------------------------------ |
| [`Src/Core/VeloxDev.Core`](Src/Core/VeloxDev.Core)                     | The model, canvas mechanics, compiler, runtime and the supporting layers |
| [`Src/Extensions/VeloxDev.Extensions.Agent`](Src/Extensions/VeloxDev.Extensions.Agent) | The Agent, MCP, skills and sub-agents — additive to Core                |
| [`Src/Extensions/VeloxDev.Extensions.Execution`](Src/Extensions/VeloxDev.Extensions.Execution) | File checkpoints, idempotency ledger and compiled-graph documents — no AI |
| [`Src/Adapters/`](Src/Adapters/)                                       | The seven platform adapters                                              |
| [`Src/Templates/`](Src/Templates/)                                     | The seven `dotnet new` item-template packs                             |
| [`Src/Generators/`](Src/Generators/)                                   | The Roslyn generator                                                     |
| [`Examples/`](Examples/)                                               | A demo per feature per GUI, including trimmed-publish demos              |

</details>

## License

Released under the [MIT License](LICENSE.txt). © 2025 Axvser