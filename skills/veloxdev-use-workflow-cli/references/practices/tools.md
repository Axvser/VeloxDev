# The tool surface

The inspection and editing tools are the library's own `AIFunction`s; an MCP client sees their names and
schemas unchanged. The CLI adds the archive-level, redirect and isolated-worker tools. Tools not listed as
always-available depend on launch flags.

## Context and session

| Tool | Use |
|---|---|
| `ArchiveInfo` | Archive path, root type, node/link counts, execution mode, redirect target, checkpoint and log files, loaded assemblies, plugin warnings, `pluginTrust`, startup `configFiles` / `projectConfig` / `configWarnings`, structured compatibility status, assembly copy/staging directory, task and run-log directories, and the runtime-ID scope. Call it first. |
| `LoadArchive` | Switch documents (isolated mode only; refused under `--single-archive`). Unsaved edits are discarded. Can load new assemblies first. |
| `SaveArchive` | Write the current graph atomically. No path = overwrite the loaded archive. Compact by default; `backup=false` skips the `.bak`, `compact=false` writes indented JSON, `dryRun=true` reports without writing. |
| `LoadAssemblies` | Load dependency assemblies at runtime; their registered types become creatable. Loading runs code. |
| `GetCapabilities` | One call: exposed tool names, execution mode, result cap, workspace, `pluginTrust`, startup config trust, compatibility status. Prefer it over guessing limits from individual descriptions. |
| `GetHostDiagnostics` | Plugins discovered from the loaded assemblies, the services each registered, whether a plugin service root is attached, the worker state directory and its retention count, the allowlisted generic commands, and every node's actual helper type. Use it when a node's behavior looks absent. |
| `GetAuditLog` | Recent calls to the native graph tools plus `LoadArchive` / `SaveArchive` / `LoadAssemblies` / `ApplyBatch`: tool, time, duration, success, result size, 400-char argument summary. `maxEntries` keeps the newest N. |
| `ApplyBatch` | Apply up to 100 Mutation/Layout calls in one request: `[{"tool":"CreateNode","arguments":{...}}]`. `stopOnError=true` (the default) snapshots first and, on failure, reloads the snapshot as the live session (`stateFile`); the archive file is untouched. Refused with stopOnError under `--in-process-execution`; under `--single-archive` a failure cannot roll back (the reload is refused). |
| `SetRedirectOnError` / `ClearRedirectOnError` | Session-wide host fallback for nodes without `IRedirectable`. Registered only when execution is enabled. |

Resources: `veloxdev://archive/info`, `veloxdev://archive/manifest`.
Prompt: `workflow-operator` (the server's operating rules).

## Inspection

`GetWorkflowSummary`, `GetWorkflowState`, `ListNodes`, `GetNodeDetail`, `GetNodeDetailById`, `ReadComponentProperty`, `ListConnections`, `GetLinkDetail`,
`GetFullTopology`, `GetTypeSchema`, `GetComponentContext`, `ListComponentCommands`, `FindNodes`,
`ResolveSlotId`, `ListSlotProperties`, `GetEnumSlotByValue`, `ListCreatableTypes`, `ValidateWorkflow`,
`CompileWorkflow`, `CompileNodeResult`, `GetCompileStatus`, `GetExecutionLog`, `SerializeWorkflow`,
graph traversal (`SearchForward`, `SearchReverse`, `SearchAllRelative`, `IsConnected`, `FindPath`),
layout (`GetLayoutInfo`, `PreviewLayout`), `GetNodeStatistics`.

⚙ Prefer the narrowest query. `GetFullTopology` and `SerializeWorkflow(mode: "full")` can be large; the result
cap replaces an oversized payload with a truncation envelope. For a big graph use `ListNodes(maxNodes)`,
`ListConnections(nodeIndex, direction, offset, maxLinks)`, and `SerializeWorkflow(mode: "summary" | "skeleton")`.
`PreviewLayout` / `ArrangeLayout` accept `summaryOnly`, `changedOnly` and `maxPlacements` so the reply stays small.
`ValidateWorkflow` also runs the domain validators registered by loaded assemblies; each record names its
`validator` and optional `code`.

## Editing

`CreateNode`, `CreateSlotOnNode`, `AddSlotToCollection`, `RemoveSlotFromCollection`, `SetEnumSlotCollection`,
`DeleteNode`, `DeleteSlot`, `ConnectSlots`, `ConnectSlotsById`, `ConnectByProperty`, `ConnectEnumSlot`,
`DisconnectSlots`, `DisconnectSlotsById`, `SetSlotChannel`, `SetEnumSlotChannel`, `PatchNodeProperties`,
`PatchComponentById`, `MoveNode`, `SetNodePosition`, `ResizeNode`, `ArrangeLayout`,
`TakeSnapshot`, `GetChangesSinceSnapshot`, `Undo`, `Redo`, `ClearHistory`.

⚙ **Prefer `ConnectByProperty`.** Slot indices shift when a `SlotEnumerator` reconfigures; property names do not.
Use `ListSlotProperties` first if you must route by index.

⚙ **`PatchNodeProperties` is not a universal setter.** It rejects command-backed properties (`Anchor`, `Size`),
framework-managed members (`Parent`, `Slots`, `RuntimeId`, `Helper`), and source-generated slot properties. Use the
dedicated tool for those.

⚙ **Indices are positional and move after structural edits.** Refresh `ListNodes` after `CreateNode`,
`DeleteNode`, `DeleteSlot`, or slot-collection changes. Runtime IDs are stable across redraws; use them for
multi-step work.

⚙ **Generic command execution is opt-in.** `ListComponentCommands` shows what a component exposes, but
`ExecuteCommandOnNode` / `ExecuteCommandById` are on the surface only when `--allow-command` or the manifest's
`allowedCommands` lists the command. They run in the server against the live tree. Prefer a dedicated tool when one
exists; use these for commands a node library defines itself.

## Compile

| Tool | Role |
|---|---|
| `CompileWorkflow(startNodeIndex)` | Root role: compile the chain reachable from a controller/entry node. |
| `CompileNodeResult(nodeIndex)` | Terminal role: compile only the ancestor cone that computes that node's result. |
| `GetCompileStatus` | Read existing compile identity without recompiling. |

⚙ `Order = -1` means the node was pruned by a static branch. Do not drive it as part of the live chain.

## Execution — isolated default

Requires `--allow-execution` or the manifest flag.

| Tool | Behaviour |
|---|---|
| `RunCompiledWorkflow(startNodeIndex, seed?, timeoutMs?)` | Blocks until the worker finishes; returns `runStatus`, `outcome`, `attempts`, `data`, `failures`, logs, `logFile`, `stateFile`. |
| `GetNodeResult(nodeIndex, seed?, timeoutMs?)` | Blocking terminal-role run; returns `targetReached` too. |
| `StartWorkflow(startNodeIndex, seed?, timeoutMs?)` | Returns a job id immediately. |
| `GetWorkflowJob(id)` | `Queued` / `Running` / `Completed` / `Cancelled` / `Failed` + result. |
| `CancelWorkflowJob(id)` | Kills the worker. |
| `ListWorkflowJobs` / `ClearFinishedJobs` | Registry inspection and cleanup. |
| `StartCompiledWorkflow` / `ContinueCompiledWorkflow` | Handle-based run in the worker; `Continue` carries on from the checkpoint store. `--checkpoint-file` is what makes that checkpoint survive a worker restart or a new process; without it the worker's in-memory store still serves a continuation. |
| `GetCompiledRunStatus` / `PauseCompiledRun` / `ResumeCompiledRun` / `StopCompiledRun` / `ListCompiledRuns` | Handle control, proxied to the worker. `GetCompiledRunStatus` takes `maxDataChars` + `dataOffset`; large `data` is returned as chunks with `nextOffset`. |
| `ExecuteNode` / `ExecuteNodes` / `BroadcastNode` / `ReverseBroadcastNode` | Run a node command on the worker's node snapshot; returns a `stateFile` to adopt with `LoadArchive`. |

⚙ Each isolated run serializes the live graph when its worker starts. Edits made after that snapshot are not
in the run. A queued job sees edits made to the same session before it starts; a `LoadArchive` swaps the
session, and the queued job keeps the old one.

⚙ A worker crash is an error result (`The worker exited with code N`); the server survives. A cooperative
timeout is the child's own `status: error` (exit 1), surfaced here as a worker-exit error with the child's
output. If the worker ignores the timeout, the server kills the process tree after
`timeoutMs + --worker-kill-grace-ms` and returns `outcome: Cancelled` with `timedOut: true`; a cancel kills
the worker and sets `cancelled: true`.

⚙ `stateFile` is the post-run tree, written under `<workspace>/.veloxdev/worker` when `--workspace` is set. The
directory keeps the newest 20 state files; older ones are pruned best-effort and unrelated files are untouched.
Nothing is merged back automatically; `LoadArchive(stateFile)` adopts it.
This is how you keep run-produced node state without clobbering concurrent edits.

⚙ `--max-concurrent-runs` applies to blocking and background calls. If every slot is busy, a `StartWorkflow`
job sits in `Queued` until one frees.

## Execution — `--in-process-execution`

The library's native execution set, running in the server:

`RunCompiledWorkflow`, `GetNodeResult`, `StartCompiledWorkflow`, `ContinueCompiledWorkflow`,
`GetCompiledRunStatus`, `PauseCompiledRun`, `ResumeCompiledRun`, `StopCompiledRun`, `ListCompiledRuns`,
`ClearFinishedRuns`, `ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode`.

⚙ **In-process keeps the handle and node tool names, not the job tools.** `StartWorkflow`, `GetWorkflowJob`,
`CancelWorkflowJob`, `ListWorkflowJobs` and `ClearFinishedJobs` exist only in isolated mode, where each runs a
background worker process; in-process runs block or use the handle tools instead. The other difference is where
node code runs: isolated mode proxies the same handle/pause/status/node-level tools to a worker, while this mode
runs them against the live tree. A node crash, `Environment.Exit`, or a native fault takes the MCP server down
here. Do not use it for untrusted nodes.

⚙ `LoadArchive` is refused in this mode; the pitfall entry is in [runtime.md](../pitfalls/runtime.md).

⚙ `--checkpoint-file` plus `ContinueCompiledWorkflow` is the restart-surviving continuation in both modes. The
isolated worker owns the checkpoint and the continuation handle; the parent proxies the call.

## Redirects

- A node implementing `IRedirectable` is asked for an upstream target when its drive reports an error or throws.
  It owns the answer, including declining by returning null (the flow carries on).
- `SetRedirectOnError(nodeIndex)` is the host fallback used only for nodes **without** that contract. The engine
  validates the target per failure: it must be an upstream node of the failing one. A host target that is not
  ends the run.
- Redirects are capped at 50. The target's compile order and the outputs preserved before it follow the engine's
  normal redirect path.
- The setting is session-wide. It is not a per-call parameter, and a node's own contract always wins.

## Save, logs and results

- Editing changes memory. `SaveArchive` is the only way to persist; a direct JSON edit is invisible to the
  session and will be overwritten.
- `--log-file` writes every run's lines to disk and the result names it. Without it, the returned logs are the
  in-memory view.
- The library's native graph tools cap a single result at 64 KiB. The CLI's `--max-result-chars` is off by default
  (`0`); when set, it truncates any tool result — archive, execution and worker tools included — with a
  `status: "truncated"` envelope.
- `ArchiveInfo.logFile` / `checkpointFile` / `workspace` tell you what the process is configured with.

