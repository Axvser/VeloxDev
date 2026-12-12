# Tools

The router exposes one static list. Every task-scoped tool has a required `taskId`; management tools do not.

## Management

| Tool | Effect |
| --- | --- |
| `WorkspaceInfo` | Workspace root, surface hash, sandbox, limits, scan warnings. |
| `ListTasks` | Scan `.task.json`; query is a description substring; results are newest first. |
| `CreateTask` | Create a task directory; optionally import an archive, manifest and assemblies. |
| `DescribeTask` | Persistent metadata plus live worker state (`open`, `closed`, `faulted`). |
| `RenameTask` | Change a closed task's description. |
| `CloseTask` | Save (optional) and evict the worker. |
| `DeleteTask` | Close, then move to `tasks/.trash` or delete permanently. |
| `ResetTask` | Kill a faulted worker and clear its backoff. |
| `ImportTaskResources` | Replace a closed task's copied archive/manifest/assemblies. |

`CreateTask` and `ImportTaskResources` accept paths inside `--workspace` or an `--import-root`. They copy; they
never load from the source. The generated manifest records assemblies, packages and `rootType`, but not execution or
command grants.

## Task-scoped

The native library tools keep their names and parameters; the router adds `taskId`:

- Query: `ListNodes`, `GetAgentSelection` (host-selected nodes; empty in headless), `GetNodeDetail`, `GetTypeSchema`, `GetComponentContext`, `ListCreatableTypes`,
  `ValidateWorkflow`, compile/status tools, topology and traversal.
- Mutation: `CreateNode`, `CreateSlotOnNode`, `ConnectByProperty`, `PatchNodeProperties`, collection edits,
  `Undo` / `Redo`.
- Layout and analytics.
- Execution, only with `--allow-execution`: `RunCompiledWorkflow`, `GetNodeResult`, `StartCompiledWorkflow`,
  `ContinueCompiledWorkflow`, `GetCompiledRunStatus`, pause/resume/stop/list.
- Commands, only with `--allow-command`: `ExecuteCommandOnNode`, `ExecuteCommandById`.
- Archive/session: `ArchiveInfo`, `GetCapabilities`, `GetHostDiagnostics`, `SaveArchive`, `ApplyBatch`,
  `SetRedirectOnError`, `ClearRedirectOnError`, `GetAuditLog`, optional `GetMetrics`.

## Absent by design

`LoadArchive`, `LoadAssemblies`, `LoadWorkflow`, `LoadWorkflowFromFile`, `SaveWorkflowToFile`.

A task owns one archive. Resource changes are `ImportTaskResources` plus a fresh open; graph changes go through
the editing tools and `SaveArchive(taskId)`.

## Save semantics

- Editing changes worker memory.
- `SaveArchive(taskId)` writes `source/workflow.vxwf` atomically and updates revision/hash in `.task.json`.
- `CloseTask(save=true)` saves before eviction; `save=false` discards. Idle eviction saves by default.
- A crashed worker loses unsaved edits; the source directory is unchanged.

## Policy

`--read-only` removes mutation, layout, execution, redirect and archive-write tools. `--allow-tool` is an
allowlist; `--deny-tool` wins. Registration filters the advertised list and every invocation re-checks the policy,
so a cached client schema cannot call a removed tool.
