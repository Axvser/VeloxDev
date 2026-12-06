# Launching the CLI

## Obtain and select a version

Do this on the command line; the agent runs the checks and the installs.

### Check .NET

```powershell
dotnet --info
dotnet --list-runtimes
```

The target is `net8.0` with `RollForward=LatestMajor`: .NET 8 or a newer major runtime runs it; `dotnet tool`
needs the SDK. If `dotnet` is missing or older than 8, install the .NET 8+ SDK/runtime and re-check.

### Choose the CLI version

The CLI compares the **assembly version** each component assembly references for `VeloxDev.Core`,
`VeloxDev.Extensions.Agent` and `VeloxDev.Extensions.Execution` against its own bundled copy. The component↔host
coupling lives in the view-model layer, and the generated, reflection-free serializer has kept that layer
compatible across Core versions since `10.0.1` — a matching major is not the test.

**1. Read what the components reference.**

```powershell
dotnet list MyNodes.csproj package --include-transitive
```

Once the CLI is running, `ArchiveInfo.compatibility` is the authoritative reading: for every mismatch it
found, `mismatches[]` reports `wanted` (component) and `loaded` (CLI) (step 3). The package list above is
the pre-install shortcut.

**2. Find and install the newest stable CLI.**

```powershell
dotnet tool search VeloxDev.Cli --detail          # published versions; add --prerelease for pre-releases
dotnet tool install --global VeloxDev.Cli --version <x.y.z>
dotnet tool update  --global VeloxDev.Cli --version <x.y.z>   # if already installed
veloxdev --help
```

Omit `--version` for the newest stable. `--tool-path ./.veloxdev` installs project-locally; on Unix,
`~/.dotnet/tools` may not be on `PATH`, so use the absolute shim or add it. Do not chase the components'
Core major; a component built against a newer Core than the CLI bundles is fine. Pin `--version <x.y.z>`
only when you need a reproducible build. The package is a **tool**, not a library: do not add it with
`PackageReference`.

**3. Judge each mismatch in `ArchiveInfo.compatibility.mismatches[]`.**

`wanted` is what the component references; `loaded` is what the CLI bundled.

| Reference | Condition | Action |
|---|---|---|
| `VeloxDev.Core` | `wanted >= loaded` | Fine. |
| `VeloxDev.Core` | `wanted < loaded` and `wanted >= 10.0.1` | Fine. |
| `VeloxDev.Core` | `wanted < loaded` and `wanted < 10.0.1` | Risk: the component is below the supported floor. Rebuild it against `10.0.1`+ and tell the user. |
| `VeloxDev.Extensions.Agent` | `wanted == loaded` | Fine. |
| `VeloxDev.Extensions.Agent` | any difference | Report the risk to the user before running. The Agent package is not a unified model layer and changes often. |
| `VeloxDev.Extensions.Execution` | `wanted == loaded` | Fine. |
| `VeloxDev.Extensions.Execution` | any difference | Report the risk to the user before running. Checkpoint, idempotency-ledger and compiled-graph contracts are versioned with this package. |
| `VeloxDev.Cli.Protocol` | `wanted == loaded` | Fine. |
| `VeloxDev.Cli.Protocol` | any difference | Report it. The plugin contract is versioned with the CLI; a major difference is refused under `--strict-plugin-versions`. |

⚙ `exact` / `unified` / `incompatible` are reporting labels (no drift / minor-patch drift / major drift).
`incompatible` is **not** a hard stop and does not decide the table above.

**4. Verify by exercising the graph.**

Load the archive, call `ListCreatableTypes`, run `ValidateWorkflow`, then a small run. A pairing that passes
those is the real answer.

⚙ `--strict-plugin-versions` refuses a major mismatch at load, for `VeloxDev.Core`,
`VeloxDev.Extensions.Agent`, `VeloxDev.Extensions.Execution` and `VeloxDev.Cli.Protocol` alike. It is an opt-in policy, not the
compatibility rule: minor/patch drift still loads with a warning, the `10.0.1` Core floor is not applied, and an
extension minor/patch difference is still warned about but not refused.

⚙ **Coverage limit.** Only assemblies passed to `--assembly`, listed in the manifest, or loaded through
`LoadAssemblies` are checked; a transitive dependency the resolver finds on its own is not.

⚙ The package bundles `VeloxDev.Core`, `VeloxDev.Extensions.Execution`, `VeloxDev.Extensions.Agent`,
`VeloxDev.Cli.Protocol` and the MCP SDK in `tools/net8.0/any/`; a consumer does not need those references.

## Preflight: `doctor`

```powershell
veloxdev doctor --archive graph.json --manifest graph.json.manifest.json --json
```

`doctor` is the preflight check and needs no running server. It verifies the .NET runtime, parses the
archive and manifest, checks every assembly file, reports plugin version drift from assembly metadata only
(no plugin code is loaded), and checks workspace containment, HTTP token presence and the execution mode.
It exits `0` when there are no errors (warnings alone still exit 0) and `1` otherwise; `--json` prints one
report object.

## Configure an MCP client

The server speaks stdio. Output is the JSON-RPC stream; all logging goes to stderr. The command is the
installed shim (or `dotnet` + the DLL for a checkout):

```powershell
veloxdev mcp --archive C:/work/graph.json --assembly C:/work/lib/MyNodes.dll --workspace C:/work --allow-execution
```

For a checkout or local build:

```powershell
dotnet <checkout>/Src/Cli/VeloxDev.Cli/bin/Debug/net8.0/veloxdev.dll mcp --archive C:/work/graph.json --allow-execution
```

Use the absolute shim path when `~/.dotnet/tools` is not on `PATH`. A client that uses the common
`mcpServers` shape takes the same command and arguments directly:

```json
{
  "mcpServers": {
    "veloxdev": {
      "command": "veloxdev",
      "args": ["mcp", "--archive", "C:/work/graph.json", "--assembly", "C:/work/lib/MyNodes.dll", "--workspace", "C:/work", "--allow-execution"]
    }
  }
}
```

⚙ Use absolute paths in client configuration. The client's working directory is not the CLI's.

## The archive

The document is the library's serializer output. Dependencies and options live in a sidecar, `<archive>.manifest.json`:

```json
{
  "assemblies": [ "lib/MyNodes.dll" ],
  "packages": [
    { "id": "MyCompany.Nodes", "version": "1.2.3", "sha256": "...", "requireSignature": true }
  ],
  "rootType": "MyCompany.ViewModels.MyTreeViewModel",
  "allowExecution": false,
  "allowedCommands": [ "Reset" ]
}
```

- `assemblies` — resolved relative to the manifest and **may not escape the manifest's directory**. Loading runs module initializers; the listed assemblies register their component and serializer types.
- `packages` — NuGet dependencies to restore before loading, each with `id`, `version`, optional `sha256` and `requireSignature`. Restore is never implicit: `--restore` performs it, `--restore-source` sets the feed, and `--verify-package-signatures` validates each `.nupkg`.
- `rootType` — needed when the document was serialized through a concrete tree type (`treeViewModel.Serialize()` writes no root `$type`). Without it the CLI reads the graph into `TreeDefaultViewModel`.
- `allowExecution` — the manifest may opt into execution. `--allow-execution` does the same from the command line. Without either, execution tools are absent.
- `allowedCommands` — component commands the generic command tools may invoke. The `Command` suffix is optional; `--allow-command` adds to this list.

⚙ A missing dependency fails during deserialization with the type name. Add it to the manifest or `--assembly`; do not expect a directory scan.

## `init`

```powershell
veloxdev init --archive graph.json [--manifest graph.json.manifest.json] [--root-type MyTree] [--force]
```

Creates an empty default archive and sidecar manifest. `--force` replaces an existing archive.

## Launch flags

### Archive and loading

| Flag | Effect |
|---|---|
| `--archive <path>` | Required for `mcp`/`run`; `init` creates this path. |
| `--manifest <path>` | Sidecar path. Defaults to `<archive>.manifest.json` if present. |
| `--root-type <name>` | Concrete tree type; overrides the manifest. |
| `--assembly <path>` | Extra dependency; repeatable. `--assemblies a.dll;b.dll` is equivalent. |
| `--workspace <dir>` | Require every user read/write path to be under this existing directory. The worker's temporary snapshot is host-owned and exempt; its adoptable `stateFile` is written under `<workspace>/.veloxdev/worker`. |
| `--single-archive` | Serve one document for the process lifetime; `LoadArchive` is refused, so runtime IDs stay valid. Start a new process per archive. |
| `--no-assembly-copy` | Load dependency DLLs directly from their source directory. The default copies them to `tasks/<taskId>_<timestamp>/` first so the project's build output stays unlocked. |
| `--no-run-csv` | Do not write execution results to `tasks/<taskId>_<timestamp>/runs/<timestamp>_<tool>.csv`. The CSV export is on by default. |

### Dependency restore

| Flag | Effect |
|---|---|
| `--restore` | Restore the manifest's `packages` from NuGet before loading. Never implicit; `mcp`/`run` only. |
| `--restore-source <url>` | NuGet feed for `--restore`; repeatable, defaults to nuget.org. |
| `--verify-package-signatures` | Verify every restored `.nupkg` with `dotnet nuget verify --all`; requires `--restore`. A package may also set `requireSignature`. |
| `--strict-security` | Stricter opt-in profile: verify restored packages, refuse `--http-token` on the command line, and require HTTPS for a non-loopback HTTP host. |

### Execution

| Flag | Effect |
|---|---|
| `--allow-execution` | Adds blocking, background and handle-based execution tools, including node-level execution. `mcp` only. |
| `--allow-command <name>` | Adds `ExecuteCommandOnNode` / `ExecuteCommandById` for this component command. Repeatable; the `Command` suffix is optional. The manifest's `allowedCommands` is merged in. `mcp` only. |
| `--in-process-execution` | Debug/controlled-host mode: runs node code in the server; refuses `LoadArchive`; a crash takes the server down. Not production isolation. |
| `--redirect-on-error <n>` | Session-level fallback node for failures without `IRedirectable`. |
| `--checkpoint-file <path>` | `FileCheckpointStore`; survives a restart. Isolated workers write the same file, and `ContinueCompiledWorkflow` is proxied to that worker. |
| `--log-file <path>` | Full run log on disk; run results name it as `logFile`. |
| `--max-concurrent-runs <n>` | Worker limit (default 2; `0` = unlimited). Queued calls wait. |
| `--worker-kill-grace-ms <n>` | Grace after a run timeout before the worker is killed (default 5000). |
| `--worker-max-memory-mb <n>` | Set `DOTNET_GCHeapHardLimit` on worker processes. |

### Static tool surface

| Flag | Effect |
|---|---|
| `--read-only` | Expose only read-only tools: mutation, layout, execution, redirect and the archive write/load/apply tools are removed. `GetCapabilities` reflects the effective surface. `mcp` only. |
| `--allow-tool <name>` | Expose only the named tools; repeatable. `mcp` only. |
| `--deny-tool <name>` | Remove a tool; repeatable, and takes precedence over `--allow-tool`. `mcp` only. |
| `--metrics` | Expose `GetMetrics` over MCP. `--http` enables it automatically. |
| `--audit-file <path>` | Append every tool audit entry as JSONL and flush after each call; `GetAuditLog` still reads the in-memory ring. `mcp` only. |
| `--max-result-chars <n>` | Truncate any tool result longer than `n` with a `status: "truncated"` envelope; `0` = no CLI cap. Applies to the MCP tool surface. |
| `--save-lock-timeout-ms <n>` | How long `SaveArchive` waits for `<archive>.lock` before failing (default 10000). |

⚙ **The CLI's tool policy is static.** It has no model-side permission mode and no confirmation dialog: `--read-only`, `--allow-tool` and `--deny-tool` decide the surface once at startup, and approval is the MCP client's own tool-approval UI. This is separate from the Agent host's runtime permission mode, which gates each call and can ask the user; the CLI has no equivalent. `GetCapabilities` reports what survived the filter.

### HTTP

| Flag | Effect |
|---|---|
| `--http` | Serve MCP over Streamable HTTP/SSE instead of stdio. Binds loopback by default. |
| `--http-host <host>` | Interface to bind (default `127.0.0.1`). A non-loopback bind exposes the unauthenticated `/health` and `/ready` endpoints; put TLS and a proxy in front. |
| `--http-port <n>` | HTTP(S) port (default `8787`). |
| `--http-token <token>` | Bearer token for HTTP; lowest precedence. Passing it on the command line warns on stderr. |
| `--http-token-file <path>` | Read the bearer token from the first non-empty line; highest precedence. Required for `--http` unless `--http-token` or the env var is set. |
| `--http-max-body-bytes <n>` | Largest request body Kestrel accepts (default 4194304 = 4 MiB). |
| `--http-rate-limit <n>` | Requests per minute per remote IP on the MCP endpoint (default 0 = off); `/health` and `/ready` are exempt. |
| `--http-cert <pfx>` / `--http-cert-password <pwd>` | PKCS#12 certificate; when set the server uses HTTPS. |
| `--http-cert-pem <pem>` / `--http-key-pem <key>` | PEM certificate chain and key for HTTPS. |

⚙ **Token precedence is `--http-token-file` > `VELOXDEV_MCP_TOKEN` > `--http-token` (config `httpToken` is below all of them).** `--http` with no token is a startup usage error (`--http requires a bearer token`); a request that reaches the server without the matching `Authorization: Bearer` header is `401`. There is no multi-tenant session isolation.

### Plugins, config and logging

| Flag | Effect |
|---|---|
| `--strict-plugin-versions` | Refuse a plugin whose `VeloxDev.Core`, `VeloxDev.Extensions.Agent`, `VeloxDev.Extensions.Execution` or `VeloxDev.Cli.Protocol` reference has a different major version. Default: load it and warn. |
| `--plugin-allowlist <path>` | Trust a plugin file only when its SHA-256 is in this host-side text allowlist. One hash per line, optional label; `sha256sum` / `Get-FileHash` output works, `#` comments. Applies to explicit, transitive and native plugin files. |
| `--plugin-signer <thumbprint>` | Trust a plugin only when its Windows Authenticode signer certificate matches; repeatable. Non-Windows is a startup error; use the allowlist there. With both flags, both checks must pass. |
| `--config <path>` | Load this startup config JSON on top of the discovered user/project configs. Relative to cwd; command-line arguments still win. |
| `--no-config` | Ignore every startup config file. Isolated workers pass this themselves. |
| `--trust-project-config` | Trust an auto-discovered project `veloxdev.json` / `.veloxdev/config.json` for code-related keys (`assemblies`, `restore`, `allowExecution`, `inProcessExecution`, plugin trust). `VELOXDEV_TRUST_PROJECT_CONFIG=1` is equivalent. |
| `--log-level <trace\|debug\|info\|warn\|error>` | Minimum CLI log level on stderr (default `warn`, which keeps stdio quiet). |
| `--log-format <text\|json>` | CLI log format on stderr (default `text`); JSON lines carry `ts`, `level`, `event` and fields. |
| `--json` | `doctor` only: print the report as one JSON object. |
| `--force` | `init` only: replace an existing archive/manifest. |
| `--help`, `--version` | Print usage or the informational version and exit. |

## Startup config

The CLI reads JSON before parsing arguments: the user file `~/.veloxdev/config.json`, then the nearest project
`veloxdev.json` / `.veloxdev/config.json` from the working directory upward, then `--config`; command-line
arguments win last. Config paths resolve from the config file's own directory, CLI paths from the working
directory. Lists merge config-first and dedupe; scalars are overridden by the next layer.

⚙ **A discovered project config is untrusted by default.** It can set archive/workspace/log/result/tool-policy keys,
but `assemblies`, `restore`, `restoreSources`, `allowExecution`, `inProcessExecution`, `pluginAllowlist` and
`pluginSigners` are stripped unless the operator passes `--trust-project-config` or sets
`VELOXDEV_TRUST_PROJECT_CONFIG=1`. The ignored keys are reported on stderr, by `doctor`, and in diagnostics.
Only the user config and an explicitly named `--config` are trusted. Isolated workers ignore config entirely.

⚙ Unknown keys fail with the file and key name; `//`, `/* */`, trailing commas and `$schema` are accepted. Config
is read once at startup.

⚙ **Plugin trust is host-side, never manifest-side.** `--plugin-allowlist` hashes and `--plugin-signer`
thumbprints come from the operator, not the archive. Every plugin assembly, transitive dependency and native library
is checked before it is mapped; the allowlist is exact-build, so a rebuild or a new dependency needs a new entry. The
isolated worker receives the same policy. `ArchiveInfo.pluginTrust` / `GetCapabilities.pluginTrust` report the mode;
`veloxdev doctor` parses the allowlist without executing plugin code.

## One-shot execution

`run` is the same executable the MCP server uses as its worker. It always executes.

```powershell
veloxdev run --archive graph.json --start 0
veloxdev run --archive graph.json --start 0 --node-result
veloxdev run --archive graph.json --start 0 --seed '{"input":1}' --timeout-ms 30000
veloxdev run --archive graph.json --start 0 --log-file run.log --output-tree post-run.json
```

- `--start` is the 0-based node index from `ListNodes` (or a serialized archive's node order).
- `--node-result` uses the terminal role and computes that node from its ancestor cone.
- `--output-tree` writes the post-run tree and puts `stateFile` in the JSON result.
- Exit code: `0` when the result's `status` is `ok` — including a run whose `outcome` is `Failed`, so inspect `outcome` / `endedWithError` separately; `1` when the tool call itself failed (`status: error`, including a timeout) or the requested output was not written; `2` for a usage error.

⚙ A node that writes to stdout makes the result non-JSON; the symptom and fix are in [runtime.md](../pitfalls/runtime.md).

