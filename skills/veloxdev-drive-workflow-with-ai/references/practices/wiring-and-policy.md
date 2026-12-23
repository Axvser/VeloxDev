# Wiring, providers and policy

## The provider composition

`scope.CreateContextProviders()` returns the providers in this fixed order:

1. the compaction provider, when the host asked for one
2. the scope's own `WorkflowAgentContextProvider`
3. the skills provider, when attached
4. the MCP provider, when attached
5. the sub-agent provider, when attached
6. the framework-native todo provider, when attached
7. the framework-native agent-mode provider, when attached
8. any factory registered with `SetContextProvider`
9. any graph-scope `IAgentContextProviderFactory` factories
10. the graph-scope `IAgentUserContextProvider`, when at least one is registered

The order is fixed rather than the order the host attached things in, so the prompt always reads "context first, instructions after".

⚙ **The scope re-renders tools before every model request.** With `scope.CreateAgent(chatClient, options)` or a wrapped `chatClient.SetAgentSession(scope)`, `AgentInterceptingChatClient` calls `WorkflowAgentScope.RefreshRunContext` before each model call: the `ChatOptions.Tools` list is rebuilt from `ToolCatalogVersion`, and the dynamic instructions and MCP inventory block are replaced when they changed. MCP additions, removals and argument replacements therefore reach the next model request in the current run; changed tools can be called and dispatched by the same function loop. The skill, MCP and sub-agent providers still contribute their own prompt text and session state.

⚙ **Composed tools all go through the workflow scope's policy wrapper.** Each descriptor drives the required permission bits, source, tree-gate participation, tool switch and budget bucket; the workflow scope's shared `ToolPipeline` and `AgentPipeline` enforce the same gates and accounting for every source. A standalone subsystem provider uses its own pipeline — thread-only unless the host passes one — and its tools are not charged to a workflow tree.

⚙ **Every source has one registry entry.** Built-in, custom, skill, sub-agent and MCP management/server tools are all registered once in `WorkflowAgentScope.BuildToolRegistry`; subsystem providers contribute `Tools = null` when composed. Registering a scope-owned tool again through `SetTools` / `SetQueryTools` fails registry construction with `AgentToolRegistrationException` (duplicate canonical name). A tool offered through `ChatOptions.Tools` and through a provider still reaches the model twice, because the framework unions tool lists without deduplicating by name. That is also why `AsAIAgent(providers, instructions)` has no tools parameter.

⚙ **Two providers built from one scope share a session-state key, and the framework rejects that at agent construction.** Build one provider per scope and share the scope instead.

## Threading

⚙ **Every tool call marshals onto the tree's host context.** Creating the tree captures its install `SynchronizationContext` (`TreeHelper<T>.Install`); `WorkflowAgentScope` also captures `SynchronizationContext.Current` at construction. Resolution order is an `IAgentSynchronizationContextProvider` registered in the tree's graph scope, the tree helper's captured context, then the scope's construction context. `SetSynchronizationContext` overrides all of them; pass `null` to disable marshalling.

⚙ **The whole call stays on that context — including everything after an `await`.** `TrackedAIFunction` posts the call through `PipelineDispatch.RunOnContextAsync`, and the wrapper, the pre-body gates, the tool body, the workflow helpers and the pipeline stages carry no `ConfigureAwait(false)`. Post-await work (verifying a connection, the second node of an `ExecuteNodes` batch, the execution engine driving a compiled chain) therefore runs where the components live. Tools registered with `SetTools` / `SetQueryTools` must be `AIFunction` instances and get the same wrapper; any other `AITool` fails registry construction with `AgentToolRegistrationException`.

⚙ **The prompt is built on the agent invocation thread, not on that context.** Anything read there must be thread-safe. `McpStatusViewModel.Snapshot` and `SkillsViewModel.Snapshot` are immutable copies republished on the bound thread whenever the collection changes. Read `Servers` / `Skills` from your UI, and the snapshots from anywhere else.

## Policy

The policy is read per call, so the next call obeys a mid-session change. Permissions are a composable bit set (`AgentPermissions`): `Observe`, `Modify`, `Execute`, `Configure`, `Interact`. `None` (0) is reserved for hidden policy: a tool whose required permissions are `None` is never exposed to the Agent through any channel.

| Gate | Default | Effect |
|---|---|---|
| `Config.AllowNodeExecution` | off | The tools that start or drive node code re-check this at call time and return `disabled by host policy` when it is off. The handle operations are not gated. |
| `Config.AllowedGenericCommands` | empty (blocks both tools) | Narrows `ExecuteCommandOnNode` / `ExecuteCommandById` to the listed command names; `SetAllowedGenericCommands(...)`/`AddAllowedGenericCommands(...)` mutate the config VM. |
| `Config.PromptLanguage` / `Config.OutputLanguage` | English / unset | Prompt rendering language and model answer language; mutations advance the scope version and persist. |
| `SetSelectionHandler` / `SetConfirmationHandler` | null | Registers the interaction tools. A confirmation handler also backs every `Ask` decision and enables `RestrictPermissions` / `RestorePermissions`; the handler sets `AgentConfirmationResult.Deny` or `AllowOnce`. |
| Graph-scope `AgentConfigViewModel` (DI) | new VM | When registered, `scope.Config` resolves to that instance so the host and the scope share one configuration object; otherwise the scope creates one. |
| `Config.Permissions` (`AgentConfigViewModel`) | `All` | Durable granted permission bits; mutating it updates the scope and persists through `IAgentConfigStore`. `Observe` is optional, not implicit. |
| `Config.PermissionRules` (`AgentConfigViewModel`) | empty | Durable rules evaluated before the permission groups; `Deny` wins everywhere. Patterns match a tool name, `permission:Modify`, or `source:mcp:*` (case-insensitive). Mutations persist through `IAgentConfigStore`. |
| `IAgentConfigStore` (DI) | file store | Two operations: `Load()` / `Save(AgentConfigViewModel)`. When a graph scope is bound and no store is registered, the default `FileAgentConfigStore` stores `./veloxdev/workflow/config.agent.json` under the application base directory; loaded once when the scope resolves `Config`. |
| `IAgentPermissionJudge` (DI) | none | Receives a `ToolInvocation` (`Name`, `RequiredPermissions`, `Source`, `Arguments`) only when no rule matched and the required permission bits are granted; a judge that throws denies. |
| `Config.MaxToolCalls` / `MaxReadToolCalls` / `MaxWriteToolCalls` | unlimited | Pre-flight caps; exceeding one returns an error object rather than throwing. Call counts are always enforced and counted. |
| `Config.MaxTokens` | unlimited | Cap on provider-reported tokens. `TokenUsageStage` adds `AgentTurnCompleted.Usage` and `AgentUsageReported`; once `TotalTokens` reaches the cap, tool calls are refused (the model can still answer). `ResetTokenUsage()` clears the ledger. |
| `Config.MaxToolResultChars` | 64 KiB | Cap on one tool result's text. A longer result is replaced by a truncation envelope; `0` disables. |
| `Config.MaxToolIterationsPerRequest` | 128 | Maximum model-to-tool round trips inside one request. |
| `SetWorkflowDirectory(string?)` | `null` | Registers `SaveWorkflowToFile` / `LoadWorkflowFromFile` under an existing directory; `null` disables them. Paths are relative and resolved inside the directory. |
| `SetArtifactSink(IAgentArtifactSink?)` / `SetArtifactDirectory(string?)` / DI `IAgentArtifactSink` | `null` | Registers `SaveArtifact` through the explicit host sink, a sandboxed existing directory, or the graph-scope DI sink; `null` disables it. Overwrite defaults to `false`. |
| `SetWorkflowFileMaxBytes(int)` | 64 MiB | Cap on a document `LoadWorkflow` / `LoadWorkflowFromFile` will accept; `0` removes it. |

⚙ **The interaction handlers are async delegates.** `SetSelectionHandler(Func<AgentSelectionEventArgs, Task>)` receives `Prompt`, `Options`, `AllowMultiSelect` and `FreeTextPrompt`; the handler sets `SelectedOption` (single-select), `SelectedOptions` (multi-select) and/or `FreeTextResponse`. `SetConfirmationHandler(Func<AgentConfirmationEventArgs, Task>)` receives `OperationKey` and `Description`; the handler sets `Result` to `Deny` (the default) or `AllowOnce`. Every confirmation asks again; there is no session-wide approval cache. Passing `null` unregisters the tool. A graph-scope `IAgentSelectionHandler` / `IAgentConfirmationHandler` (or its `DelegateAgent*Handler` adapter) registers the same tool; an explicit `Set*Handler` delegate wins.

```csharp
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Safety;

scope.SetSelectionHandler(args =>
{
    args.SelectedOption = args.Options.Count > 0 ? args.Options[0] : null;
    return Task.CompletedTask;
});
scope.SetConfirmationHandler(args =>
{
    args.Result = AgentConfirmationResult.AllowOnce;
    return Task.CompletedTask;
});
scope.Config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "source:mcp:*"));
```

⚙ **`Config.SetToolEnabled(string toolName, bool enabled = true)` trims the offered set one tool at a time**, for any scope-owned tool (built-in, custom, skill, sub-agent, MCP). `Config.DisabledTools` is the persisted switch set and `Config.IsToolEnabled(name)` reads it. A switch advances the config and scope version, so the next model request receives the change without rebuilding the agent. `McpScope.SetServerEnabled` / `SetToolEnabled` switch a connected server or one server tool without changing its connection.

### Permission groups

| Permission | Tools |
|---|---|
| `Observe` | queries, compile/inspect, logs, previews, file/detail reads, graph traversal, analytics, `GetPermissions`, skill list/read, sub-agent wait/result/list, `GetCompiledRunStatus`, framework-native `todos_get_remaining` / `todos_get_all` / `mode_get` |
| `Modify` | graph/slot/connection/property/layout changes, undo/history, workflow document save/load |
| `Execute` | node/command/compiled-run execution, MCP server tools, custom write tools, sub-agent dispatch/cancel, `ClearFinishedRuns` |
| `Configure` | MCP management, skill load/unload, `RestrictPermissions` / `RestorePermissions`, `ResetToolCallLimit`, framework-native todo/mode tools other than the three read tools |
| `Interact` | `RequestSelection`, `RequestConfirmation` |

⚙ **A rule is `new AgentPermissionRule(PermissionDecision.X, pattern)`**, where `X` is `Allow`, `Ask` or `Deny`. The pattern matches a tool name (`DeleteNode`, `Get*`), a permission group (`permission:Modify`), or a source (`source:mcp:*`); matching is case-insensitive. Source keys are `workflow`, `custom`, `skill`, `subagent`, `mcp:management`, `mcp:<server>`, and `framework`; MCP server tool names are canonical `mcp__<encoded-server>__<encoded-tool>`.

⚙ **Evaluation order:** `None` requirement (hidden) → matching `Deny` rule → matching `Ask` rule → matching `Allow` rule → required permission bits held → optional DI judge → allow. Rules decide directly and override the policy groups; a missing permission bit only denies when no rule matched. A tool with no matching rule and missing required bits is denied. `RequestSelection` / `RequestConfirmation` require `Interact` through this group fallback; an `Allow` rule for those tools overrides that fallback.

⚙ **The prompt states the authorized groups.** `WorkflowAgentScope.BuildDynamicInstructions` renders `## Authorized Permissions` for the effective permission set; when `Configure` is granted it explicitly lists the MCP management/configuration tools including `SetMcpServerArguments`, plus skill configuration, permission control and budget reset. Mutating `AgentConfigViewModel.Permissions` or `PermissionRules` advances the version so the next model request receives the updated authorization block.

⚙ **Every VeloxDev AI tool surface is governed.** Workflow built-ins, custom tools, composed subsystem providers and framework-native todo/mode tools pass through the workflow scope's policy; standalone skill, MCP and sub-agent providers, and `AgentObjectToolkit`, enforce their own `AgentPermissionGate` on the same policy model. Hidden (`None`) tools are filtered from every Agent-visible tool list.

⚙ **Self-management tools:** `GetPermissions` reports granted, effective and restricted state; `RestrictPermissions` can only narrow the current set and must keep `Configure`; `RestorePermissions` returns to the host-granted set. Both mutations require `Configure` and confirmation.

⚙ **The model always has `ResetToolCallLimit`** (permission `Configure`), which puts the question to the user through the confirmation handler and reopens the tree's budget only on agreement; every refusal that names a limit points at it.

## Feedback and budgets

⚙ **The budget split follows each tool's descriptor.** `BudgetBucket.Read` tools count against `MaxReadToolCalls`; `BudgetBucket.Write` tools count against `MaxWriteToolCalls`; `ResetToolCallLimit` has no bucket and is free. Query tools, skills, sub-agent tools, `GetCompiledRunStatus` and MCP reads use the read bucket; mutations, execution tools and MCP server tools use the write bucket. The budget bucket and required permission bits are separate fields of `AgentToolDescriptor`.

⚙ **Executed calls are charged; pre-body refusals are not.** A call that passes the gates and starts its body is charged even when it fails or is cancelled; a call refused before the body (policy, approval, budget, cancellation, interception failure, gate-entry failure) is not charged.

⚙ **Dirty marking is unconditional for attempted tool bodies.** `TrackedAIFunction` marks the tree dirty in its post-body `finally` through `ToolPipeline.AfterExecution`, before result capping and pipeline reporting, so a failure, cancellation or throwing host callback cannot skip it; queries included. Compiled runs also mark from `DirtyMarkingExecutionObserver` on node completion, retry, failure and run end. The frame driver coalesces the marks, and a collection change made off the host context defers its visible-set pass to that context. `TreeHelper.DirtyRequestCount` against `PassRunCount` / `PassEmptyCount` separates raw marks from real virtualization passes; `ResetVirtualizationMetrics()` clears them.

⚙ **`ToolCalled` fires after every executed wrapped call, including failures and cancellations**, with `Outcome` one of `Succeeded` / `Failed` / `Cancelled`. Refused calls and calls cancelled before the body do not raise it; they are published on `scope.Pipeline` as `AgentToolCallCompleted` with `Executed: false`. Every terminal call also publishes `AgentToolCallCompleted` with `Executed` and `Outcome`. Subscribe with `scope.ToolCalled += ...` or `scope.SetToolCallCallback(Func<AgentToolCallEventArgs, Task>)`; the args carry `ToolName`, `Result`, `CallCount` and `Outcome`.

⚙ **Tool errors use one standard envelope.** A tool body reports failure by throwing `AgentToolException(AgentToolError(code, message, details))`; the wrapper returns `{"status":"error","code":...,"message":...,"details":{...}}` and publishes `Failed`. An unhandled exception becomes `code: "unexpected"`; pre-body refusals use the same envelope with codes such as `policy_disabled`, `not_allowed`, `not_approved`, `budget_exhausted` and `cancelled`.

⚙ **Every tool call takes the tree's gate unless its descriptor opts out.** `ToolPipeline.ToolGate` resolves one readers-writer `ToolGate` per tree, shared by every scope over it: `Shared` reads overlap, `Exclusive` edits and executions run alone, and an arriving writer is not starved by a stream of readers. `AgentToolDescriptor.TakesTreeGate` controls participation; the sub-agent wait tool sets it to false so it does not hold the gate while its children need it. A host that sets only the legacy `MutationGate` gets whole-call exclusion.

## Custom tools

`SetTools` / `SetQueryTools` and the tracking wrapper they get are documented in [tools.md](tools.md#adding-your-own-tools).

When mutations fail or a tool appears twice, read [references/pitfalls/wiring.md](../pitfalls/wiring.md).
