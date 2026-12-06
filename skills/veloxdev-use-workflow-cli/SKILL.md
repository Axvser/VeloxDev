---
name: veloxdev-use-workflow-cli
description: Obtain, launch and operate VeloxDev.Cli — the terminal and CI workflow host with a stdio MCP server — load a workflow archive with its component assemblies, inspect and edit the graph through the native tools, compile and run it in an isolated worker, manage background jobs, redirects, checkpoints and logs, and save the result; also author the minimal component library and first archive the CLI needs. Use when an MCP client should drive a VeloxDev workflow, when installing or configuring VeloxDev.Cli in a client, when running a graph from a terminal or CI, or when starting a workflow from an empty project.
---

## Responsibility

Drive a **running workflow** through `VeloxDev.Cli`'s tools: read the graph, change it, compile it, run it, and save it — without a GUI, and without editing the JSON document by hand.

The full host, custom-tool and component-library API belongs to [`veloxdev-drive-workflow-with-ai`](../veloxdev-drive-workflow-with-ai/SKILL.md) and [`veloxdev-create-workflow`](../veloxdev-create-workflow/SKILL.md). This skill covers the shipped CLI, its MCP surface, and the minimal terminal authoring loop that produces an archive for it.

## What it is

⚙ **One process, one loaded archive, one session.** `veloxdev mcp` loads a workflow document at startup. In isolated execution mode `LoadArchive` can replace it without restarting; active worker handles are stopped and returned as `retiredHandles`. Under `--in-process-execution` or `--single-archive` it refuses. Unsaved edits are discarded on a switch.

⚙ **The inspection and editing tools are the library's own commands.** `ListNodes`, `CreateNode`, `ConnectByProperty`, `CompileWorkflow` and the rest are the same `AIFunction`s an embedded Agent uses; editing through them keeps the undo stack and the component-command path intact. The CLI adds archive-level and redirect tools, and in isolated mode runs execution through a child `veloxdev run` under the library's execution names.

⚙ **Execution runs in a child process by default.** A node that hangs, calls `Environment.Exit`, or crashes a native library kills the worker, not the MCP server. Pause/resume, handle-based runs and node-level execution are proxied to that worker. `--in-process-execution` keeps the same names but runs them in the server; it is opt-in and unsafe for untrusted graphs.

⚙ **Execution is opt-in.** Without `--allow-execution` (or `"allowExecution": true` in the archive manifest), the execution tools are not on the surface at all. Editing and inspection still work.

## Obtain

Install, locate and version the CLI as described in [references/practices/launch.md#obtain-and-select-a-version](references/practices/launch.md#obtain-and-select-a-version), including how to judge component drift against `ArchiveInfo.compatibility`. The package is a **tool**, not a library: do not add it with `PackageReference`.

## The archive and its manifest

The archive is the library's serialized workflow document; its sidecar manifest declares `assemblies`, `rootType`, `allowExecution` and optional `allowedCommands`. Load every component assembly before the document is read, and treat the archive plus manifest as executable input. The format, the loader rules and the manifest example are in [launch.md#the-archive](references/practices/launch.md#the-archive).

## Launch

Point the MCP client at the stdio server. The command shape, the full flag table and the one-shot `run` forms are in [launch.md](references/practices/launch.md) (`#launch-flags`, `#one-shot-execution`).

## The operating loop

1. **Orient** — `ArchiveInfo`, `GetCapabilities`, `GetHostDiagnostics`, `GetAuditLog`, `GetWorkflowSummary`, `ListNodes`.
2. **Understand** — `GetNodeDetail` / `GetNodeDetailById`, `GetComponentContext` / `GetTypeSchema`, `ListComponentCommands`.
3. **Edit through commands** — `CreateNode`, `ConnectByProperty`, `PatchNodeProperties`, `SetEnumSlotCollection`, `ApplyBatch`; `Undo` / `Redo`.
4. **Validate and compile** — `ValidateWorkflow`, `CompileWorkflow` / `CompileNodeResult`, `GetCompileStatus`.
5. **Save** — `SaveArchive` writes atomically, compact by default, and keeps `<path>.bak`.
6. **Run** — `RunCompiledWorkflow` / `GetNodeResult`; long runs use `StartWorkflow` → `GetWorkflowJob` → `CancelWorkflowJob`.
7. **Recover** — `SetRedirectOnError` / `ClearRedirectOnError` installs a session-wide fallback for nodes without `IRedirectable`.
8. **Adopt post-run state** — the result's `stateFile` plus `LoadArchive`.

The exact tool semantics are in [references/practices/tools.md](references/practices/tools.md).

## Terminal authoring loop

`veloxdev init --archive <path>` creates the empty default archive and its manifest. For a component library,
the terminal path in [references/practices/terminal.md](references/practices/terminal.md) shows the whole flow:

1. **Build a component library.** A plain `net8.0` class library referencing `VeloxDev.Core` and, explicitly, `VeloxDev.Core.Generator` (package or analyzer `ProjectReference`);
   `partial` node VMs with `[WorkflowBuilder.Node<THelper>]` and slot properties, `InitializeWorkflow()` from
   the constructor, helpers overriding `ReceiveAsync`. No adapter and no views.
2. **Bootstrap the first archive.** A console app builds a `TreeDefaultViewModel`, adds one node with
   `tree.GetHelper().CreateNode(...)`, and writes `tree.Serialize()`. Put `<archive>.manifest.json` beside it
   naming the DLL under `assemblies`, and copy the DLL into a folder under the manifest.
3. **Edit through the tools.** `ListCreatableTypes` must list the DLL's types; then `CreateNode`,
   `ConnectByProperty`, `ValidateWorkflow`, `CompileWorkflow`, `RunCompiledWorkflow`, `SaveArchive`.
4. **Verify from the terminal.** `veloxdev run --archive ... --start 0` must exit `0` with `outcome: Completed` and
   the expected `data`; that replaces the GUI's drag-and-drop check.

⚙ **`$type` carries the assembly name.** Keep the component assembly name stable once archives exist.

## Rules that decide success

⚙ **Do not edit the archive file while the server runs.** The server owns the live graph; write through the tools and call `SaveArchive`. A direct file edit is invisible to the session and will be overwritten by the next save.

⚙ **A tool that is absent cannot be called.** Execution tools exist only with `--allow-execution` or the manifest flag. `StartCompiledWorkflow`, pause/resume and node-level execution exist in both execution modes; the isolated worker hosts them. Generic command tools exist only with `--allow-command` or the manifest's `allowedCommands`.

⚙ **Isolated means snapshot.** The worker runs the graph as it was when the job or call started. It does not see later edits, and its in-memory node changes do not come back. Only external side effects (files, databases) persist.

⚙ **A redirect target is validated per failure.** It must be an upstream node of the failing one in the compiled graph. A node's invalid target is ignored; a host target that cannot be a fallback ends the run. A node implementing `IRedirectable` is never overridden, including when it declines. Redirects are capped at 50.

⚙ **`LoadArchive` is isolated-only.** Under `--in-process-execution` the run handles belong to the old session, so the call is refused; restart instead. In isolated mode active handles are retired first, the tool list stays valid, and every tool resolves the new session.

⚙ **Node code must not write to stdout.** In a worker it corrupts the JSON result; in-process it corrupts the MCP protocol stream. Use `IRuntimeContext.Log` or stderr.

⚙ **Results are capped at 64 KiB.** A long `ListNodes`, `SerializeWorkflow` or run payload can become a truncation envelope. `--log-file` keeps full run logs on disk.

⚙ **Plugins are not unloaded.** The default load context unifies by simple name. `ArchiveInfo.pluginWarnings` names direct `VeloxDev.Core` / `VeloxDev.Extensions.Agent` / `VeloxDev.Extensions.Execution` version mismatches, and `compatibility.status` says whether they are `unified` (minor/patch) or `incompatible` (major); the plugin still runs against the host's version.

⚙ **stdio is the default; HTTP/SSE is opt-in.** `--http` binds localhost and requires a Bearer token (`--http-token` or `VELOXDEV_MCP_TOKEN`); a missing/wrong token is `401`. There is no multi-tenant session isolation. Approval is the MCP client's own tool-approval UI; the server has no permission mode of its own.

## Troubleshooting

Symptom-first entries, with the rule each one violates and the fix, are in [references/pitfalls/runtime.md](references/pitfalls/runtime.md). The common ones:

| Symptom | Fix |
|---|---|
| `The workflow archive was not found: ...` | The CLI loads an archive; it never creates one. Bootstrap it first — [terminal.md](references/practices/terminal.md). |
| `has no registered JSON reader for the type name ...` | Load the assembly that declares it (`--assembly` or the manifest `assemblies`) before the document. |
| `The worker exited with code N` | A node died or crashed. Read the worker's stderr in the result; fix the node, or use `run` to reproduce. |
| `outcome: Cancelled` | The worker ignored its timeout or a cancel killed it. Check `timeoutMs` and `--worker-kill-grace-ms`; inspect `cancelled` / `timedOut`. |
| `LoadArchive is unavailable with --in-process-execution` | Restart with isolated execution to switch archives. |
| `... is outside the workspace` | Move the file under `--workspace`, or launch without the sandbox. |
| `Tool 'X' is not available in the current session` | The tool was not registered for this launch (execution off, or in-process split). Relaunch with the right flag. |
| Graph looks unchanged after a run | Isolated runs do not merge state. Use the result's `stateFile` and `LoadArchive` if you want the post-run tree. |

## References

- [references/practices/launch.md](references/practices/launch.md) — runtime checks, version selection, archive manifest, and every launch flag.
- [references/practices/tools.md](references/practices/tools.md) — the complete tool catalogue, execution/job modes, redirects, checkpoints and logs.
- [references/practices/terminal.md](references/practices/terminal.md) — component DLL, first archive, stdio driver, terminal verification.
- [references/practices/plugins.md](references/practices/plugins.md) — `ICliPlugin`, the service scopes, composite locators and the startup-only rule.
- [references/pitfalls/runtime.md](references/pitfalls/runtime.md) — observed failures: unloaded types, worker crashes/hangs, state not merging, reload refusals, workspace escapes.
- The project README: `Src/Cli/VeloxDev.Cli/README.md` (source checkout only; the install and flag references above are part of this skill).

