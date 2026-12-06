---
name: veloxdev-drive-workflow-with-ai
description: Give an LLM control of a VeloxDev workflow graph — wire a WorkflowAgentScope onto a tree, hand the tools to an IChatClient through its context providers, set the host's policy gates and call budgets, document components for the model with [AgentContext] or a *.agentcontext.xml resource, load switchable skills (embedded documents or Agent-Skills folders on disk), connect external MCP servers, and dispatch background sub-agents — including using the MCP or skill subsystem on its own, without the workflow layer. Use when connecting an LLM or agent to a workflow graph, or when adding MCP servers, agent skills or sub-agents.
---

## Responsibility

Turn a workflow `Tree` into a **tool surface** an LLM can operate: list and inspect nodes, create and delete them, connect slots, patch properties, run a compiled chain or reverse-compute one node's result — through the *same* undoable commands the GUI uses.

Package: **`VeloxDev.Extensions.Agent`**. It depends on `VeloxDev.Extensions.Execution` (checkpoint / `FileCheckpointStore`, `IdempotencyLedger`, compiled-graph serialization) and `VeloxDev.Core`.

```powershell
dotnet add package VeloxDev.Extensions.Agent
```

⚙ Namespaces: `VeloxDev.AI.Workflow` (`AsAgentScope`, `WorkflowAgentScope`), `VeloxDev.AI` (`AgentLanguages`, `[AgentContext]`).

## The wiring

```csharp
var scope = tree.AsAgentScope()                       // tree : ITreeComponent
    .WithPromptLanguage(AgentLanguages.English)
    .WithOutputLanguage(AgentLanguages.Chinese)
    .WithAutoDiscovery()                              // register the concrete node/slot types
    .WithSynchronizationContext(SynchronizationContext.Current)
    .WithAllowNodeExecution(true)
    .WithSkills("skills")                             // switchable skills: embedded + a disk root
    .WithMcps(mcp);                                   // MCP servers join the tool set per turn

var agent = chatClient.AsAIAgent(new ChatClientAgentOptions
{
    ChatOptions = new ChatOptions { Instructions = scope.ProvideProgressiveContextPrompt() },
    AIContextProviders = scope.CreateContextProviders(),
});

var response = await agent.RunAsync(message, session);
```

⚙ **`WithSynchronizationContext` is part of the contract.** Workflow components are UI-bound and every tool call is marshalled through it. Call it while on the UI thread; without it, tool calls touch the graph from a thread pool thread. The whole call stays on that context — including work after an `await` — and a custom `AIFunction` gets the same wrapper, while any other `AITool` passes through untouched. See [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md).

⚙ **The prompt is built on the agent invocation thread, not on that context.** Anything read there must be thread-safe; the snapshot rules are in [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md).

⚙ **The context provider is the single source of tools, and it re-renders per turn.** The scope's own provider (`WorkflowAgentContextProvider`, from `CreateContextProvider()`) contributes the current tool set — the built-in and custom tools only — on each invocation; the attached subsystems' providers contribute theirs beside it; a connected MCP server's tools come from the MCP provider. A skill switched off, a tool registered late, or a server loaded mid-session reaches the model on the next turn without rebuilding the agent.

⚙ **Pass tools through the provider, not `ChatOptions.Tools`.** MAF unions that list with the providers' contribution and does not deduplicate by name, so a tool offered through both channels is sent to the model twice.

⚙ **`ProvideTools()` is a one-shot snapshot** for hosts that build the agent by hand; it does not pick up later registrations. `CreateToolkit()` returns one instance per scope, so the call counters and the snapshot history behind `GetChangesSinceSnapshot` stay consistent.

⚙ **`WithAutoDiscovery(AgentLanguages? language = null)` is how the model learns your node types.** It lists the compiled agent context tree's `Customer/` directories — components (filed by the four component interfaces), enums, interfaces and data types — and registers what the generator admitted for prompt rendering. There is no assembly scan behind it: a type nothing annotated, no component interface reaches and no member references is not in the tree. `ListCreatableTypes` and `CreateNode` resolve against that same compiled tree (framework and customer roots), independently of whether `WithAutoDiscovery` ran; `WithEnums` / `WithInterfaces` / `WithComponents` / `WithData` (each takes a `Type[]` and an optional `AgentLanguages?`) add its context block to the prompt.

⚙ **Descriptions come from `[AgentContext]` or a `*.agentcontext.xml` resource; the model sees the same tree either way.** The XML is a compile-time input, not a runtime file. `GetComponentContext` and the prompt renderers read the compiled entries regardless of which form wrote them. See [references/practices/agent-context.md](references/practices/agent-context.md).

⚙ **Customer context and framework context take their language differently.** `ProvideCustomerContext()` and `ProvideCustomerDataContext()` take no argument — they render each registered type in the language it was registered under. `ProvideFrameworkContext(language)` and `ProvideFrameworkDataContext(language)` take one.

## Policy — off by default

| Gate | Default | Effect |
|---|---|---|
| `WithAllowNodeExecution(bool)` | **off** | The tools that start or drive node code (`ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode`, `RunCompiledWorkflow`, `GetNodeResult`, `StartCompiledWorkflow`, `ContinueCompiledWorkflow`) are registered either way and re-check this gate at call time, returning `disabled by host policy` until it is on. The handle operations (`GetCompiledRunStatus`, `PauseCompiledRun`, `ResumeCompiledRun`, `StopCompiledRun`) are **not** gated. |
| `WithAllowedGenericCommands(params string[])` | **empty** | Allowlists `ExecuteCommandOnNode` / `ExecuteCommandById` to the listed command names; both are registered either way and refuse a command that is not allowlisted. |
| `WithSelectionHandler` / `WithConfirmationHandler` | **null** | registers `RequestSelection` / `RequestConfirmation`; a confirmation handler also backs every `Ask` decision and enables `EnterPlanMode` / `ExitPlanMode` |
| `WithPermissionMode(AgentPermissionMode)` | `Auto` | `Plan` read-only · `Manual` every non-read asks · `AutoEdit` edits run; execution and curation ask · `Auto` only curation asks · `Bypass` nothing asks |
| `WithPermissionRule(decision, patterns…)` | none | the fine layer beneath the mode; `Deny` holds in every mode, `Bypass` included |
| `WithoutPermissionRules()` | — | removes every rule; the mode is untouched |
| `WithPermissionJudge(Func<ToolInvocation, PermissionDecision>)` | none | decides what `Auto` would otherwise settle; a judge that throws denies |
| `WithModePrompt(mode, text)` | none | appends host rules after the shipped Shared and mode text |
| `WithAutoMarkDirty(bool)` | — | retained for source compatibility; the parameter is ignored (dirty marking is unconditional) |
| `WithMaxToolCalls` / `WithMaxReadToolCalls` / `WithMaxWriteToolCalls` | unlimited | pre-flight caps; exceeding one returns an error object rather than throwing |
| `WithMaxTokens` | unlimited | cap on provider-reported tokens; tool calls are refused at the cap, and it is still enforced in `Bypass` |
| `WithMaxToolResultChars` | 64 KiB | cap on one tool result's text; a longer result becomes a truncation envelope; `0` disables |
| `WithWorkflowDirectory` | none | registers `SaveWorkflowToFile` / `LoadWorkflowFromFile` under an existing directory; paths are relative and sandboxed |
| `WithWorkflowFileMaxBytes` | 64 MiB | cap on a file `LoadWorkflowFromFile` will read; `0` removes it |

The mode is the coarse layer and `WithPermissionRule` the fine one beneath it; `Deny` holds in every mode. Only MCP tools carry a source (`mcp:<server>`, `mcp:management`), so a `source:` rule reaches them and not skill or sub-agent tools. `SetPermissionMode` is the runtime switch, and the policy is read per call. The full mode matrix, rule syntax and `ToolInvocation` shape are in [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md).

⚙ **The handle operations sit outside the execution gate.** They act on a handle an earlier `StartCompiledWorkflow` / `ContinueCompiledWorkflow` produced.

⚙ **The mode is enforced inside the call wrapper**, on the two hooks every slice shares, so it reaches MCP tools and the tools the skill subsystem contributes as well.

⚙ **A confirmation is how an `Ask` is answered.** With no handler registered, an unanswerable prompt denies.

⚙ **A spent budget is not a dead end.** The model always has `ResetToolCallLimit`, which puts the question to the user through the confirmation handler and reopens the tree's budget only on agreement; every refusal that names a limit points at it.

⚙ **`ClearHistory` drops the undo trail without touching the canvas.** The canvas is the state, the history is not.

## What the model gets

**The built-in tools** are every tool in the unconditional category groups, all documented in [references/practices/tools.md](references/practices/tools.md), plus `ResetToolCallLimit` and the handler-gated interaction and plan-mode tools.

- **Query** (read-only) — `GetWorkflowSummary`, `GetWorkflowState`, `GetFullTopology`, `ListNodes`, `GetNodeDetail`, `ReadComponentProperty`, `FindNodes`, `ResolveSlotId`, `ListSlotProperties`, `GetTypeSchema`, `GetComponentContext`, `ValidateWorkflow`, `CompileWorkflow`, `CompileNodeResult`, …
- **Mutation** — `CreateNode`, `DeleteNode`, `ConnectSlots` / `ConnectByProperty`, `DisconnectSlots`, `SetSlotChannel`, `PatchNodeProperties`, `SetEnumSlotCollection`, `Undo` / `Redo`, …
- **Execution** — node-level (`ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode`), chain-level (`RunCompiledWorkflow`, plus the handle form `StartCompiledWorkflow` / `ContinueCompiledWorkflow` with `GetCompiledRunStatus` / `PauseCompiledRun` / `ResumeCompiledRun` / `StopCompiledRun`) and result-level (`GetNodeResult`).
- **Layout** — `GetLayoutInfo`, `PreviewLayout` (read-only dry run) and `ArrangeLayout` (one undoable action). They run the `IWorkflowLayoutSolver` registered on the tree's helper; `nodeIndex` scopes the run to that node's reachable subgraph.
- **Interaction** — `RequestSelection`, `RequestConfirmation`, plus `EnterPlanMode` / `ExitPlanMode`, registered only when the matching handler is wired.
- **Budget** — `ResetToolCallLimit`, always offered.

⚙ **Indices are unstable; ids are not.** Creating or deleting shifts node indices, and a selector change rebuilds a slot enumerator's slots. The shipped prompt tells the model to prefer `GetFullTopology`, `ResolveSlotId` and `ConnectByProperty`. Custom prompts say the same.

⚙ **Some mutations are runtime state, not history entries**: `MoveNode` / `SetNodePosition` / `ResizeNode` (they mirror the GUI drag, which writes continuously), `PatchNodeProperties` / `PatchComponentById` (direct property writes) and `SetSlotChannel` / `SetEnumSlotChannel` (channel assignment). Everything structural — create, delete, connect, disconnect, `SetEnumSlotCollection` — is undoable.

⚙ **A mutation on a component that is not in a tree is a silent no-op on the command path; `PatchNodeProperties` is the exception and rejects.** A node must be in a tree before a tool can reach it.

## Where to read next

| You are about to… | Read |
|---|---|
| Understand the provider composition, thread hand-off and prompt build | [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md) |
| Document a type or member for the model — with `[AgentContext]` or a `*.agentcontext.xml` resource | [references/practices/agent-context.md](references/practices/agent-context.md) |
| Look up a built-in tool, its category and its result shape | [references/practices/tools.md](references/practices/tools.md) |
| Add switchable skills (embedded or disk) | [references/practices/skills.md](references/practices/skills.md) |
| Connect, reconfigure or gate MCP servers | [references/practices/mcp.md](references/practices/mcp.md) |
| Dispatch background sub-agents | [references/practices/subagents.md](references/practices/subagents.md) |
| Attach the framework-native todo / agent-mode / compaction providers | [references/practices/providers.md](references/practices/providers.md) |
| Expose a custom auto-layout solution to the Agent | [references/practices/layout-agent.md](references/practices/layout-agent.md) |

## Pitfalls

Read the symptom first, then the pitfall file.

| Symptom | Read |
|---|---|
| Mutations fail, or arrive on a background thread | [references/pitfalls/wiring.md](references/pitfalls/wiring.md) |
| A tool is refused and the reason is unclear | [references/pitfalls/permissions-and-budget.md](references/pitfalls/permissions-and-budget.md) |
| Every tool appears twice | [references/pitfalls/wiring.md](references/pitfalls/wiring.md) |
| An MCP server's tool set is empty | [references/pitfalls/mcp.md](references/pitfalls/mcp.md) |
| A skill or sub-agent does not appear | [references/pitfalls/skills-and-subagents.md](references/pitfalls/skills-and-subagents.md) |
| An MCP server fails, duplicates tools, or installs software unexpectedly | [references/pitfalls/mcp.md](references/pitfalls/mcp.md) |
| A skill does not load, or a sub-agent cannot reach a capability | [references/pitfalls/skills-and-subagents.md](references/pitfalls/skills-and-subagents.md) |

## Checking your wiring

⚙ **Ask the agent to orient itself** — `GetWorkflowSummary`, then `GetFullTopology`. If those error, or `treeId`/counts do not match the host's tree, the scope is not bound; if they work but mutations do not, check `WithSynchronizationContext`, the permission mode, or a refusal rule.

⚙ **Try a mutation the agent should be allowed to make and one it should not.** With node execution off, asking it to run a chain comes back `disabled by host policy` — that reply confirms the gates are wired.

⚙ **Watch the undo stack.** Every structural tool call the agent makes appears as one entry, unless it is one of the runtime-state writes listed above. A missing entry means the agent reached a code path you added rather than the library's commands.

⚙ In a source checkout, `Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` is a complete working host — scope setup, an MCP panel, a sub-agent panel (`SubAgentScope.ForClient(chatClient).WithSubAgentDepth(3)`), per-conversation tool assembly and the permission-mode wiring.

⚙ In a source checkout, the prompts that ship to the model are the English documents under `Src/Extensions/VeloxDev.Extensions.Agent/Resources/Workflow/en/` — `References/` and `Safety/` are injected by `ProvideProgressiveContextPrompt`; `Skills/` is either frozen into the skeleton or contributed per turn by the skill provider. Read them to know what the model has already been told before you add to it.
