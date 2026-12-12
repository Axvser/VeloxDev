# Pipelines, object toolkit and telemetry

## The pipeline

`AgentPipeline` is an ordered chain of `IAgentPipelineStage`. `PublishAsync(AgentEvent)` sends one event through every stage; a stage calls `next` to pass a (possibly changed) event on or drops it, and a throwing stage is isolated (`StageFailed`) so the run continues.

```csharp
using VeloxDev.AI.Pipelines;

var pipeline = new AgentPipeline()
    .Use(new TextPipeline(() => transcript))                 // streamed text/reasoning → transcript
    .Use(new ToolPipeline(() => transcript))                 // completed tool calls → transcript
    .Use((e, next, ct) => { Log(e); return next(e); });      // delegate stage

var agent = chatClient.AsAIAgent(providers).AsBuilder().UseAgentPipeline(pipeline).Build();
// or: agent.WithPipeline(pipeline)
```

`TextPipeline` coalesces fragments into `AgentTranscript` entries. `ToolPipeline` owns the pre-call gates (`Refuse`, `Confirm`, `MaxResultChars`, `ToolGate`, `MarshalTo`) and records completed calls. `DelegateAgentPipelineStage` wraps a lambda for a custom observer.

## Session forwarding and DI

When the tree is bound to a graph scope, register the session seams on `GraphServices` and they run automatically:

```csharp
services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<IAgentSessionObserver, MySessionObserver>();
    workflow.GraphServices.AddSingleton<IAgentSessionInterceptor, MySessionInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentToolInterceptor, MyToolInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentToolResultTransformer, MyResultTransformer>();
    workflow.GraphServices.AddSingleton<IAgentMessageStore, MySessionStore>();
    workflow.GraphServices.AddSingleton<IAgentAuditSink, MyAuditSink>();
});
```

Every callback receives `AgentSessionContext` (session id, native `AgentSession`, tree, metadata, loaded history) and `AgentSessionMessage` with a kind: `SystemContext`, `UserMessage`, `Reasoning`, `ToolCall`, `ToolResult`, `AssistantText`, `Media`, `Usage`, or a turn boundary. Observers cannot change a message; an interceptor returning `null` drops it. `IAgentToolInterceptor` is the full-fidelity tool seam: `BeforeAsync` gets / returns the `ToolInvocation` (arguments included), `AfterAsync` sees the result and outcome. Store and audit exceptions are swallowed; observers are best-effort.

Attach chat interceptors and the model selector by wrapping the client:

```csharp
var agent = scope.CreateAgent(chatClient);                    // or:
var agent = chatClient.WithAgentSession(scope).AsAIAgent(scope.CreateContextProviders());
```

`CreateAgent` resolves `IAgentFactory` when registered, otherwise builds through `AsAIAgent`, and attaches `scope.Pipeline` either way. A host that builds the agent itself must attach both the pipeline and `WithAgentSession`.

## The object toolkit

`AgentObjectToolkit` wraps any object as ten generic MAF tools: `GetComponentInfo`, `ListProperties`, `GetProperty`, `SetProperty`, `PatchProperties`, `ListCommands`, `ExecuteCommand`, `ListMethods`, `InvokeMethod`, `ResolveType`.

```csharp
using VeloxDev.AI;

var tools = myObject.AsAgentTools();       // IList<AITool>, ready for an agent
var toolkit = myObject.AsAgentToolkit();   // keep it to set MaxToolCalls or read Pipeline
```

⚙ The target type must be in the compiled agent context tree — annotated with `[AgentContext]`, carrying an `ICommand` property, or implementing a workflow component interface. Otherwise every tool answers that the type is not in the tree. `MaxToolCalls` caps the global count; `Pipeline` is where a host adds a stage.

## Markdown rendering

`AgentTranscript.ToMarkdown(AgentMarkdownOptions?)` renders the conversation. `AgentMarkdownOptions` controls `ReasoningFence` (default `thinking`) and `ReasoningHeading`, opt-in `ChatFences` (AvalonMarkdown `chat` panels for reasoning and tool results), and `ToolDetailLimit` (default 4000 characters per tool payload; `0` carries all). Every member has a shipped default, so `ToMarkdown()` is the stock shape.

## Telemetry

```csharp
using VeloxDev.AI;

var agent = chatClient.AsAIAgent(providers)
    .AsBuilder()
    .UseAgentTelemetry("MyAgent")   // sourceName; enableSensitiveData defaults to false
    .Build();
```

`AgentTelemetryExtensions.UseAgentTelemetry` / `WithAgentTelemetry` turn on the Agent Framework's OpenTelemetry instrumentation. The host still owns the `TracerProvider` / `MeterProvider`, the exporters and flushing; register the source name there. Instrument the agent **or** the chat client, not both, or every span is duplicated. Keep `enableSensitiveData` off outside development.
