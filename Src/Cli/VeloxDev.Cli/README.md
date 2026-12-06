# VeloxDev.Cli

A terminal and CI host for a VeloxDev workflow archive, with stdio and HTTP/SSE MCP transports over the library's own tool surface.

Give it a workflow document and the assemblies its component types live in, and an MCP client can inspect the
graph, change it through the same component commands the editor uses, compile it, run it, and read the run's
result — without a GUI and without reading or rewriting JSON by hand.

```text
veloxdev mcp --archive graph.json --assembly lib/MyNodes.dll --allow-execution
```

## Install

The CLI is a framework-dependent .NET tool. Check the environment first:

```powershell
dotnet --info
dotnet --list-runtimes   # .NET 8 or newer; the tool rolls forward to the latest major
```

Install from NuGet:

```powershell
dotnet tool install --global VeloxDev.Cli
veloxdev --help
veloxdev --version
```

Omit `--version` for the newest stable, or pin with `--version <x.y.z>`. The CLI bundles
`VeloxDev.Core`, `VeloxDev.Extensions.Execution`, `VeloxDev.Extensions.Agent` and `VeloxDev.Cli.Protocol`. A component built
against a newer Core than the CLI bundles is fine; an older one is supported down to `10.0.1`, the first
release with the completed AOT-friendly serializer. `VeloxDev.Extensions.Agent` and
`VeloxDev.Extensions.Execution` are not unified model layers — any version difference is a risk.
`ArchiveInfo.compatibility` reports the drift.

`dotnet tool install` creates the cross-platform `veloxdev` shim (Windows: `veloxdev.exe`) and places
the actual `veloxdev.dll` in the tool store. The shim is the supported entry; direct
`dotnet <store>/.../tools/net8.0/any/veloxdev.dll` is possible but depends on the store layout. On
Unix, add `~/.dotnet/tools` to `PATH` or use `--tool-path`.

Contributors can build the working tree instead:

```powershell
dotnet build Src/Cli/VeloxDev.Cli
dotnet build -c Release -p:VeloxDevLocalCore=true Src/Cli/VeloxDev.Cli
dotnet pack -c Release -p:VeloxDevLocalCore=true Src/Cli/VeloxDev.Cli
```

## Why a CLI and not another adapter

The graph model, the commands, the compiler and the runtime live in `VeloxDev.Core`. `VeloxDev.Extensions.Agent`
already exposes them as `AIFunction`s with descriptions, argument schemas and a permission gate. The CLI does not
reimplement any of that: it loads the archive, lets the extension build its toolkit, and publishes those same
tools over MCP. A fix to a tool is a fix in both the embedded Agent and this server.

## Commands

### `init`

```text
veloxdev init --archive <graph.json> [--manifest <path>] [--root-type <name>] [--force]
```

Creates an empty `TreeDefaultViewModel` archive and, unless `--manifest` is supplied, the sidecar
`<archive>.manifest.json`. `--force` replaces an existing archive. This is the bootstrap path for a new
project; `mcp` and `run` only load existing documents.

### `mcp`

```text
veloxdev mcp --archive <graph.json> [--manifest <path>] [--assembly <path>]...
             [--http] [--http-host <host>] [--http-port <n>] [--http-token <token>]
             [--http-token-file <path>] [--http-max-body-bytes <n>] [--http-rate-limit <n>]
             [--http-cert <pfx> [--http-cert-password <pwd>] | --http-cert-pem <pem> --http-key-pem <key>]
             [--allow-execution] [--allow-command <name>]... [--in-process-execution] [--strict-plugin-versions]
             [--plugin-allowlist <path>] [--plugin-signer <thumbprint>]...
             [--single-archive] [--no-assembly-copy] [--no-run-csv]
             [--redirect-on-error <nodeIndex>] [--checkpoint-file <path>] [--log-file <path>]
             [--log-level <trace|debug|info|warn|error>] [--log-format <text|json>]
             [--metrics] [--audit-file <path>]
             [--allow-tool <name>]... [--deny-tool <name>]... [--read-only]
             [--max-result-chars <n>] [--worker-max-memory-mb <n>] [--save-lock-timeout-ms <n>]
             [--max-concurrent-runs <n>] [--worker-kill-grace-ms <n>] [--workspace <dir>]
             [--restore] [--restore-source <url>] [--verify-package-signatures] [--strict-security]
```

Starts the MCP server. **stdio is the default**: standard output is the JSON-RPC stream; all logging goes to
standard error. `--log-level` defaults to `warn` so a stdio client sees no diagnostics unless asked;
`--log-format json` writes one object per line with `ts`, `level`, `event` and structured fields.

The startup archive can be replaced at runtime with `LoadArchive` (isolated execution only); the tool list stays
valid and every tool resolves the new session.

#### HTTP transport and endpoints

`--http` switches to Streamable HTTP. It binds `--http-host` (default `127.0.0.1`) and `--http-port` (default
`8787`). `GET /health` and `GET /ready` are unauthenticated so a container/orchestrator can probe them; every
other path, including the MCP endpoint and `GET /metrics`, requires `Authorization: Bearer <token>`.

- `/health` returns `200 {"status":"ok"}`.
- `/ready` returns `200` while serving and `503` once shutdown begins.
- `/metrics` returns Prometheus text. Metrics are enabled automatically in HTTP mode (and by `--metrics` in
  stdio), so this endpoint needs no extra flag.
- The token is read with precedence `--http-token-file` > `VELOXDEV_MCP_TOKEN` > `--http-token`; a file contributes
  its first non-empty line. When `--http-token` is supplied on the command line — even if a file or env var wins
  precedence — startup writes one stderr warning because the value is visible in the process list. The token is
  never logged.
- `--http-max-body-bytes` caps a request body (default 4 MiB). `--http-rate-limit` limits MCP requests per minute
  per remote IP (default `0` = off); `/health` and `/ready` are exempt. Over-limit MCP calls return `429`.
- `--http-cert`/`--http-cert-password` serve HTTPS from a PKCS#12 file; `--http-cert-pem` + `--http-key-pem` do the
  same from PEM. HTTP remains the default. Binding a non-loopback address without TLS exposes the unauthenticated
  probes and the bearer token to the network — put TLS and a proxy in front.

#### Tool policy

`--deny-tool <name>` removes a tool; `--allow-tool <name>` is an allowlist (when any is given, every other tool is
removed). Both are repeatable and deny wins. `--read-only` keeps only read-only tools: the toolkit's Query, Graph,
Analytics and State categories plus the read-only archive tools. Mutation, layout, execution, redirect and the
archive write/load/apply tools are removed. The policy is applied when the tool list is built and re-checked when a
call arrives, and `GetCapabilities.toolPolicy` reports the effective profile.

#### Observability and reliability

- `--metrics` exposes `GetMetrics`: per-tool count, total duration and failures, plus active/started/completed runs.
  HTTP enables metrics automatically. `GET /metrics` renders the same counters in Prometheus format.
- `--audit-file <path>` appends every tool audit entry as one JSONL line and flushes after each call. It goes
  through the workspace rule; `GetAuditLog` keeps reading the in-memory ring.
- `--max-result-chars <n>` truncates any tool result longer than `n` characters with an explicit `status:
  truncated` envelope (`0` = no CLI cap; the library's own native cap still applies).
- `--worker-max-memory-mb <n>` sets `DOTNET_GCHeapHardLimit` (hex bytes) on isolated worker processes.
- `--save-lock-timeout-ms <n>` is how long `SaveArchive` waits for `<archive>.lock` (default 10000). The lock is a
  `FileShare.None` handle, so a crashed process releases it automatically; the timeout failure names the lock file.

### `run`

```text
veloxdev run --archive <graph.json> --start <nodeIndex> [--node-result]
             [--seed <text>] [--timeout-ms <n>] [--redirect-on-error <nodeIndex>]
             [--checkpoint-file <path>] [--log-file <path>] [--output-tree <path>] [options]
```

One-shot execution for a human or CI. Prints the run result (outcome, data, failures and the log) as JSON and
exits 0 when `status` is `ok` **and** every requested output was written. `--node-result` uses the terminal role and
computes the node at `--start` from its ancestor cone instead of running the chain from it. `--output-tree` writes
the post-run graph and names it in the result as `stateFile`; a client can adopt it with `LoadArchive`. When that
write fails (for example outside `--workspace`), the result carries `stateFileError` and the process exits 1 — the
run may have succeeded, but the artifact the caller asked for does not exist. `--timeout-ms` on this one-shot path is
the toolkit's own timeout and reports `status: error` (exit 1); the isolated MCP surface additionally kills a worker
that ignores cancellation and reports `outcome: Cancelled` with `timedOut`. This is also the process the MCP server
uses as its worker.

### `doctor`

```text
veloxdev doctor [--archive <graph.json>] [--manifest <path>] [--assembly <path>]...
                [--plugin-allowlist <path>] [--plugin-signer <thumbprint>]...
                [--workspace <dir>] [--allow-execution] [--in-process-execution]
                [--http] [--http-token-file <path>] [--json]
```

A read-only preflight. It checks the runtime, archive and manifest existence/parse, every named assembly file,
plugin version drift, the plugin trust policy (an allowlist must exist and parse; `--plugin-signer` is an error
off Windows), workspace containment, HTTP token presence and the execution mode. Plugin drift and the allowlist
are read from files and metadata — **no plugin code is loaded**. `--archive` is optional; without it
the archive-dependent checks are reported as a warning. Exit code is `0` when there are no errors and `1` otherwise;
warnings alone still exit `0`. `--json` prints one report object; the default is one `[status] name: message` line
per check.

### `version`

`veloxdev --version`, `veloxdev -v` and `veloxdev version` print the CLI's informational version (including the
SourceLink commit suffix) to standard output and exit `0`. No archive is required.

## Startup configuration

The CLI can read a startup JSON file before it parses the command line. It fills options the command line did
not set; **command-line arguments always win**.

Discovery order (later sources override earlier scalar values, and lists are merged in this order):

1. User config: `%USERPROFILE%\.veloxdev\config.json` on Windows, `$HOME/.veloxdev/config.json` elsewhere.
2. Project config: the nearest `veloxdev.json` or `.veloxdev/config.json` walking upward from the working
   directory. When both exist in the same directory, `veloxdev.json` wins; the search stops at the first
   directory that contains either.
3. `--config <path>`: an explicit file, relative to the working directory. It is merged on top of the two
   discovered files, not used to replace them.
4. Command-line arguments.

Config files may contain `//` and `/* */` comments and trailing commas. A `$schema` key is accepted and
ignored. Every other unknown key is refused with its name and file, so a typo never silently does nothing.
Every value is type-checked. **Path values in a config file resolve relative to that config file's directory**;
path arguments on the command line keep resolving relative to the working directory.

Configuration is read once at startup. Editing a file while a server is running has no effect until the
process restarts.

`--no-config` disables all of it. An explicit `--config` cannot be combined with `--no-config`. Isolated
workers are always spawned with `--no-config` (and `VELOXDEV_WORKER`), so a project config can never change
the options the parent already resolved. The trust switch and its environment variable are not propagated to
workers either.

### Trusting an auto-discovered project config

The user config and an explicit `--config` are trusted: the operator named them. A project config found by
walking upward is **untrusted by default**, because the CLI may be started inside a directory the operator did
not intend to trust. From an untrusted project config the CLI still reads safe keys (`archive`, `manifest`,
`workspace`, paths, logging/result limits, tool policy and so on) but ignores the dangerous keys:

```text
assemblies  restore  restoreSources  allowExecution  inProcessExecution  pluginAllowlist  pluginSigners
```

To use those keys from the project config, pass `--trust-project-config` or set
`VELOXDEV_TRUST_PROJECT_CONFIG=1`. Ignored keys are never dropped silently: startup writes one stderr warning
naming the keys and the file, `doctor` reports a `config-trust` warning, and `ArchiveInfo`,
`GetCapabilities` and `GetHostDiagnostics` expose `projectConfig` (`file`, `trusted`, `ignoredKeys`) plus
`configWarnings`. The example below is trusted when it is loaded through `--config` or when project trust is
enabled; lists such as `assemblies` and flags such as `allowExecution` would otherwise be ignored.

```json
{
  // Paths below resolve from this file's directory, not the shell's cwd.
  "archive": "graph.json",
  "manifest": "graph.manifest.json",
  "assemblies": [ "lib/MyNodes.dll" ],
  "workspace": ".",
  "allowExecution": true,
  "logLevel": "info",
  "maxConcurrentRuns": 4,
  "allowedCommands": [ "Mark", "Reset" ],
  "pluginAllowlist": "plugin.sha256",
  "http": true,
  "httpHost": "127.0.0.1",
  "httpPort": 8787,
  "httpTokenFile": "secrets/http-token.txt"
}
```

Keys map one-to-one to the options above: `archive`, `manifest`, `rootType`, `assemblies`, `workspace`,
`restore`, `restoreSources`, `verifyPackageSignatures`, `strictSecurity`, `strictPluginVersions`,
`pluginAllowlist`, `pluginSigners`, `singleArchive`, `noAssemblyCopy`, `noRunCsv`, `allowExecution`,
`inProcessExecution`, `allowedCommands`, `allowedTools`, `deniedTools`, `readOnly`, `http`, `httpHost`,
`httpPort`, `httpToken`, `httpTokenFile`, `httpMaxBodyBytes`, `httpRateLimit`, `httpCert`,
`httpCertPassword`, `httpCertPem`, `httpKeyPem`, `metrics`, `auditFile`, `maxResultChars`,
`maxConcurrentRuns`, `workerKillGraceMs`, `workerMaxMemoryMb`, `saveLockTimeoutMs`, `redirectOnError`,
`checkpointFile`, `logFile`, `logLevel` and `logFormat`. CamelCase, PascalCase and kebab-case spellings are accepted. Keys a
command does not support (for example `readOnly` under `run`) are ignored when they come from a config file;
the same option on the command line is still rejected as before.

Lists (`assemblies`, `restoreSources`, `pluginSigners`, `allowedCommands`, `allowedTools`, `deniedTools`)
concatenate across config sources and the command line, then deduplicate with config values first. Scalar and
boolean values from the command line cannot be overridden by a config file.

A config file can contain a bearer token (`httpToken`) or a certificate password (`httpCertPassword`). Prefer
`httpTokenFile` and restrict the file's permissions; a committed project config is readable by anyone who can
read the repository. `doctor` and the MCP diagnostics report only which config files were loaded — never
their contents.

## The archive and its manifest

The archive is exactly what the library's serializer produced. Dependencies are declared in a sidecar,
`<archive>.manifest.json`:

```json
{
  "assemblies": [ "lib/MyNodes.dll", "lib/MyNodes.Helpers.dll" ],
  "rootType": "MyCompany.ViewModels.MyTreeViewModel",
  "allowExecution": false
}
```

- `rootType` is needed when the document was serialized through a derived tree's own type. The serializer
  writes `$type` only when the runtime type differs from the declared one, so `treeViewModel.Serialize()` leaves
  no root marker; without this field the CLI reads the graph into `TreeDefaultViewModel`. `--root-type` overrides
  the manifest. A derived tree's constructor still runs — a tree that expects a host service (an agent, a UI) is
  not automatically ready for a terminal host.
- Assembly paths are resolved relative to the manifest and may not escape its directory.
- `--assembly` adds a dependency without editing the manifest; it resolves against the working directory.
- Dependency assemblies are copied to `tasks/<taskId>_<timestamp>/` beside the executable (falling back to
  LocalApplicationData when that directory is not writable) and loaded from the copy. A per-process
  `tasks/.lock` covers directory creation. The source build output therefore stays unlocked and can be
  rebuilt while the server runs. `ArchiveInfo.assemblyStaging` names the directory; `--no-assembly-copy`
  restores direct loading for troubleshooting.
- Every execution result is also exported to `tasks/<taskId>_<timestamp>/runs/<timestamp>.csv` (logs and
  failures, one row each; UTF-8 with BOM). The run result carries `csvFile`, and
  `ArchiveInfo.runLogDirectory` / `runCsv` describe the destination. `--no-run-csv` disables the export.
- Loading an assembly is **code execution**: its module initializers run and register the component types and
  serializer readers. Load only files you trust.
- A loaded plugin whose `VeloxDev.Core` / `VeloxDev.Extensions.Agent` / `VeloxDev.Cli.Protocol` reference differs is reported as
  `ArchiveInfo.compatibility` (`exact`, `unified`, or `incompatible`) and in `pluginWarnings`.
  `--strict-plugin-versions` refuses a major-version mismatch; the default is to load it and warn.
- `--single-archive` serves one document for the life of the process and refuses `LoadArchive`. Runtime IDs
  are only stable while the loaded graph stays alive; use this flag, or start a new process per archive, when
  a client caches IDs. `ArchiveInfo.runtimeIdScope` says which contract is in force.
- `allowExecution` is an opt-in request; `--allow-execution` does the same from the command line. Without either,
  the execution tools are not on the MCP surface at all.

If a document names a component type whose assembly was not loaded, the process fails before deserialization
with the type name and the remedy (`--assembly` or a manifest entry).

### Verifying plugin files (host-side trust)

The manifest names dependencies; it is **not a trust root**. A manifest travels with the archive and can be
written by whoever produced it, so it may not decide which hashes or signers the host accepts. Trust comes from
the command line:

- `--plugin-allowlist <path>` trusts a plugin file only when its SHA-256 is listed.
- `--plugin-signer <thumbprint>` trusts a plugin file only when its Authenticode signer certificate matches.
  Repeatable; Windows only.
- With both configured **both must pass**. With neither, plugin files load unverified, as before.

The allowlist is text: blank lines and `#` comments are ignored, and each remaining line starts with a 64-hex
SHA-256, optionally followed by a label.

```text
# sha256sum lib/*.dll > plugin.sha256
3f7c2a...e1b9  lib/MyNodes.dll
```

Both `sha256sum` output and the default `Get-FileHash` table parse:

```powershell
sha256sum lib/*.dll > plugin.sha256

Get-FileHash -Algorithm SHA256 lib\*.dll | Out-File -Encoding utf8 plugin.sha256
```

The check covers every plugin file the CLI loads: the assemblies named by the manifest or `--assembly`,
transitive `AssemblyDependencyResolver` dependencies, and native libraries — including an assembly whose simple
name is already resident. A refusal names the file, its computed hash and the allowlist path. The allowlist path
must exist and, with `--workspace`, stay inside it.

`--plugin-signer` calls `WinVerifyTrust` with no UI and no revocation network check, so the embedded signature and
its trust chain are validated; the signer certificate thumbprint (SHA-1 or SHA-256 form) must then match one of
the values. A platform without Authenticode treats a configured signer as a startup error — use
`--plugin-allowlist` there. Unsigned and untrusted files are refused, never warned through.

Isolated execution inherits the policy: the blocking `run` worker and the long-lived handle worker receive
`--plugin-allowlist` and every `--plugin-signer`, so a child process enforces the same checks as the server. The
CLI's own bundled assemblies are host code, not plugin files, and need no allowlist entry.

`ArchiveInfo`, `GetCapabilities`, `GetHostDiagnostics` and `doctor` report the effective policy as `pluginTrust`
(`mode` = `none` / `hash` / `signature` / `hash+signature`, plus `allowlist`, `signerCount` and `enforced`).

### Restoring declared packages (explicit opt-in)

A manifest may list pinned NuGet packages for cases where the local DLLs are absent:

```json
{
  "packages": [
    { "id": "MyCompany.Nodes", "version": "1.2.3", "sha256": "...", "requireSignature": true },
    { "id": "MyCompany.Helpers", "version": "2.0.0-beta.1", "targetFramework": "net8.0" }
  ]
}
```

- **Nothing is fetched implicitly.** Pass `--restore` to allow a restore; `--restore-source` may be repeated
  (default `https://api.nuget.org/v3/index.json`).
- Versions must be exact; ranges, wildcards and duplicate package ids are rejected.
- `sha256` is optional; when present it is checked against the restored `.nupkg` before any assembly is loaded.
- `requireSignature: true` runs `dotnet nuget verify --all` on that package; `--verify-package-signatures` does the
  same for every restored package. A failed or missing signature is fatal and no assembly is copied.
- Signature verification is **opt-in** and stays opt-in: `--verify-package-signatures` or per-package
  `requireSignature`. `--strict-security` is the stricter profile — with `--restore` it verifies every package,
  refuses `--http-token` on the command line, and requires HTTPS when the HTTP host is not loopback. It never
  changes a default.
- Restored assemblies are copied into the task directory and loaded through the same `PluginLoader` path as
  `--assembly`; the host's `VeloxDev.*` packages are never replaced.
- `targetFramework` is advisory; the restore project targets the CLI's `net8.0` and NuGet selects compatible assets.
- A restore failure is fatal and explicit (package ids, source, stderr tail); offline/cache misses never fall back
  to a silent partial plugin. Loading a package is still code execution: only restore from trusted manifests.

## Tools exposed

- **Inspection** — `GetWorkflowSummary`, `ListNodes`, `GetNodeDetail`, `GetFullTopology`, `GetTypeSchema`,
  `GetComponentContext`, `FindNodes`, `ListCreatableTypes`, `ValidateWorkflow`, `CompileWorkflow`,
  `CompileNodeResult`, `GetCompileStatus`, graph traversal and layout preview.
- **Editing** — `CreateNode`, `DeleteNode`, `CreateSlotOnNode`, `ConnectSlots` / `ConnectByProperty`,
  `DisconnectSlots`, `PatchNodeProperties`, `SetEnumSlotCollection`, slot collection edits, `Undo` / `Redo`.
- **Execution** (only with `--allow-execution` or the manifest flag) — by default the blocking
  `RunCompiledWorkflow` / `GetNodeResult`, background `StartWorkflow`, `GetWorkflowJob`,
  `CancelWorkflowJob`, `ListWorkflowJobs`, `ClearFinishedJobs`, and the handle surface
  `StartCompiledWorkflow`, `ContinueCompiledWorkflow`, `GetCompiledRunStatus`, `PauseCompiledRun`,
  `ResumeCompiledRun`, `StopCompiledRun`, `ListCompiledRuns` — all in a child process. The isolated worker also
  exposes node-level `ExecuteNode`, `ExecuteNodes`, `BroadcastNode` and `ReverseBroadcastNode`; they run on the
  worker's snapshot and return a `stateFile` to adopt with `LoadArchive`. With `--in-process-execution`, the same
  names run in the server against the live tree.
- **Commands** — `ExecuteCommandOnNode` / `ExecuteCommandById` appear only when `--allow-command` or the
  manifest's `allowedCommands` allowlists a component command. They run in the server against the live tree.
- **Session** — `ArchiveInfo`, `LoadArchive`, `SaveArchive`, `LoadAssemblies`, `GetCapabilities`,
  `GetHostDiagnostics`, `GetAuditLog`, `ApplyBatch`, `SetRedirectOnError`, `ClearRedirectOnError`, plus
  `GetMetrics` when metrics are enabled.
- **Context** — resources `veloxdev://archive/info` and `veloxdev://archive/manifest`, plus the
  `workflow-operator` prompt carrying the same operating rules as the server instructions.

`--workspace <dir>` is an optional path sandbox: every startup path, `LoadArchive`, `SaveArchive`,
`LoadAssemblies`, checkpoint, log, audit file and `--output-tree` must stay below it. Existing symbolic links and
junctions are resolved before the prefix comparison, so a link inside the workspace cannot point a read or write
outside it. The worker's temporary snapshot is host-owned and exempt; its adoptable `stateFile` is written under
`<workspace>/.veloxdev/worker` when a workspace is set, so `LoadArchive(stateFile)` stays inside the sandbox.
Without `--workspace`,
paths are unrestricted. `--allow-tool` / `--deny-tool` / `--read-only` narrow the advertised and invocable tool
surface, as described under `mcp`. `--allow-command <name>` adds the generic command tools; the name may omit the
`Command` suffix, and the manifest's `allowedCommands` array is merged with it.

Editing tools change the in-memory graph. Call `SaveArchive` when the change should outlive the process; it
writes compact JSON by default, copies the previous document to `<path>.bak` before replacing it, and accepts
`dryRun` to report the byte count, format and node/link counts without touching the disk.
`LoadArchive` switches documents while the server keeps running; unsaved edits to the old graph are discarded.
Active isolated run handles are stopped first and returned in `retiredHandles`; their later status reads answer
`Retired`, and a fresh worker starts on the next run. It is refused under `--in-process-execution`, where run
handles belong to the session being replaced.

### Execution isolation

The default execution tools serialize the live graph to a temporary archive and run a `veloxdev run` child with
the current dependency assemblies, redirect setting, checkpoint file and log file. An edit made a moment ago is
what executes, without saving. A node that hangs, calls `Environment.Exit`, or crashes a native library kills
only the worker; the server returns the failure and keeps serving. Calls block until the worker ends; `timeoutMs`
is enforced by the child and, as a backstop, the server kills the tree after `--worker-kill-grace-ms` (default
5 s) and answers with `outcome: Cancelled`. `--max-concurrent-runs` (default 2, `0` = unlimited) bounds how many
workers run at once.

`StartWorkflow` returns a job id immediately; `GetWorkflowJob` reports `Queued`/`Running`/`Completed`/`Cancelled`/
`Failed` and the run result when done, `CancelWorkflowJob` kills the worker, and `ListWorkflowJobs` /
`ClearFinishedJobs` manage the registry. A job captures the session when it starts, so a later `LoadArchive` does
not change what a queued job will run.

After a successful run the worker writes its post-run tree and the result names it as `stateFile`
(under `<workspace>/.veloxdev/worker` when a workspace is set). State is not
merged into the server's tree automatically: `LoadArchive(stateFile)` adopts it explicitly, so concurrent edits
are never overwritten behind the client's back. Only the newest 20 state files are kept; older ones are pruned
best-effort, and unrelated files in that directory are never touched.

The handle-based tools are proxied to a long-lived worker over a loopback TCP control channel. `StartCompiledWorkflow`
and `ContinueCompiledWorkflow` return a handle; `PauseCompiledRun`, `ResumeCompiledRun`, `StopCompiledRun`,
`GetCompiledRunStatus` and `ListCompiledRuns` act on that worker. `GetCompiledRunStatus` takes `maxDataChars`
and `dataOffset`: a final payload over the cap comes back as
`{status:"truncated", dataOffset, maxChars, totalLength, hash, chunk, nextOffset}`, and the caller passes
`nextOffset` back as `dataOffset` until it is null. A finished run is retired only after its last chunk is
delivered. A crash or hang kills only the worker. The channel
binds `127.0.0.1:0`, uses a per-worker token, and carries bounded NDJSON frames; it is never exposed remotely.

The isolated node-level tools use a second, independent snapshot session inside the worker. They do not touch a run
that is already in flight, and they return the post-operation tree as `stateFile` under the same host-owned state
directory; nothing is merged back
automatically. `--in-process-execution` is a debug/controlled-host mode; it runs the same node-level tools against
the live tree instead of a snapshot.

Loaded plugins whose direct `VeloxDev.Core` / `VeloxDev.Extensions.Agent` / `VeloxDev.Extensions.Execution` / `VeloxDev.Cli.Protocol` reference has a different version are
reported in `ArchiveInfo.pluginWarnings` — the default load context unifies by simple name, so the plugin will run
against the host's version regardless.

## Client configuration

Claude Code (`.mcp.json`) or any client that uses the `mcpServers` shape:

```json
{
  "mcpServers": {
    "veloxdev": {
      "command": "dotnet",
      "args": [
        "C:/tools/VeloxDev.Cli/veloxdev.dll",
        "mcp",
        "--archive", "C:/work/graph.json",
        "--assembly", "C:/work/lib/MyNodes.dll",
        "--allow-execution"
      ]
    }
  }
}
```

For an HTTP/SSE client, point it at the printed URL and send the bearer token:

```text
veloxdev mcp --archive graph.json --assembly lib/MyNodes.dll --allow-execution --http --http-port 8787
Authorization: Bearer <token>
```

The token comes from `--http-token-file`, `VELOXDEV_MCP_TOKEN` or `--http-token` (in that precedence order). The
server binds `127.0.0.1` by default; a missing or wrong token is rejected with `401` before any MCP request runs.
The unauthenticated `/health` and `/ready` probes are the only exceptions; `/metrics` needs the token too. Use
`--http-cert`/`--http-cert-pem` for TLS, or keep the bind on loopback and terminate TLS at a reverse proxy.

For development, `dotnet run --project Src/Cli/VeloxDev.Cli -- mcp --archive ...` works the same way.

## Plugins

A node library implements `VeloxDev.Cli.Protocol.ICliPlugin` to contribute the host services its nodes need. The
contract assembly references no VeloxDev package and no GUI framework; reference it next to `VeloxDev.Core`:

```csharp
public sealed class MyNodesPlugin : ICliPlugin
{
    public string Name => "MyNodes";

    public void Configure(ICliServiceRegistry services)
        => services.Add(CliServiceScope.Application, typeof(IHelperLocator), new MyHelperLocator());

    public void Initialize(ICliHostContext host) { }

    public void Dispose() { }
}
```

List the plugin assembly in the manifest or pass `--assembly`. The CLI creates one instance per session, calls
`Configure` before building the workflow service root, attaches the root, calls `Initialize`, and only then
deserializes the tree. A node whose builder attribute is the non-generic `[WorkflowBuilder.Node]` therefore gets the
locator-provided helper at construction instead of silently falling back to `ContainerNodeHelper`.

Every plugin's `IHelperLocator` is composed, so two node libraries do not overwrite each other. A duplicate
registration for any other service type is an error that names both plugins. Plugins loaded later through
`LoadAssemblies` are reported as requiring a restart; the running service root is not rebuilt. `GetHostDiagnostics`
lists the discovered plugins, their services, the worker state directory and its retention count, and every node's
actual helper type.

## Execution and redirects

A run is compile-then-drive: `CompilerViewModel.CompileAsync(entry, CompileRole.Root)` produces a `CompiledGraph`,
and `RuntimeEngine.RunAsync` drives it. `RunCompiledWorkflow` returns `runStatus`, `outcome`, `attempts`,
`failures`, the log and the final `data`; `GetNodeResult` computes a single node's result through the terminal
(ancestor-cone) role.

**Redirect is a node contract, not a tool argument.** A node that implements `IRedirectable` is asked for an
upstream target when its drive reports an error or throws; the engine maps that to the node's compile order,
ends the pass, and re-runs from there while keeping the outputs produced before it. A target that is not an
upstream compiled node is ignored with one log line, and redirects are capped at 50.

**The CLI also exposes the host-level fallback.** A node that reports an error without implementing
`IRedirectable` ends the run by default. `SetRedirectOnError(nodeIndex)` — or `--redirect-on-error` at launch —
installs `RuntimeContext.HostRedirect`, so subsequent runs fall back to that upstream node instead. The engine
validates the answer against every failure: it must be an upstream node of the failing one, and an invalid host
answer ends the run rather than being ignored (a node's invalid target is still ignored). A node that implements
`IRedirectable` is unaffected, including its right to decline. The setting is session-wide, not a parameter on a
run call, which is what lets it survive in a worker process and stay one decision rather than one per retry.

What an MCP client can do:

- see how a run ended, including `attempts` and the failure records;
- set or clear a host-level fallback with `SetRedirectOnError` / `ClearRedirectOnError`;
- re-run from an upstream node by calling `RunCompiledWorkflow` with that node's index (a fresh run, not a
  redirect — the preserved-prefix semantics do not apply);
- resume from a checkpoint with `ContinueCompiledWorkflow` in the isolated worker after fixing the graph;
- edit the graph and run again.

It cannot override a node's own redirect contract, and it cannot pass a different target on each call. Both are
deliberate: the node that knows why it failed owns that decision, and one session setting is what the engine and
the worker can agree on.

## Known limits

- **Archive switching is isolated-only and retires runs.** `LoadArchive` stops active worker handles, marks them
  `Retired` and reports them as `retiredHandles` before swapping the session. Under `--in-process-execution` it is
  refused, because the toolkit's run handles belong to the old session; restart the server instead.
- **In-process execution is a debug/controlled-host mode, not production isolation.** The default runs node code
  in a child worker; with `--in-process-execution`, a node that hangs, calls `Environment.Exit`, or crashes a
  native library takes the server down with it. Handle/pause/status do not require this flag.
- **No GUI semantics.** `LocateNode` / `LocateSlot` / `LocateLink`, `MarkDirty`, selection and confirmation
  tools are not exposed; they need a surface and a human.
- **Checkpoints are in memory unless told otherwise.** `--checkpoint-file` writes them through
  `FileCheckpointStore`; the isolated worker passes the same path, so `ContinueCompiledWorkflow` can carry on
  after a stopped run.
- **The worker control channel is local-only.** It binds `127.0.0.1` with an ephemeral port and a one-time token.
  It is not a remote execution API; do not expose it through a proxy.
- **Run state is not merged automatically.** The worker's post-run tree is written and returned as `stateFile`;
  adopting it is an explicit `LoadArchive`, so edits made while the run was in flight are not silently discarded.
- **Results are capped.** The library caps native tool results at 64 KiB; `--max-result-chars` adds an optional
  CLI-level cap over every tool with a `status: truncated` envelope. `--log-file` keeps the full run log on disk.
- **Node code must not write to stdout.** In a worker, stray output makes the result non-JSON and the call is
  reported as a worker failure; in-process, it corrupts the MCP protocol stream. Log through `IRuntimeContext.Log`
  (or stderr), never `Console.WriteLine`.
- **Transport is local by default.** stdio is the default; `--http` binds `127.0.0.1` unless `--http-host` says
  otherwise and requires a bearer token. `/health` and `/ready` are deliberately unauthenticated; keep the bind on
  loopback unless a TLS-terminating proxy is in front. There is no multi-tenant session isolation or per-tool
  approval inside the server; the MCP client's own approval UI is the gate, and `--allow-tool` / `--deny-tool` /
  `--read-only` are the server-side narrowing controls.
- **The workspace sandbox is opt-in.** Without `--workspace`, `SaveArchive`, `LoadAssemblies`, checkpoints, logs
  and the audit file accept any path the process can reach. Set it when the server serves one project. Existing
  links are resolved; a link whose target is outside the workspace is refused.
- **Copies of the process coordinate saves.** `SaveArchive` takes `<archive>.lock` with `FileShare.None`; a second
  process waits up to `--save-lock-timeout-ms` and then fails instead of interleaving writes.
- **The tool package is local.** `dotnet pack` builds `VeloxDev.Cli`; it reaches NuGet only through the release
  step. Until then, install it from the package folder.
- **Plugins are never unloaded.** The default load context unifies by simple name; version mismatches are
  reported as warnings, not isolated. There is no per-plugin `AssemblyLoadContext`; package signatures stay
  opt-in through `--verify-package-signatures`, per-package `requireSignature`, or the `--strict-security`
  profile, and plugin files are unverified unless `--plugin-allowlist` / `--plugin-signer` says otherwise.
  `doctor` reports drift and the allowlist from metadata and file text only and never loads a plugin.
- **A derived tree brings its constructor.** If the root type builds services in its constructor — the demo
  `TreeViewModel` installs an `AgentHelper` — those services and their assemblies must be in the archive's
  dependency closure, and they must be able to run without a UI. A plain `TreeDefaultViewModel` archive does not
  have this constraint.
