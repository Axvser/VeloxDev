# Tools

The router exposes one static list. Every task-scoped tool has a required `taskId`; management tools do not.
The connected MCP client sees the tool names, descriptions and JSON schemas; the names and parameters below
are the ones you will pass.

Also exposed: MCP resources `veloxdev://workspace/info` (name `WorkspaceInfo`) and `veloxdev://tasks`
(name `Tasks`), and the prompt `workflow-task-operator` carrying the task-workspace instructions.

## Management

| Tool | Parameters and effect |
| --- | --- |
| `WorkspaceInfo` | No parameters. Workspace root, tasks directory, task count, scan warnings, tool-surface hash, sandbox, limits, import roots, worker pool settings. |
| `ListTasks` | `query?` (case-insensitive description substring), `offset` (default `0`), `limit` (default `50`, max `200`). Scans `.task.json`; results are newest first. |
| `CreateTask` | `description` (required), `requestId?` (idempotency key), `sourceArchive?`, `manifest?`, `assemblies?` (array of paths), `rootType?`. Creates a task directory; omitting `sourceArchive` creates an empty `TreeDefaultViewModel`; returns the task metadata including `id`. |
| `DescribeTask` | `taskId`. Persistent metadata plus live worker state (`open`, `closed`, `faulted`), pid, dirty flag, revision, failure count and backend. |
| `RenameTask` | `taskId`, `description`. Changes a closed task's description. |
| `CloseTask` | `taskId`, `save=true`. Saves before closing when `save=true`; `save=false` discards unsaved edits. |
| `DeleteTask` | `taskId`, `permanently=false`. Closes, then moves the directory to `tasks/.trash` or deletes it permanently. |
| `ResetTask` | `taskId`. Kills a faulted worker and clears its backoff; the on-disk source is unchanged. |
| `ImportTaskResources` | `taskId`, `sourceArchive` (required), `manifest?`, `assemblies?`, `rootType?`. Replaces a closed task's copied archive, manifest and assemblies; close the worker with `CloseTask` first. |

`CreateTask` and `ImportTaskResources` accept paths inside `--workspace` or an `--import-root`. Sources are
regular files (links rejected, a single file at most 512 MB). They copy; they never load from the source.
The generated task manifest records `assemblies`, `packages`, `rootType`, `allowExecution: false` and
`allowedCommands: []`; it never grants execution or commands.

## Import sources and manifests

A source archive may sit beside a sidecar manifest named `<archive>.manifest.json` (or pass one explicitly
with `manifest`/`--manifest`). The manifest is a JSON object:

```json
{
  "assemblies": ["lib/MyNodes.dll"],
  "packages": [
    { "id": "MyNodes.Helpers", "version": "1.2.3", "targetFramework": "net10.0", "sha256": "<64 hex>", "requireSignature": false }
  ],
  "rootType": "MyNodes.MyTree"
}
```

- `assemblies` are paths relative to the manifest's directory and must stay inside it.
- `packages` are pinned dependency declarations (`id` and exact `version` required; optional `targetFramework`,
  `sha256`, `requireSignature`).
- `rootType` is the concrete tree type when the archive does not carry a root `$type` marker; `rootType`
  passed to `CreateTask`/`ImportTaskResources` or `--root-type` on the CLI overrides it.
- `allowExecution` and `allowedCommands` in a source manifest are ignored by tasks; execution and command
  grants remain host flags.

## Task-scoped

The native library tools keep their names and parameters; the router adds `taskId`:

- Query: `ListNodes`, `GetAgentSelection` (host-selected nodes; empty in headless), `GetNodeDetail`,
  `GetNodeDetailById`, `GetTypeSchema`, `GetComponentContext`, `ListCreatableTypes`, `ListSlotProperties`,
  `ListComponentCommands`, `ReadComponentProperty`, `ResolveSlotId`, `GetEnumSlotByValue`, `ValidateWorkflow`,
  `CompileWorkflow`, `CompileNodeResult`, `GetCompileStatus`, `InspectPlan`, `InspectEngineGraph`,
  `GetFullTopology`, `SearchForward`, `SearchReverse`, `SearchAllRelative`, `GetWorkflowSummary`,
  `GetWorkflowState`, `ListConnections`, `GetLinkDetail`, `FindNodes`, `FindPath`, `GetNodeStatistics`.
- Mutation: `CreateNode`, `DeleteNode`, `CreateSlotOnNode`, `DeleteSlot`, `ConnectByProperty`, `ConnectSlots`,
  `ConnectSlotsById`, `DisconnectSlots`, `DisconnectSlotsById`, `PatchNodeProperties`, `PatchComponentById`,
  collection edits (`AddSlotToCollection`, `RemoveSlotFromCollection`, `SetSlotChannel`,
  `SetEnumSlotChannel`, `SetEnumSlotCollection`, `ConnectEnumSlot`, ...), `MoveNode`, `ResizeNode`,
  `SetNodePosition`, `Undo`, `Redo`.
- Layout and analytics: `ArrangeLayout` (the only layout tool; the layout category is excluded from the
  read-only profile).
- Execution, only with `--allow-execution`: `RunCompiledWorkflow`, `GetNodeResult`,
  `StartCompiledWorkflow`, `ContinueCompiledWorkflow`, `GetCompiledRunStatus`, `PauseCompiledRun`,
  `ResumeCompiledRun`, `StopCompiledRun`, `ListCompiledRuns`, `ClearFinishedRuns`, `GetExecutionLog`,
  `SetRedirectOnError`, `ClearRedirectOnError`.
- Commands, only with `--allow-command <name>`: `ExecuteCommandOnNode`, `ExecuteCommandById`.
- Archive/session: `ArchiveInfo`, `GetCapabilities`, `GetHostDiagnostics`, `SaveArchive`, `ApplyBatch`,
  `GetAuditLog`, and `GetMetrics` when `--metrics` is enabled.

Core signatures:

- `CreateNode(fullTypeName, left = 0, top = 0, width = 0, height = 0)` — `fullTypeName` is the
  fully-qualified node type; `0` size uses `[DefaultSize]` or `300×260`; position auto-offsets to avoid
  overlap. Returns the new node index.
- `ConnectByProperty(senderNodeIndex, senderProperty, receiverNodeIndex, receiverProperty,
  senderCollectionIndex = 0, receiverCollectionIndex = 0)`.
- `PatchNodeProperties(nodeIndex, jsonPatch)` — `jsonPatch` is a JSON object such as `{"Title":"New"}`;
  command-backed, framework-managed and generated slot properties are rejected; patches are not undoable.
- `CompileWorkflow(startNodeIndex, role = "Root", mode = "Auto", maxLoopIterations = 8,
  allowUnboundedCycles = false, summaryOnly = false)`.
- `RunCompiledWorkflow(startNodeIndex, seed = null, timeoutMs = null, maxLogEntries = 40, maxLogChars = 0)`.
- `SaveArchive(path = null, dryRun = false, backup = true, compact = true)` — in task mode `path` is ignored
  and the target is `source/workflow.vxwf`.
- `ExecuteCommandOnNode(nodeIndex, commandName, jsonParameter = null)` and
  `ExecuteCommandById(runtimeId, commandName, jsonParameter = null)` — the `Command` suffix is optional;
  `ListComponentCommands` lists available commands and the host must allowlist the command with
  `--allow-command`.
- `ApplyBatch(operationsJson, stopOnError = false)` — JSON array such as
  `[{"tool":"CreateNode","arguments":{"fullTypeName":"MyNodes.DoublerNode"}}]`; only Mutation and Layout calls
  are accepted, at most 100, and task workers refuse `stopOnError=true`.

`GetCapabilities(taskId)` returns the exposed tool names, execution mode and result cap; `ArchiveInfo(taskId)`
describes the archive; `ListCreatableTypes(taskId)` returns `nodeTypes[].fullName` for `CreateNode`.

## Minimal end-to-end sequence

Assume the workspace is `C:/work` and a compiled component library (see
[terminal.md](terminal.md#component-library)) is copied to `C:/work/lib/MyNodes.dll` containing
`MyNodes.DoublerNode`.

1. `ListTasks()` — confirm the workspace is reachable.
2. `CreateTask(description: "doubler demo", assemblies: ["C:/work/lib/MyNodes.dll"])` — take the id from the
   returned `task.id`.
3. `ListCreatableTypes(taskId)` — confirm `MyNodes.DoublerNode` appears in `nodeTypes`.
4. `CreateNode(taskId, fullTypeName: "MyNodes.DoublerNode", left: 60, top: 60)` and a second call with
   `left: 320` — nodes `0` and `1`.
5. `ConnectByProperty(taskId, senderNodeIndex: 0, senderProperty: "OutputSlot", receiverNodeIndex: 1,
   receiverProperty: "InputSlot")`.
6. `ValidateWorkflow(taskId)`, then `CompileWorkflow(taskId, startNodeIndex: 0)`.
7. `RunCompiledWorkflow(taskId, startNodeIndex: 0, seed: "hello")` — requires `--allow-execution` on the host.
8. `SaveArchive(taskId)` — writes `source/workflow.vxwf`; `CloseTask(taskId, save: true)` evicts the worker.

## Absent by design

`LoadArchive`, `LoadAssemblies`, `LoadWorkflow`, `LoadWorkflowFromFile`, `SaveWorkflowToFile`.

A task owns one archive. Resource changes are `ImportTaskResources` plus a fresh open; graph changes go
through the editing tools and `SaveArchive(taskId)`.

## Save semantics

- Editing changes worker memory.
- `SaveArchive(taskId)` writes `source/workflow.vxwf` atomically and updates revision/hash in `.task.json`.
- `CloseTask(save=true)` saves before eviction; `save=false` discards. Idle eviction saves by default.
- A crashed worker loses unsaved edits; the source directory is unchanged.

## Policy

`--read-only` keeps only tools classified read-only: it removes mutation, layout, execution, command,
redirect and archive-write tools. `--allow-tool` is an allowlist; `--deny-tool` wins. Registration filters
the advertised list and every invocation re-checks the policy, so a cached client schema cannot call a
removed tool.
