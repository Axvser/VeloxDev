---
name: veloxdev-drive-workflow-with-ai
description: Give an LLM control of a VeloxDev workflow graph — wire a WorkflowAgentScope onto a tree, hand the tools to an IChatClient through its context providers, set the host's policy gates and call budgets, document components for the model with [AgentContext] or a *.agentcontext.xml resource, load switchable host skills (Agent-Skills folders on disk or custom sources), connect external MCP servers, and dispatch background sub-agents — including using the MCP or skill subsystem on its own, without the workflow layer. Use when connecting an LLM or agent to a workflow graph, or when adding MCP servers, agent skills or sub-agents.
---

## Responsibility

Turn a workflow `Tree` into a **tool surface** an LLM can operate: list and inspect nodes, create and delete them, connect slots, patch properties, run a compiled chain or reverse-compute one node's result — through the *same* undoable commands the GUI uses.

Package: **`VeloxDev.Extensions.Agent`**. It depends on `VeloxDev.Extensions.Execution` (checkpoint / `FileCheckpointStore`, `IdempotencyLedger`, compiled-graph serialization) and `VeloxDev.Core`. `VeloxDev.Extensions.DependencyInjection` is optional for graph-scope seams.

```powershell
dotnet add package VeloxDev.Extensions.Agent
dotnet add package VeloxDev.Extensions.DependencyInjection   # optional, for graph-scope DI seams
```

## Namespaces

Types named in this skill come from these namespaces:

```csharp
using VeloxDev.AI;                          // [AgentContext], [AgentPermission], [AgentCommandParameter], [SlotSelectors], AgentLanguages,
                                            // media types, AgentMessage, AgentObjectToolkit, AgentToolException, AgentToolError, AgentToolErrorCodes,
                                            // AgentToolCallEventArgs, AgentToolOutcome, AgentContextReader, AgentPropertyPatcher, AgentSelectionEventArgs,
                                            // AgentConfirmationEventArgs, AgentConfirmationResult, IAgentSelectionHandler, IAgentConfirmationHandler
using VeloxDev.AI.Workflow;                 // AsAgentScope, WorkflowAgentScope, WorkflowAgentContextProvider, IWorkflowLoader,
                                            // IAgentArtifactSink, AgentContextCollector, SelectForAgent/DeselectForAgent/ClearAgentSelection
using VeloxDev.AI.Workflow.Functions;       // WorkflowAgentToolkit, WorkflowToolCategory, WorkflowPropertyPatchPolicy
using VeloxDev.AI.Sessions;                 // CreateAgent, SetAgentSession, IAgentFactory, AgentSessionContext, AgentSessionMessage,
                                            // AgentMessageKind, AgentChatRequest, AgentToolResult, session seam interfaces
using VeloxDev.AI.Safety;                   // AgentPermissions, AgentPermissionRule, PermissionDecision, ToolInvocation,
                                            // AgentPermissionPolicy, AgentPermissionGate, IAgentPermissionJudge
using VeloxDev.AI.Configuration;            // AgentConfigViewModel, IAgentConfigStore, FileAgentConfigStore
using VeloxDev.AI.Tools;                    // AgentToolDescriptor, AgentToolSourceKind, AgentToolBudgetBucket,
                                            // AgentToolRegistrationException, AgentToolNameEncoding
using VeloxDev.AI.Skills;                   // SkillScope, ISkillSource, SkillSourceKind, SkillStatusViewModel, SkillsViewModel
using VeloxDev.AI.MCP;                      // McpScope, McpServerConfiguration, McpServerRunMode, McpConfigurationFile, McpStatusViewModel
using VeloxDev.AI.SubAgents;                // SubAgentScope, SubAgentStatusViewModel, SubAgentSummary
using VeloxDev.AI.Pipelines;                // AgentPipeline, TextPipeline, ToolPipeline, AgentTranscript, AgentMarkdownOptions,
                                            // AgentEvent and event types, UseAgentPipeline, SetPipeline
using VeloxDev.AI.Dashboard;                // AgentDashboardViewModel and member view models
using VeloxDev.Core.WorkflowSystem.CompilerEx; // IIdempotentTaskContext, IdempotencyLedger, IExecutionCheckpointStore,
                                            // ILogWriter, TextWriterLogWriter, RuntimeContext, IRuntimeContext, IRuntimeServices
using VeloxDev.Serialization;               // FileCheckpointStore (Execution package), [Archivable], ViewModelSerializer
using VeloxDev.WorkflowSystem;              // ITreeComponent, INodeComponent, ISlotComponent, WorkflowBuilder, ActionPair,
                                            // WorkflowLayoutOptions, IWorkflowLayoutSolver, IWorkflowLayoutHost, WorkflowRunContext
using VeloxDev.Extensions.DependencyInjection; // AddVeloxDev, workflow.GraphServices
using Microsoft.Extensions.AI;              // IChatClient, ChatOptions, ChatMessage, AITool, AIFunction, AIFunctionFactory, AIContextProvider
using Microsoft.Agents.AI;                  // AIAgent, AgentSession, AgentResponse, ChatClientAgentOptions, AsAIAgent, AsBuilder,
                                            // TodoProviderOptions, AgentModeProviderOptions
```

## The wiring

```csharp
using System.Threading;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

// tree: ITreeComponent; chatClient: IChatClient.
var mcp = new McpScope();
await using var scope = tree.AsAgentScope()           // WorkflowAgentScope
    .SetAutoDiscovery()                               // collect compiled customer types for ProvideCustomerContext
    .SetSynchronizationContext(SynchronizationContext.Current)
    .SetSkills("skills")                              // switchable host skills from a disk root
    .SetMcps(mcp);                                    // MCP servers join the shared tool set
scope.Config.PromptLanguage = AgentLanguages.English;
scope.Config.OutputLanguage = AgentLanguages.Chinese;
scope.Config.AllowNodeExecution = true;

var agent = scope.CreateAgent(chatClient, new ChatClientAgentOptions
{
    ChatOptions = new ChatOptions { Instructions = scope.ProvideProgressiveContextPrompt() },
    AIContextProviders = scope.CreateContextProviders(),
});

AgentSession session = await agent.CreateSessionAsync();
AgentResponse response = await agent.RunAsync("Describe this graph.", session);
```

⚙ **Build the agent through `scope.CreateAgent(chatClient, options)`.** It resolves a graph-scope `IAgentFactory` when registered, wraps the chat client for interceptors, model selectors and the per-model-request tool refresh, and attaches `scope.Pipeline`. A hand-built agent must install both `SetAgentSession(scope)` and `scope.Pipeline`.

⚙ **The scope owns its subsystems, not the tree.** `WorkflowAgentScope` is `IAsyncDisposable`: `await using var scope = tree.AsAgentScope()...` cancels and awaits running sub-agents, then tears down every MCP connection (a locally launched server process ends). Disposal is safe to call more than once; it never disposes the workflow tree or its canvas, which the host closes after the scope. `SubAgentScope` and `McpScope` are `IAsyncDisposable` on their own and follow the same rule for what they own.

⚙ **MAF types come from two packages, both transitive through `VeloxDev.Extensions.Agent`.** `IChatClient`, `ChatOptions` and the content types are in `Microsoft.Extensions.AI`; `ChatClientAgentOptions`, `AIAgent` and the `chatClient.AsAIAgent(...)` extension are in `Microsoft.Agents.AI`.

⚙ **Tool calls marshal onto the tree's host context automatically.** Building the tree captures its install `SynchronizationContext`; `WorkflowAgentScope` also captures `SynchronizationContext.Current` at construction. Without `SetSynchronizationContext`, resolution is a graph-scope `IAgentSynchronizationContextProvider`, then the tree helper's captured context, then the scope's construction context; `SetSynchronizationContext` overrides that resolution and `SetSynchronizationContext(null)` disables marshalling. Create the tree and scope on the UI thread, or pass the context explicitly when they are built elsewhere. The whole call stays on that context, including work after an `await`; a custom `AIFunction` registered with `SetTools` / `SetQueryTools` gets the same wrapper. See [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md).

⚙ **The prompt is built on the agent invocation thread, not on that context.** Anything read there must be thread-safe; the snapshot rules are in [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md).

⚙ **The workflow provider is the single source of tools and re-renders on each invocation.** In a workflow scope, `WorkflowAgentContextProvider` contributes every tool from one registry — built-in, custom, skill, sub-agent and MCP — on each invocation; with `CreateAgent` / `SetAgentSession`, `RefreshRunContext` also rebuilds the scope-owned tools before every model request. The attached subsystem providers contribute only prompt text and session state. A skill switched off, a tool registered late, or a server loaded mid-session reaches the model on the next turn without rebuilding the agent. Standalone `SkillScope` / `McpScope` providers still contribute their own tools.

⚙ **Pass tools through the provider, not `ChatOptions.Tools`.** MAF unions that list with the providers' contribution and does not deduplicate by name, so a tool offered through both channels is sent to the model twice.

⚙ **`ProvideTools()` is a one-shot snapshot** for hosts that build the agent by hand; it does not pick up later registrations. `CreateToolkit()` returns one instance per scope, so the call counters and state tracker stay consistent.

⚙ **`SetAutoDiscovery(AgentLanguages? language = null)` registers compiled customer types for context rendering.** It lists the compiled agent context tree's `Customer/` directories — components (filed by the four component interfaces), enums, interfaces and data types — and records what the generator admitted. There is no assembly scan behind it: a type nothing annotated, no component interface reaches and no member references is not in the tree. `SetEnums` / `SetInterfaces` / `SetComponents` / `SetData` (each takes a `Type[]` and an optional `AgentLanguages?`) register types directly; a type without a generated context entry renders nothing. `ProvideCustomerContext()` and `ProvideCustomerDataContext()` render those registrations; `ProvideAllContexts()` emits architecture rules plus framework and customer context. `ProvideProgressiveContextPrompt()` emits architecture rules only. `ListCreatableTypes`, `CreateNode`, `GetComponentContext` and `GetTypeSchema` resolve against the compiled tree (framework and customer roots) independently of `SetAutoDiscovery`.

⚙ **Descriptions come from `[AgentContext]` or a `*.agentcontext.xml` resource; the model sees the same tree either way.** The XML is a compile-time input, not a runtime file. `GetComponentContext` and the prompt renderers read the compiled entries regardless of which form wrote them. See [references/practices/agent-context.md](references/practices/agent-context.md).

⚙ **Customer context and framework context take their language differently.** `ProvideCustomerContext()` and `ProvideCustomerDataContext()` take no argument — they render each registered type in the language it was registered under. `ProvideFrameworkContext(language)` and `ProvideFrameworkDataContext(language)` take one (both default to English).

## Policy and gates

The permission bit table, rule syntax and `ToolInvocation` shape are in [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md). Two consequences decide the host's wiring: the policy is read per call, so a mid-session change applies to the next call, and node execution is off until `Config.AllowNodeExecution = true`.

## What the model gets

**The built-in tools** are the `WorkflowToolCategory` groups documented in [references/practices/tools.md](references/practices/tools.md), plus `ResetToolCallLimit`, `GetPermissions`, `SaveArtifact` when an artifact sink is configured, and the handler-gated interaction and permission-management tools.

- **Query** (read-only) — `GetWorkflowSummary`, `GetWorkflowState`, `GetFullTopology`, `ListNodes`, `GetAgentSelection`, `GetNodeDetail`, `ReadComponentProperty`, `FindNodes`, `ResolveSlotId`, `ListSlotProperties`, `GetTypeSchema`, `GetComponentContext`, `ValidateWorkflow`, `CompileWorkflow`, `CompileNodeResult`, `InspectPlan`, `InspectEngineGraph`, …
- **Mutation** — `CreateNode`, `DeleteNode`, `DeleteNodes`, `ForkNodes`, `MoveNode` / `MoveNodes`, `ConnectSlots` / `ConnectByProperty`, `DisconnectSlots`, `SetSlotChannel`, `PatchNodeProperties`, `SetEnumSlotCollection`, `Undo` / `Redo`, …
- **Execution** — node-level (`ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode`), chain-level (`RunCompiledWorkflow`, plus the handle form `StartCompiledWorkflow` / `ContinueCompiledWorkflow` with `GetCompiledRunStatus` / `PauseCompiledRun` / `ResumeCompiledRun` / `StopCompiledRun`) and result-level (`GetNodeResult`).
- **Layout** — `ArrangeLayout` (one undoable action), a thin call into Core's default `Tree.Arrange` using the `IWorkflowLayoutSolver` registered on the tree's helper.
- **Interaction** — `RequestSelection`, `RequestConfirmation`, registered only when the matching handler is wired; `GetPermissions` is always registered, and `RestrictPermissions` / `RestorePermissions` appear with a confirmation handler.
- **Budget** — `ResetToolCallLimit`, always registered.

⚙ **Indices are unstable; ids are not.** Creating or deleting shifts node indices, and a selector change rebuilds a slot enumerator's slots. The built-in prompt states this architecture rule; prefer `GetFullTopology`, `ResolveSlotId` and `ConnectByProperty` across mutations.

⚙ **Some mutations are runtime state, not history entries**: `MoveNode` / `SetNodePosition` / `ResizeNode` (programmatic geometry writes), `PatchNodeProperties` / `PatchComponentById` (direct property writes) and a pure `SetSlotChannel` / `SetEnumSlotChannel` (a channel change that disallows existing links is one atomic undoable step with those link removals). Everything structural — create, delete, connect, disconnect, `SetEnumSlotCollection` — is undoable; GUI drags commit one step per gesture.

⚙ **A mutation on a component that is not in a tree is a silent no-op on the command path; the patch path (`PatchNodeProperties` / `PatchComponentById`, `AgentPropertyPatcher`) rejects with `not_mounted` instead.** A node must be in a tree before a tool can reach it.

## Where to read next

| You are about to… | Read |
|---|---|
| Understand the provider composition, thread hand-off and prompt build | [references/practices/wiring-and-policy.md](references/practices/wiring-and-policy.md) |
| Document a type or member for the model — with `[AgentContext]` or a `*.agentcontext.xml` resource | [references/practices/agent-context.md](references/practices/agent-context.md) |
| Look up a built-in tool, its category and its result shape | [references/practices/tools.md](references/practices/tools.md) |
| Add switchable host skills | [references/practices/skills.md](references/practices/skills.md) |
| Connect, reconfigure or gate MCP servers | [references/practices/mcp.md](references/practices/mcp.md) |
| Dispatch background sub-agents | [references/practices/subagents.md](references/practices/subagents.md) |
| Attach the framework-native todo / agent-mode / compaction providers | [references/practices/providers.md](references/practices/providers.md) |
| Expose a custom auto-layout solution to the Agent | [references/practices/layout-agent.md](references/practices/layout-agent.md) |
| Send text with images, audio, video or documents in a user turn | [references/practices/media.md](references/practices/media.md) |
| Build the scope dashboard or stream an answer into a transcript | [references/practices/dashboard-and-streaming.md](references/practices/dashboard-and-streaming.md) |
| Add a pipeline stage, wrap a plain object as tools, or turn on telemetry | [references/practices/pipelines-and-toolkit.md](references/practices/pipelines-and-toolkit.md) |

## Pitfalls

Read the symptom first, then the pitfall file.

| Symptom | Read |
|---|---|
| Mutations fail, arrive on a background thread, or a tool appears twice | [references/pitfalls/wiring.md](references/pitfalls/wiring.md) |
| A tool is refused and the reason is unclear | [references/pitfalls/permissions-and-budget.md](references/pitfalls/permissions-and-budget.md) |
| An MCP server's tools are empty, fail, duplicate, or install software unexpectedly | [references/pitfalls/mcp.md](references/pitfalls/mcp.md) |
| A skill or sub-agent does not load, does not appear, or cannot reach a capability | [references/pitfalls/skills-and-subagents.md](references/pitfalls/skills-and-subagents.md) |

## Checking your wiring

⚙ **Ask the agent to orient itself** — `GetWorkflowSummary`, then `GetFullTopology`. If those error, or `treeId`/counts do not match the host's tree, the scope is not bound; if they work but mutations do not, check `SetSynchronizationContext`, `Config.Permissions` / `Config.PermissionRules`, or a refused call.

⚙ **Try a mutation the agent should be allowed to make and one it should not.** With node execution off, asking it to run a chain comes back `disabled by host policy` — that reply confirms the gates are wired.

⚙ **Watch the undo stack.** Every structural tool call the agent makes appears as one entry, unless it is one of the runtime-state writes listed above. A missing entry means the agent reached a code path you added rather than the library's commands.

⚙ In a source checkout, `Examples/Workflow/Common/Lib/ViewModels/Workflow/Helper/AgentHelper.cs` is a complete working host: scope setup, MCP configuration, sub-agent dispatch, permission wiring and the tool-call callback.

⚙ In a source checkout, `ProvideProgressiveContextPrompt()` emits only the workflow architecture rules (`AppendArchitectureRules`). Dynamic instructions — the current selection, output language, host custom-tool prompt and authorized permissions — are contributed per invocation by the workflow provider; host skills, MCP server inventory and sub-agent roster are contributed by their own providers. Use those sources to see what the model has already been told before adding host-specific guidance.
