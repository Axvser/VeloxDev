# Terminal task workflow

The `veloxdev task` commands use the same workspace and `.task.json` format as the MCP server.

## Start from an existing archive

```powershell
veloxdev task create --workspace C:/work --description "bias experiment" `
  --source-archive C:/work/project/workflow.vxwf `
  --manifest C:/work/project/workflow.vxwf.manifest.json `
  --assembly C:/work/project/lib/MyNodes.dll
```

`task create` copies the archive and assemblies into `tasks/<uuid>/source/`, generates a manifest that
records assemblies, packages and `rootType`, and hashes every copied file. It does not grant execution or
commands. `--manifest` defaults to the archive's `<archive>.manifest.json` sidecar; the manifest format is in
[tools.md](tools.md#import-sources-and-manifests). `--root-type` overrides the manifest's `rootType`,
`--request-id` makes creation idempotent, `--import-root` is repeatable, and `--plugin-allowlist` /
`--plugin-signer` apply the same import-time trust checks as the router (see [plugins.md](plugins.md#trust)).

## Start from an empty task

```powershell
veloxdev task create --workspace C:/work --description "scratch"
veloxdev task list --workspace C:/work
```

The empty archive is a `TreeDefaultViewModel`. Use the MCP editing tools, or import resources later:

```powershell
veloxdev task import --workspace C:/work --id <task-id> `
  --source-archive C:/work/project/workflow.vxwf `
  --assembly C:/work/project/lib/MyNodes.dll
```

`task import` requires the task to be closed; the next call that opens the task creates a fresh runtime
snapshot. It accepts `--manifest`, `--assembly`, `--root-type`, `--import-root`, `--plugin-allowlist` and
`--plugin-signer`.

## Component library

A component library is a class library targeting `net10.0` (or `netstandard2.0` with
`<LangVersion>latest</LangVersion>`). Reference `VeloxDev.Core`; its NuGet package resolves
`VeloxDev.Core.Generator` into the build. Add `VeloxDev.Cli.Protocol` when the library implements
`ICliPlugin` (see [plugins.md](plugins.md)).

```powershell
dotnet new classlib -n MyNodes -f net10.0
cd MyNodes
dotnet add package VeloxDev.Core
dotnet add package VeloxDev.Cli.Protocol      # only for ICliPlugin
```

```csharp
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Node<DoublerHelper>]
[DefaultSize(160, 80)]
public partial class DoublerNode
{
    public DoublerNode() => InitializeWorkflow();

    [VeloxProperty] public partial SlotDefaultViewModel InputSlot { get; set; }
    [VeloxProperty] public partial SlotDefaultViewModel OutputSlot { get; set; }
}

public sealed class DoublerHelper : NodeHelper<DoublerNode>
{
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
        => Task.FromResult<object?>(context.Input.Value is int value ? value * 2 : context.Input.Value);
}
```

- The class is `partial`, carries `[WorkflowBuilder.Node<THelper>]` (or the non-generic
  `[WorkflowBuilder.Node]` when an `IHelperLocator` supplies the helper), and calls `InitializeWorkflow()` in
  its constructor; the generator emits no constructor.
- Slot properties are written `[VeloxProperty] public partial <slot type> InputSlot { get; set; }` and
  `OutputSlot`; the generator creates the slots in `InitializeWorkflow()`.
- `THelper` derives from `NodeHelper<TNode>` and overrides
  `ReceiveAsync(ITaskContext context, CancellationToken ct)`; return the node's output payload.
- The node needs a public parameterless constructor to be created by `CreateNode` from its fully-qualified
  type name, and the generated module initializer registers it for `ListCreatableTypes`.
- Copy the built DLL into the workspace or an `--import-root` directory, then import it with `--assembly`
  (or list it in the archive manifest). Run it under `--allow-execution`.

## Inspect

```powershell
veloxdev task show --workspace C:/work --id <task-id>
veloxdev task list --workspace C:/work --query bias --json
```

`task list` prints id, creation time and description; `--query` filters the description, `--limit` defaults
to `50` (max `200`), and `--json` returns `{ "status": "ok", "total": n, "tasks": [...], "warnings": [...] }`.
`task show` prints the task metadata as JSON.

## Delete

```powershell
veloxdev task delete --workspace C:/work --id <task-id>
```

Soft delete moves the directory to `tasks/.trash`; `--permanent` deletes it. A task held open by a worker is
busy; close it first (`CloseTask` or wait for idle eviction).

## One-shot run and doctor

```powershell
veloxdev run --workspace C:/work --task <task-id> --start 0
veloxdev run --workspace C:/work --task <task-id> --start 3 --node-result --timeout-ms 60000
veloxdev doctor --workspace C:/work --json
```

`run` requires `--workspace`, `--task` and `--start`; it always enables node execution in the worker, opens
the task through the same worker protocol, and invokes `RunCompiledWorkflow` (or `GetNodeResult` with
`--node-result`). `--seed` passes the entry seed and `--timeout-ms` bounds the call. It exits `0` only when
the result's `status` is `ok`, and it does not persist edits. `run` also accepts `--sandbox`,
`--docker-image`, `--task-memory-mb`, `--task-cpu-percent`, `--task-max-processes`,
`--task-max-open-files`, `--allow-command`, `--allow-tool`, `--deny-tool`, `--read-only`, `--metrics`,
`--max-result-chars`, `--log-level` and `--log-format`.

`doctor` checks the workspace, task scan, atomic write, exclusive lock, sandbox backend and runtime. It
prints each check as a JSON object, or one object with `--json`; errors exit `1`, warnings alone exit `0`.
