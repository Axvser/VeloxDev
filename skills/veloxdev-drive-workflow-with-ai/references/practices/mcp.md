# MCP servers

`McpScope` installs, launches, connects and monitors external Model Context Protocol servers. In a workflow scope its management and server tools join the workflow provider's shared registry; a standalone `McpScope` contributes them through its own context provider. Every tool is wrapped like any other.

```csharp
using System;
using System.Collections.Generic;
using VeloxDev.AI;
using VeloxDev.AI.MCP;

var mcp = new McpScope()
    .SetMcpRoot(".evn/mcp")                                     // default: AppContext.BaseDirectory + ".evn/mcp"
    .SetConnectionTimeout(TimeSpan.FromSeconds(30))
    .SetSynchronizationContext(SynchronizationContext.Current)
    .SetOAuthAuthorizationRedirect(async (authUri, redirectUri, ct) =>
    {
        await OpenBrowserAsync(authUri);                        // host functions
        return await WaitForCallbackAsync(redirectUri, ct);     // return the full callback URL or its query
    });

var configs = new[]
{
    new McpServerConfiguration
    {
        Name = "Microsoft Learn",
        Description = "Remote MCP server",
        RunMode = McpServerRunMode.Http,
        Endpoint = "https://learn.microsoft.com/api/mcp",
        Options = new Dictionary<string, object?> { ["connectionTimeout"] = 30 }, // seconds
    },
};

var tools = await mcp.LoadAsync(configs, cancellationToken);
```

A standalone host attaches the provider and needs no workflow tree; its own `PermissionGate` and `SetConfirmationHandler(Func<string, string, Task<bool>>)` govern management approvals:

```csharp
using VeloxDev.AI;
using VeloxDev.AI.MCP;

var agent = chatClient.AsAIAgent([mcp.CreateContextProvider()]);
```

## `McpServerConfiguration`

| Field | Meaning |
|---|---|
| `Name` | identity; also the key for `UnloadServer` and `GetServerTools` |
| `Description` | shown in the agent's MCP management tools |
| `RunMode` | how to launch — see below |
| `Package` | the package, module, dll path or executable, depending on `RunMode` |
| `Version` | honoured by `Npm` and `Pip` only; ignored by `Npx`, `Uvx`, `Dotnet`, `Exe` |
| `Arguments` | passed through to the server |
| `Endpoint` | the URL, for `Http` |
| `Options` | an `IReadOnlyDictionary<string, object?>` of option name → value (a primitive, a nested map, or an array) |

| `McpServerRunMode` | Launches | `Package` is |
|---|---|---|
| `Normal` | `{Package} {args}` exactly as written; the OS resolves PATH or an absolute path; no install, no root prefix | the command |
| `Npm` | installs, then runs the package's main/bin from `node/` | an npm name |
| `Npx` | `npx -y {pkg} {args}` | an npm name |
| `Uvx` | `uvx {pkg} {args}` | a PyPI name |
| `Pip` | builds a venv, installs, runs `{venv}/python -m {module}` | a PyPI name (dashes become underscores) |
| `Dotnet` | `dotnet {dll} {args}` from `dotnet/` | a dll path under the root |
| `Exe` | executes `exe/{Package}` | any executable |
| `Http` | Streamable HTTP with an SSE fallback | unused — uses `Endpoint` |

## Options

| Key | Modes | Meaning |
|---|---|---|
| `env` | stdio | environment variables |
| `workingDirectory` | stdio | process working directory |
| `headers` | HTTP | additional request headers, e.g. `Authorization` |
| `oauth` | HTTP | `clientId`, `clientSecret`, `redirectUri`, `scopes` |
| `connectionTimeout` | HTTP | seconds (number) or a TimeSpan string |
| `transportMode` | HTTP | `AutoDetect` · `StreamableHttp` · `Sse` |
| `ownsSession` | HTTP | whether the scope owns the session lifetime |

⚙ **An unknown key is rejected at startup.** The options map is validated against these names; the error names the offending key(s). A key is matched case-insensitively.

⚙ **It is a dictionary, not an anonymous object.** Use `Dictionary<string, object?>`; a nested section is another `Dictionary<string, object?>`, and a list is an array of primitives. The serialized archive format carries these types and not anonymous types.

## Reading `.mcp.json`

`McpConfigurationFile.Load(path)` / `Parse(json)` reads the common `{ "mcpServers": { … } }` document used by Claude Code and other MCP clients. A local entry becomes `McpServerRunMode.Normal` (`command` → `Package`, `args` → `Arguments`); a `url` entry becomes `Http`; `env`, `cwd`, `headers` and `type: "sse"` map to `Options`; `disabled: true` entries are skipped; `${VAR}` / `${VAR:-default}` references are expanded from the process environment.

```csharp
using VeloxDev.AI.MCP;

var configs = McpConfigurationFile.Load(".mcp.json");
mcp.SetServersFromFile(".mcp.json");                   // pre-register
await mcp.LoadConfigurationFileAsync(".mcp.json", ct);  // load now (replace semantics)
```

The loader does **not** guess an ecosystem from the command: `node`, `python` and `docker` are valid `Normal` commands, while `Npx`/`Uvx`/`Pip`/`Dotnet`/`Exe` remain for hosts that want VeloxDev to install or place the package.

## Lifecycle and status

```text
NotStarted → Installing (local modes only) → Connecting → Connected | Error
```

`mcp.Status` is a bindable `McpStatusViewModel`: `Servers`, `ConnectedCount`, `ErrorCount`, `WorkingCount`, `IsAllReady`, `HasError`, `IsLoading`, and `Snapshot`. It is updated live and marshalled to the synchronization context. Read `Servers` from the UI and `Snapshot` from elsewhere. Switch a server through `SetServerEnabled`; assigning `McpServerStatusViewModel.IsEnabled` directly does not advance `McpScope.Version`.

| Member | Effect |
|---|---|
| `LoadAsync(configs, ct)` | clears the previously loaded tool sets, then loads each server (replace semantics) |
| `AddAsync(config, ct)` | loads one server without disturbing the others; records the configuration |
| `SetServers(configs...)` / `SetServersFromFile(path)` | pre-registers configurations the Agent may load by name; `RegisteredServers` reads them |
| `GetServerTools(name)` | one server's tools |
| `UnloadServer(name)` / `UnloadServerAsync(name)` | tears down a known server's connection and tools, resets its row to `NotStarted` (clearing any error) and keeps the configuration; returns whether the server was known; prefer the async overload |
| `RemoveServer(name)` / `RemoveServerAsync(name)` | unregisters the configuration, removes its status row, tools and remembered switches, and disposes any connection; returns whether anything was known |
| `SetServerEnabled(name, enabled)` / `IsServerEnabled(name)` / `DisabledServerNames` | switch a server's tools off or on without touching its connection; remembered across reloads and mirrored to the status row |
| `SetToolEnabled(serverName, toolName, enabled)` / `IsToolEnabled(serverName, toolName)` | switch one tool of one server, keyed `server/tool`; remembered across reloads |
| `LoadedTools` | the aggregate tool set currently offered |
| `ServerError` | `Action<McpServerConfiguration, Exception>` raised when a server fails to load |
| `DisposeAsync()` | disposes every connected server's client |

⚙ **Unload keeps the configuration; removal forgets the server.** `UnloadServerAsync` returns `true` for any known server — registered, tracked in status, hosted or carrying loaded tools — and `false` without mutating state for an unknown name. `RemoveServerAsync` clears the configuration, status row, server/tool switches and connection, then advances `Version`; its Agent tool is `RemoveMcpServer`. A failed `AddMcpServer` stays registered with an `Error` status row so it can be retried with `LoadMcpServers` or removed with `RemoveMcpServer`.

⚙ **`McpScope` implements `IAsyncDisposable`.** `await using var mcp = new McpScope()` disposes every connected client, and assigning the scope to `IAsyncDisposable` is valid.

⚙ **A failing server does not fail the batch.** `LoadOneAsync` catches everything except `OperationCanceledException`, records the message on that server's state, raises `ServerError(config, ex)`, and returns an empty array. Cancellation propagates.

⚙ **HTTP timeouts are enforced host-side.** The scope wraps the connect in a linked `CancellationTokenSource` and rethrows it as a `TimeoutException`.

⚙ **Installation is memoized process-wide.** Loading two servers that share an npm package installs it once. Loading a configuration whose name already exists reuses the existing status entry.

## Merging with the agent

Attach the scope and let its context provider carry both halves:

```csharp
scope.SetMcps(mcp);
```

That contributes a factual prompt block listing connected MCP servers with their state and tool counts, each turn from the scope's current state. Any `IMcpServerProvider` registered in the tree's graph scope also contributes its configurations to `SetMcps`. In a workflow scope the workflow provider contributes the tools themselves from the shared registry; the MCP provider contributes no tool list. A standalone `McpScope` provider contributes both the inventory text and its tools.

Management tools, all registered on a normal scope: `ListMcpServers`, `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer`, `DescribeMcpServer`, `AddMcpServer`, `SetMcpServerArguments`, plus the four resource/prompt reads `ListMcpResources`, `ReadMcpResource`, `ListMcpPrompts`, `GetMcpPrompt`. The reading tools require `Observe`; `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer`, `AddMcpServer` and `SetMcpServerArguments` require `Configure`. A granted view (the MCP surface handed to a spawned child) registers only the reading tools.

⚙ **Resources and prompts are part of the surface.** A server that exposes only resources has no tools to export; `ListMcpResources` / `ReadMcpResource` make it visible to the model. `ReadMcpResource` returns text (binary content is reported by type and size, not pasted) and caps each body by `maxChars` (default 65536); `GetMcpPrompt` expands a template with a JSON argument object and caps the total message text the same way. Both call the protocol through `HostedMcpServer`, under the same per-server rebuild gate as a tool call.

⚙ **The shared registry registers the MCP tools once.** Registering a management or server tool name again with `SetTools` fails registry construction with `AgentToolRegistrationException` (duplicate canonical name). A tool offered through `ChatOptions.Tools` and through the provider still reaches the model twice, because the framework unions tool lists without deduplicating by name.

⚙ **Server tools use canonical names.** Each connected server tool is exposed as `mcp__<encoded-server>__<encoded-tool>`. Encoding keeps `[A-Za-z0-9-]` literally and writes every other UTF-8 byte as `_xHH` (so `_` is `_x5F`); names over 64 characters are truncated with a `_h` plus 16-hex-digit FNV-1a-64 suffix. The descriptor keeps the server's raw name in `RawName`; rules and tool switches match the canonical `Name`. Invalid names, duplicate canonical names, and non-MCP tools claiming the `mcp__` prefix fail registry construction with `AgentToolRegistrationException`.

⚙ **Registering configurations on the scope is what makes them reloadable.** `mcp.SetServers(...)` pre-registers the ones the Agent may load by name; `LoadAsync` and `AddAsync` also record whatever they are given, so a host that only loads directly still ends up with a reloadable set.

⚙ **`SetMcps` makes a connected server's tools first-class.** They join the tool set through the workflow provider's registry, wrapped like every other tool, so they are counted against `MaxToolCalls` / `MaxReadToolCalls` / `MaxWriteToolCalls`, marshalled onto your synchronization context, and raise `ToolCalled` for executed calls. It also wires the MCP management tools to the scope's own confirmation handler and hands them the scope's permission policy.

⚙ **Merging `mcp.LoadedTools` into `ChatOptions.Tools` by hand bypasses the wrapper and duplicates every tool**, because the provider already offers them.

⚙ **MCP tool and inventory changes apply to the next model request in the same run** when the agent uses the refresh installed by `CreateAgent` / `SetAgentSession`: after `AddMcpServer`, `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer` or `SetMcpServerArguments`, VeloxDev refreshes the scope-owned tools in the ChatOptions tool list and the MCP inventory before the next model call; tools contributed by other context providers stay; no new agent run is needed.

## Two classifications, one per origin

⚙ A connected server's own tools are third-party code: `RequiredPermissions = Execute`, `BudgetBucket = Write`, source `mcp:<server>`, canonical name `mcp__<encoded-server>__<encoded-tool>`. A host rule such as `scope.Config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Ask, "source:mcp:*"))` gates them.

⚙ The management tools require `Configure` and are write-budgeted — except those in `McpAgentToolkit.ReadToolNames` (`ListMcpServers`, `DescribeMcpServer`, and the resource/prompt reads), which require `Observe` and are read-budgeted, with source `mcp:management`.

⚙ **The session's permission set decides, and on a normal scope all management tools are always registered.** Management read tools require `Observe`; `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer`, `AddMcpServer` and `SetMcpServerArguments` require `Configure`; server tools require `Execute`. Rules can add `Ask`/`Deny`/`Allow`. A refusal names the required permission or rule. A **standalone** `McpScope` provider attaches `McpScope.PermissionGate` to its own pipeline; `AddMcpServer` and `SetMcpServerArguments` keep their own confirmation step.

## Adding and reconfiguring at runtime

⚙ **`AddMcpServer` asks about the kind, not only the name.** A local run mode installs and launches software; an Http endpoint only sends data out. The tool puts a synthesised `mcp-add:local` / `mcp-add:http` call to the same policy, which is what lets the host add a `Deny` rule for `mcp-add:local` and leave Http servers alone.

⚙ **Permissions are a runtime policy setting.** Mutating `AgentConfigViewModel.Permissions` changes what the call wrapper grants, asks or denies and updates the `## Authorized Permissions` prompt block; tool availability and tool descriptions stay unchanged. Mutations persist through the DI `IAgentConfigStore`.

⚙ **Management is governed by permissions only.** `AddMcpServer`, `LoadMcpServers`, `UnloadMcpServer`, `RemoveMcpServer` and `SetMcpServerArguments` require `Configure` (plus host rules); once granted, the tools are not blocked internally. `SetMcpServerArguments` can replace launch arguments with `argumentsJson` or incrementally append/remove with `addArgumentsJson` / `removeArgumentsJson`, restarting the same server; a concurrent argument change is rejected with `invalid_state`.

⚙ **A configuration change follows on the next model request.** `SetServers` re-registers by name at any time; an already-connected server follows the new configuration on reload — connecting first and releasing the old connection only once the new one answers, so a configuration that cannot be reached leaves the working connection serving. `SetMcpServerArguments` returns `arguments`; an unchanged list does not restart the server.

⚙ **A server's tools keep their identity across that.** The model holds `McpToolProxy` instances owned by the scope, not the connection's own tools: a rebuild replaces the client underneath, and the tool names and objects do not move; the next model request receives the update when `McpScope.Version` advances.

⚙ **`ListMcpServers` reports how each server was launched** — the flat fields and a complete launch configuration JSON object under `config` (name, description, runMode, package, version, arguments, endpoint). The host connection `Options` are deliberately **not** projected: they carry authorization headers, an OAuth client secret and environment variables.

⚙ **Unloading tears the connection down.** `UnloadServerAsync` disposes the client, which for stdio modes terminates the child process. The synchronous `UnloadServer` does the same, blocking; prefer the async overload. The clients are retained for as long as their tools are offered — an `McpClientTool` holds a reference to its client.

## Prompting

`ProvideProgressiveContextPrompt(language)` builds a minimal prompt containing only the workflow architecture rules. Dynamic instructions — selection, output language, custom-tool prompt and authorized permissions — are contributed per invocation by the workflow provider. MCP contributes only the factual server/tool inventory.

When a server fails, duplicates tools, or installs software unexpectedly, read [references/pitfalls/mcp.md](../pitfalls/mcp.md).
