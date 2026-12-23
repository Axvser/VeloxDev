# Pitfalls — MCP

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [mcp.md](../practices/mcp.md).

## A server fails but the others load

**Symptom:** one server is `Error`, the rest are `Connected`.

**Cause:** a failing server is isolated by design. `LoadOneAsync` records the message, raises `ServerError`, and returns an empty tool set; the batch continues.

**Fix:** inspect `mcp.Status.Servers` and the `ServerError` payload. A bad config, a missing runtime, or a refused launch is local to that server.

## A server has no tools after loading

**Symptom:** the server reports `Connected`, but no tools appear.

**Cause:** in a workflow scope the server's tools are contributed by the workflow provider through the shared registry, which includes tools from `SetMcps`; a standalone `McpScope` exposes them through its provider or `LoadedTools` / `GetServerTools`. The server may also have started with an empty tool set.

**Fix:** attach `SetMcps` on a workflow scope; on a standalone MCP host, take the tools from the provider. Check the server's own tool list in its status.

## Every MCP tool appears twice

**Symptom:** the model sees duplicate tool names.

**Cause:** `mcp.LoadedTools` was merged into `ChatOptions.Tools` while the provider also offers them. The framework unions tool lists without deduplicating.

**Fix:** remove the manual merge. `SetMcps` is the only route that wraps and contributes them correctly.

## A typo in `Options` aborts startup

**Symptom:** the server fails with "unknown Options key(s)".

**Cause:** the options map is validated against the known names; an unknown key is a startup failure.

**Fix:** use one of `env`, `workingDirectory`, `headers`, `oauth`, `connectionTimeout`, `transportMode`, `ownsSession`, and a nested `Dictionary<string, object?>` for a section. An anonymous object is not accepted.

## The model installs software on the user's machine

**Symptom:** a local MCP server is installed and launched although the host did not intend it.

**Cause:** `AddMcpServer` with a local run mode installs and runs software; the mode decides whether the call asks, and no `Deny` rule forbids the kind.

**Fix:** add `new AgentPermissionRule(PermissionDecision.Deny, "mcp-add:local")` to the scope's `AgentConfigViewModel.PermissionRules`. It refuses local adds while Http servers stay unaffected. Standalone `McpScope` tools are also gated through `McpScope.PermissionGate` and its confirmation handler.

## A standalone `McpScope` runs management tools without asking

**Symptom:** `LoadMcpServers` / `UnloadMcpServer` run without a prompt.

**Cause:** a standalone scope has no permission rules asking for management tools; `AddMcpServer` and `SetMcpServerArguments` ask for themselves, while load/unload use the standalone gate's policy.

**Fix:** configure `McpScope.PermissionGate.Config.Permissions` / `.PermissionRules` or compose the scope into a workflow agent.

## A reconfigured server drops its old tools

**Symptom:** after changing a server's configuration, the model's tool names change or disappear.

**Cause:** the old connection was released before the new one answered, or the new configuration offers a different tool set.

**Fix:** reconfiguration connects first and releases the old connection only after the new one answers. Tool objects are `McpToolProxy` instances, so names stay stable while the client underneath is replaced; the provider re-renders on the next model request when `McpScope.Version` advances.

## A failed add leaves a server behind

**Symptom:** `AddMcpServer` reports failure, but the name remains in `ListMcpServers` / `RegisteredServers` with state `Error`.

**Cause:** `AddAsync` registers the configuration before connecting; a failed connect intentionally keeps it registered so it can be retried.

**Fix:** retry with `LoadMcpServers` (or `SetMcpServerArguments`), or call `RemoveMcpServer` / `McpScope.RemoveServerAsync` to unregister the configuration, remove the status row, clear its switches and dispose any connection. `UnloadMcpServer` / `UnloadServerAsync` only disconnects a known server and keeps it registered.

## Unloading does not terminate a stdio server

**Symptom:** the child process keeps running.

**Cause:** the synchronous `UnloadServer` was used and the host did not wait, or the scope was not disposed.

**Fix:** prefer `UnloadServerAsync`; dispose the scope when the session ends. The synchronous overload blocks until the client is disposed.
