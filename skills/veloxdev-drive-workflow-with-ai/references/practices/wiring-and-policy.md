# Wiring, providers and policy

## The provider composition

`scope.CreateContextProviders()` returns the providers in a fixed order:

1. the compaction provider, when the host asked for one
2. the scope's own `WorkflowAgentContextProvider`
3. the skills provider, when attached
4. the MCP provider, when attached
5. the sub-agent provider, when attached
6. the framework-native todo provider, when attached
7. the framework-native agent-mode provider, when attached
8. any factory registered with `SetContextProvider`

The order is fixed rather than the order the host attached things in, because the framework concatenates what providers contribute; the prompt always reads "context first, instructions after".

⚙ **The scope's provider re-renders per turn.** In a workflow scope it contributes the whole current tool set — built-in, custom, skill, sub-agent and MCP tools — from one immutable tool registry, with each tool carrying a descriptor for permission category, budget bucket and source. It also contributes the dynamic instructions: current node selection, output language and custom-tool prompt. The skill, MCP and sub-agent providers contribute only their own factual prompt text (enabled host skills, MCP inventory, sub-agent roster/briefing) and session state. A skill switched off, a tool registered late, or a server loaded mid-session reaches the model on the next agent run without rebuilding the agent (an in-progress run keeps its starting tool list).

⚙ **Composed tools all go through the workflow scope's policy wrapper.** Each descriptor drives the permission category, source, tree-gate participation, tool switch and budget bucket; the workflow scope's shared `ToolPipeline` and `AgentPipeline` enforce the same gates and accounting for every source. A standalone subsystem provider uses its own pipeline — thread-only unless the host passes one — and its tools are not charged to a workflow tree. A subsystem never decides this for itself.

⚙ **Every source has one registry entry.** Built-in, custom, skill, sub-agent and MCP management tools are all registered once in `WorkflowAgentScope.BuildToolRegistry`; subsystem providers contribute `Tools = null` when composed. Registering any of them again through `SetTools` / `SetQueryTools` puts them in the prompt twice, because the framework unions tool lists without deduplicating by name. That is also why `AsAIAgent(providers, instructions)` has no tools parameter.

⚙ **Two providers built from one scope share a session-state key, and the framework rejects that at agent construction.** Build one provider per scope and share the scope instead.

## Threading

⚙ **`SetSynchronizationContext` marshals every tool call onto the context.** Call it while on the UI thread.

⚙ **The whole call stays on that context — including everything after an `await`.** The wrapper posts the call, and a posted callback resumes on the context, so a tool's post-await work (verifying a connection, the second node of an `ExecuteNodes` batch, the execution engine driving a compiled chain) runs where the components live. The tool bodies carry no `ConfigureAwait(false)` for that reason. Your own `SetTools` / `SetQueryTools` tools get the same wrapper when they are `AIFunction`; any other `AITool` type passes through untouched.

⚙ **The prompt is built on the agent invocation thread, not on that context.** Anything read there must be thread-safe. `McpStatusViewModel.Snapshot` and `SkillsViewModel.Snapshot` are immutable copies republished on the bound thread whenever the collection changes. Read `Servers` / `Skills` from your UI, and the snapshots from anywhere else.

## Policy

The policy is read per call, so the next call obeys a mid-session change.

| Gate | Default | Effect |
|---|---|---|
| `SetAllowNodeExecution(bool)` | off | The tools that start or drive node code re-check this at call time and return `disabled by host policy` when it is off. The handle operations are not gated. |
| `SetAllowedGenericCommands(params string[])` | empty | Narrows `ExecuteCommandOnNode` / `ExecuteCommandById` to the listed command names. |
| `SetSelectionHandler` / `SetConfirmationHandler` | null | Registers the interaction tools. A confirmation handler also backs every `Ask` decision and enables the plan-mode pair. |
| `SetPermissionMode(AgentPermissionMode)` | `Auto` | The mode matrix below. The runtime variant `TrySetPermissionMode(mode)` returns whether the mode moved. |
| `SetPermissionRule(decision, patterns…)` | none | The fine layer beneath the mode; `Deny` holds in every mode, including `Bypass`. |
| `WithoutPermissionRules()` | — | Removes every rule; the mode is untouched. |
| `SetPermissionJudge(Func<ToolInvocation, PermissionDecision>)` | none | Decides what `Auto` would otherwise settle; a judge that throws denies. |
| `SetAutoMarkDirty(bool)` | — | Retained for source compatibility; the parameter is ignored. Dirty marking is unconditional. |
| `SetMaxToolCalls` / `SetMaxReadToolCalls` / `SetMaxWriteToolCalls` | unlimited | Pre-flight caps; exceeding one returns an error object rather than throwing. **Not enforced in `Bypass` and not counted either** — that mode asks nothing, and a count the model could only pass by asking would be a dialog it cannot reach. With no spend recorded, delegation is bounded by the granted number each level hands down (and `SpawnBudget` at the root), not by a shared pot. |
| `SetMaxTokens(int)` | unlimited | Cap on provider-reported tokens. `TokenUsageStage` adds `AgentTurnCompleted.Usage` and `AgentUsageReported`; once `TotalTokens` reaches the cap, tool calls are refused (the model can still answer). `ResetTokenUsage()` clears the ledger. **Still enforced in `Bypass`**: it caps spend, not call count. |
| `SetMaxToolResultChars(int)` | 64 KiB | Cap on one tool result's text. A longer result is replaced by a truncation envelope; `0` disables. Per-tool `max*` parameters give a better answer than this last line of defence. |
| `SetWorkflowDirectory(string?)` | `null` | Registers `SaveWorkflowToFile` / `LoadWorkflowFromFile` under an existing directory; `null` disables them. Paths are relative and resolved inside the directory. |
| `SetWorkflowFileMaxBytes(int)` | 64 MiB | Cap on a file `LoadWorkflowFromFile` will read; `0` removes it. |

⚙ **The interaction handlers are async delegates.** `SetSelectionHandler(Func<AgentSelectionEventArgs, Task>)` receives `Prompt`, `Options`, `AllowMultiSelect` and `FreeTextPrompt`; the handler sets `SelectedOption` (single-select), `SelectedOptions` (multi-select) and/or `FreeTextResponse`. `SetConfirmationHandler(Func<AgentConfirmationEventArgs, Task>)` receives `OperationKey` and `Description`; the handler sets `Result` to `Deny` (the default), `AllowOnce` or `AllowAlways`, and `AllowAlways` is remembered for the session under that key. Passing `null` unregisters the tool.

⚙ **`SetToolEnabled(string toolName, bool enabled = true)` trims the offered set one tool at a time**, built-in or custom. The runtime variant `TrySetToolEnabled(name, enabled)` returns whether the switch moved; `IsToolEnabled(name)` reads it. A switch advances the scope version, so the provider re-renders on the next turn without rebuilding the agent.

### The mode matrix

| Mode | `Read` / `Interact` | `Edit` | `Execute` | `Curate` |
|---|---|---|---|---|
| `Plan` | allow | deny | deny | deny |
| `Manual` | allow | ask | ask | ask |
| `AutoEdit` | allow | allow | ask | ask |
| `Auto` (default) | allow | allow | allow | ask |
| `Bypass` | allow | allow | allow | allow |

⚙ **A rule is `new AgentPermissionRule(PermissionDecision.X, pattern)`**, where `X` is `Allow`, `Ask` or `Deny`. The pattern matches a tool name (`DeleteNode`, `Get*`), a category (`category:Edit`), or a source (`source:mcp:*`). Source keys are `workflow`, `custom`, `skill`, `subagent`, `mcp:management`, and `mcp:<server>`; MCP server tool names are canonical `mcp__<encoded-server>__<encoded-tool>`.

⚙ **`SetPermissionJudge` receives a `ToolInvocation`** — `Name`, `Category`, `Source`, `Arguments` — and runs only in `Auto`, for calls no rule settled.

⚙ **`TrySetPermissionMode` is the runtime switch** and returns whether the mode moved. Permission mode changes runtime policy only; tool names and prompt text do not change with it.

⚙ **A confirmation is how an `Ask` is answered.** With no handler registered, an unanswerable prompt denies.

⚙ **The mode is enforced inside the call wrapper**, on the two hooks every slice shares, so it reaches MCP-sourced and skill-sourced tools as well.

⚙ **A spent budget is not a dead end.** The model always has `ResetToolCallLimit`, which puts the question to the user through the confirmation handler and reopens the tree's budget only on agreement; every refusal that names a limit points at it. In `Bypass` the call counts are not enforced, so a spent count is nothing to extend — only the token cap can still raise that question.

## Feedback and budgets

⚙ **The budget split follows each tool's descriptor.** `BudgetBucket.Read` tools count against `MaxReadToolCalls`; `BudgetBucket.Write` tools count against `MaxWriteToolCalls`; `ResetToolCallLimit` has no bucket and is free. Query tools, skills, sub-agent tools, `GetCompiledRunStatus` and MCP reads use the read bucket; mutations, execution tools and MCP server tools use the write bucket. The budget bucket and permission category are separate fields of `AgentToolDescriptor`.

⚙ **Executed calls are charged; pre-body refusals are not.** A call that passes the gates and starts its body is charged even when it fails or is cancelled; a call refused before the body (policy, approval, budget, cancellation, interception failure, gate-entry failure) is not charged. In `Bypass` call counts are neither enforced nor counted.

⚙ **Dirty marking is unconditional for executed calls.** The toolkit marks the tree dirty after a successful call and after a failure or cancellation (a failed edit may have changed the graph halfway); queries included. The frame driver coalesces the marks. `TreeHelper.DirtyRequestCount` against `PassRunCount` / `PassEmptyCount` separates raw marks from real virtualization passes; `ResetVirtualizationMetrics()` clears them.

⚙ **`ToolCalled` fires after every executed wrapped call, including failures and cancellations**, with `Outcome` one of `Succeeded` / `Failed` / `Cancelled`. Refused calls and calls cancelled before the body do not raise it; they are published on `scope.Pipeline` as `AgentToolCallCompleted` with `Executed: false`. Every terminal call also publishes `AgentToolCallCompleted` with `Executed` and `Outcome`.

⚙ **Tool errors use one standard envelope.** A tool body reports failure by throwing `AgentToolException(AgentToolError(code, message, details))`; the wrapper returns `{"status":"error","code":...,"message":...,"details":{...}}` and publishes `Failed`. An unhandled exception becomes `code: "unexpected"`; pre-body refusals use the same envelope with codes such as `policy_disabled`, `not_allowed`, `not_approved`, `budget_exhausted` and `cancelled`.

⚙ **Every tool call takes the tree's gate unless its descriptor opts out.** `ToolPipeline.ToolGate` resolves one readers-writer `ToolGate` per tree, shared by every scope over it: `Shared` reads overlap, `Exclusive` edits and executions run alone, and an arriving writer is not starved by a stream of readers. `AgentToolDescriptor.TakesTreeGate` controls participation; the sub-agent wait tool sets it to false so it does not hold the gate while its children need it. A host that sets only the legacy `MutationGate` gets whole-call exclusion.

## Custom tools

`SetTools` / `SetQueryTools` and the tracking wrapper they get are documented in [tools.md](tools.md#adding-your-own-tools).

When mutations fail or a tool appears twice, read [references/pitfalls/wiring.md](../pitfalls/wiring.md).
