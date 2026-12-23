# Pipelines, object toolkit and telemetry

## The pipeline

`AgentPipeline` is an ordered chain of `IAgentPipelineStage`. `PublishAsync(AgentEvent)` sends one event through every stage; a stage calls `next` to pass a (possibly changed) event on or drops it, and a throwing stage is isolated (`StageFailed`) so the run continues.

```csharp
using System;
using Microsoft.Agents.AI;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;

var pipeline = new AgentPipeline()
    .Use(new TextPipeline(() => transcript))                 // streamed text/reasoning → transcript
    .Use(new ToolPipeline(() => transcript))                 // completed tool calls → transcript
    .Use((e, next, ct) => { Console.WriteLine(e); return next(e); }); // delegate stage

var agent = chatClient.AsAIAgent(providers).AsBuilder().UseAgentPipeline(pipeline).Build();
// or: agent.SetPipeline(pipeline)
```

`TextPipeline` coalesces fragments into `AgentTranscript` entries. `ToolPipeline` owns the pre-call gates (`Refuse`, `Confirm`, `MaxResultChars`, `ToolGate`, `MarshalTo`) and records completed calls. `DelegateAgentPipelineStage` wraps a lambda for a custom observer.

## Session forwarding and DI

When the tree is bound to a graph scope, register the session seams on `GraphServices` and they run automatically. Install `VeloxDev.Extensions.DependencyInjection` for `AddVeloxDev`:

```powershell
dotnet add package VeloxDev.Extensions.DependencyInjection
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Sessions;
using VeloxDev.Extensions.DependencyInjection;

services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<IAgentSessionAccessor, MySessionMetadata>();
    workflow.GraphServices.AddSingleton<IAgentSessionObserver, MySessionObserver>();
    workflow.GraphServices.AddSingleton<IAgentSessionInterceptor, MySessionInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentMessageStore, MySessionStore>();
    workflow.GraphServices.AddSingleton<IAgentAuditSink, MyAuditSink>();
    workflow.GraphServices.AddSingleton<IAgentToolInterceptor, MyToolInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentToolResultTransformer, MyResultTransformer>();
    workflow.GraphServices.AddSingleton<IAgentChatInterceptor, MyChatInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentModelSelector, MyModelSelector>();
    workflow.GraphServices.AddSingleton<IAgentPromptInterceptor, MyPromptInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentUserContextProvider, MyUserContext>();
    workflow.GraphServices.AddSingleton<AgentConfigViewModel, MyAgentConfig>();
    workflow.GraphServices.AddSingleton<IAgentConfigStore, MyConfigStore>();
});
```

Other graph-scope services the scope resolves: `IAgentToolProvider` (`VeloxDev.AI`), `IAgentArtifactSink` / `IWorkflowLoader` / `IWorkflowTreeValidator` / `IAgentContextProviderFactory` (`VeloxDev.AI.Workflow`), `ISkillSource` (`VeloxDev.AI.Skills`), `ISubAgentAgentFactory` (`VeloxDev.AI.SubAgents`), `IAgentFactory` / `IAgentSynchronizationContextProvider` / `IMcpServerProvider` (`VeloxDev.AI.Sessions`), `IAgentMediaTranscoder` / `IAgentSelectionHandler` / `IAgentConfirmationHandler` (`VeloxDev.AI`), and `IAgentPermissionJudge` (`VeloxDev.AI.Safety`).

Session message seams receive `AgentSessionContext` (session id, native `AgentSession`, tree, metadata, loaded history) and an `AgentSessionMessage` with a kind: `SystemContext`, `UserMessage`, `Reasoning`, `ToolCall`, `ToolResult`, `AssistantText`, `Media`, `Usage`, or `TurnStarted` / `TurnCompleted` / `TurnFaulted`. Observers cannot change a message; a session interceptor returning `null` drops it (a throwing session interceptor fails open). `IAgentToolInterceptor` is the full-fidelity tool seam: `BeforeAsync` gets / returns the `ToolInvocation` (arguments included), `AfterAsync` sees the result and outcome; a throwing tool interceptor fails the call. Store, audit and observer exceptions are swallowed. `IAgentChatInterceptor` intercepts chat requests/responses and streaming updates; `IAgentModelSelector.SelectModel` rewrites `ChatOptions.ModelId`; `IAgentPromptInterceptor.Transform` sees the built prompt; `IAgentSessionAccessor` contributes session metadata; `IAgentMessageStore.LoadAsync` supplies `AgentSessionContext.History`.

Attach chat interceptors and the model selector by wrapping the client:

```csharp
var agent = scope.CreateAgent(chatClient);
// Equivalent hand-built form; attach the pipeline too:
var agent2 = chatClient.SetAgentSession(scope)
    .AsAIAgent(scope.CreateContextProviders())
    .SetPipeline(scope.Pipeline);
```

`CreateAgent` resolves `IAgentFactory` when registered, otherwise builds through `AsAIAgent`, and attaches `scope.Pipeline` either way. A host that builds the agent itself must attach both the pipeline and `SetAgentSession`.

## The object toolkit

`AgentObjectToolkit` wraps any object as ten generic MAF tools: `GetComponentInfo`, `ListProperties`, `GetProperty`, `SetProperty`, `PatchProperties`, `ListCommands`, `ExecuteCommand`, `ListMethods`, `InvokeMethod`, `ResolveType`.

```csharp
using VeloxDev.AI;

var tools = myObject.AsAgentTools();       // IList<AITool>, ready for an agent
var toolkit = myObject.AsAgentToolkit();   // keep it to set MaxToolCalls or read Pipeline
```

⚙ The target type must be in the compiled agent context tree — annotated with `[AgentContext]`, carrying an `ICommand` property, or implementing a workflow component interface. Otherwise every tool answers that the type is not in the tree. `AsAgentTools` / `AsAgentToolkit` also take `AgentLanguages language = AgentLanguages.English` and `ISet<string>? rejectedProperties = null` (property names the patch tool must refuse). `MaxToolCalls` caps the global count; `Pipeline` is where a host adds a stage; `ToolCalled` reports executed calls; `PermissionGate` (`AgentPermissionGate`) and `SetConfirmationHandler(Func<string, string, Task<bool>>?)` govern permissions and `Ask` decisions.

## Markdown rendering

`AgentTranscript.ToMarkdown(AgentMarkdownOptions?)` renders the conversation. `AgentMarkdownOptions` controls `ReasoningFence` (default `thinking`) and `ReasoningHeading`, opt-in `ChatFences` (AvalonMarkdown `chat` panels for reasoning and tool results), and `ToolDetailLimit` (default 4000 characters per tool payload; `0` carries all). Every member has a shipped default, so `ToMarkdown()` is the stock shape.

## Telemetry

```csharp
using Microsoft.Agents.AI;
using VeloxDev.AI;

var agent = chatClient.AsAIAgent(providers)
    .AsBuilder()
    .UseAgentTelemetry("MyAgent")   // sourceName; enableSensitiveData defaults to false
    .Build();
```

`AgentTelemetryExtensions.UseAgentTelemetry` / `SetAgentTelemetry` turn on the Agent Framework's OpenTelemetry instrumentation. The host still owns the `TracerProvider` / `MeterProvider`, the exporters and flushing; register the source name there. Instrument the agent **or** the chat client, not both, or every span is duplicated. `enableSensitiveData` records prompts, responses, tool arguments and results in spans; it defaults to `false`.
