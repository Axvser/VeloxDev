---
name: veloxdev-use-workflow-cli
description: Operate a VeloxDev task workspace through the single MCP server exposed by VeloxDev.Cli. The server loads once, exposes one static tool list, and routes every task-scoped call by taskId to an isolated worker process. Use when an MCP client should create, inspect, edit, compile, run, save or close workflow tasks; when installing or configuring VeloxDev.Cli; or when managing the same workspace from a terminal.
---

## Responsibility

Drive workflow **tasks** inside one workspace without a GUI and without editing archive JSON by hand.

The host is one MCP server. It does not load a task's archive or component assemblies itself; every task-scoped
call is routed to that task's worker process. A task is a directory under `<workspace>/tasks/<uuid>/` with its own
`.task.json`, `source/` copy and disposable `runtime/` snapshot.

## What it is

⚙ **One MCP, one static tool list.** The server is loaded once. Tool names and parameter schemas are a function of
host flags, never of task content. Every task-scoped tool requires `taskId`; management tools do not.

⚙ **A task owns one archive.** `CreateTask` optionally imports an archive, its sidecar manifest and assemblies.
The worker loads a copy from `source/`; the canonical archive is saved back with `SaveArchive(taskId)`.
`LoadArchive`, `LoadAssemblies`, `LoadWorkflow` and the file-based save/load tools are not on the surface.

⚙ **Isolation is process-level.** One worker per open task. Windows uses a Job Object, Linux cgroup v2/rlimits,
macOS rlimits, and Docker an optional one-container-per-task backend. A crash or hang kills only that worker.

⚙ **Execution is a host grant.** `--allow-execution` exposes node execution; `--allow-command` exposes the generic
component-command tools. A task manifest cannot add either. It can only supply resources and `rootType`.

## Obtain

```powershell
dotnet tool install --global VeloxDev.Cli
veloxdev --version
```

The CLI is a framework-dependent `net8.0` tool. `veloxdev mcp --help` lists the task-mode flags.

## Maintain

```powershell
veloxdev update --check
veloxdev update --list
veloxdev skills install --dest <skills-root>
veloxdev skills check   --dest <skills-root>
veloxdev templates list
veloxdev templates install --platform <p>... | --all
veloxdev templates update  --platform <p>... | --all
```

`update` reads the NuGet V3 service index; `--list` prints every published version with its channel, publish date,
listed state and whether it is installed, and `--check` exits `1` when a newer stable exists. `skills` fetches the
skills tree from GitHub, writes through `.veloxdev-skills.json`, and uses the same manifest and JSON result as
`fetch_skills.py`; `--dry-run` and `--check` never write. `templates` manages the seven item-template packs
through `dotnet new`: it compares the installed nupkg with each pack's NuGet latest, removes a local folder mount
of the same pack before installing, and never embeds template content. `--hive <dir>` selects a disposable
template hive for testing.

## Configure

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

`--workspace` is required and is the only path root. Add `--import-root <dir>` when task creation must copy from
a second read-only source tree. `--http` switches to Streamable HTTP and requires a bearer token.

## Operating loop

1. **Orient** — `WorkspaceInfo`, `ListTasks`.
2. **Create or select** — `CreateTask(description, sourceArchive?, assemblies?)` returns an id; `DescribeTask`
   shows persistent metadata and live worker state.
3. **Act** — call the native tools with that `taskId`: `ListNodes`, `GetNodeDetail`, `CreateNode`,
   `ConnectByProperty`, `PatchNodeProperties`, `ValidateWorkflow`, `CompileWorkflow`, `RunCompiledWorkflow`.
4. **Save** — `SaveArchive(taskId)` writes `source/workflow.vxwf` atomically and updates revision/hash.
5. **Close** — `CloseTask(taskId, save=true)` saves and evicts; `save=false` discards in-memory edits.
6. **Recover** — `ResetTask(taskId)` clears a faulted backoff; `DeleteTask` moves the task to `tasks/.trash`.

Terminal equivalents are in [references/practices/terminal.md](references/practices/terminal.md).

## Rules that decide success

⚙ **Never invent a task id.** Take it from `CreateTask` or `ListTasks`; an unknown id is rejected before a worker
starts.

⚙ **The surface does not change per task.** Do not look for per-task tool names or per-task parameters. Task
details come from data tools (`ArchiveInfo(taskId)`, `GetCapabilities(taskId)`, `ListCreatableTypes(taskId)`) and
from task metadata.

⚙ **Save before close.** Editing changes the worker's memory only. A crash, eviction or `CloseTask(save=false)`
loses unsaved edits.

⚙ **The source directory is never loaded.** Imports are copied, hashed and verified; workers load
`runtime/<openId>/`. Editing `source/lib` while a task is open is not visible until the task is reopened.

⚙ **One writer per task.** Opening a task takes `.lock`; a second writer gets busy. Close or delete through the
tools instead of editing its files.

⚙ **Windows/Docker paths are host paths.** `--workspace` and task resources use the host path form. Docker maps
the task directory to `/workspace/tasks/<id>` internally; do not pass container paths to the MCP tools.

⚙ **Node code must not write to stdout.** The worker uses stdout only to announce its control port; write through
`IRuntimeContext.Log` or stderr. See [references/pitfalls/runtime.md](references/pitfalls/runtime.md).

## References

- [references/practices/launch.md](references/practices/launch.md) — install, MCP/HTTP configuration, sandbox and limit flags.
- [references/practices/tools.md](references/practices/tools.md) — management tools, task-scoped tools, excluded tools and policy.
- [references/practices/terminal.md](references/practices/terminal.md) — task CLI, importing a component library and the first archive.
- [references/practices/plugins.md](references/practices/plugins.md) — `ICliPlugin` services inside a task worker, and import-time trust.
- [references/pitfalls/runtime.md](references/pitfalls/runtime.md) — observed failures and their fixes.
