# Terminal task workflow

The `veloxdev task` commands use the same workspace and `.task.json` format as the MCP server.

## Start from an existing archive

```powershell
veloxdev task create --workspace C:/work --description "bias experiment" `
  --source-archive C:/work/project/workflow.vxwf `
  --manifest C:/work/project/workflow.vxwf.manifest.json `
  --assembly C:/work/project/lib/MyNodes.dll
```

`task create` copies the archive and assemblies into `tasks/<uuid>/source/`, generates a manifest that records
assemblies, packages and `rootType`, and hashes every copied file. It does not grant execution or commands.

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

`task import` requires the task to be closed. The next MCP call creates a fresh runtime snapshot.

## Component library

A component library is an ordinary `net8.0` class library referencing `VeloxDev.Core` (its NuGet package brings
`VeloxDev.Core.Generator`). Write `partial` node view models with `[WorkflowBuilder.Node<THelper>]`, slot
properties and `InitializeWorkflow()` in the constructor; helpers override `ReceiveAsync`. The worker loads the
library from its copied snapshot, and plugin services follow [plugins.md](plugins.md).

## Inspect

```powershell
veloxdev task show --workspace C:/work --id <task-id>
veloxdev task list --workspace C:/work --query bias --json
```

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

`run` opens the task through the same worker protocol and invokes `RunCompiledWorkflow` or `GetNodeResult`; it
exits `0` only when `status` is `ok`, and it does not persist edits. `doctor` checks the workspace, task scan,
atomic write, exclusive lock, sandbox backend and runtime.
