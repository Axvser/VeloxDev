# Dashboard and streaming

Two host-facing views over a run: the panel that shows what the agent can do, and the transcript that shows what it did.

## The scope dashboard

```csharp
using VeloxDev.AI.Dashboard;

var panel = AgentDashboardViewModel.Create(scope);   // build on the UI thread
// bind: SystemTools, SkillTools, McpServers, Skills, SubAgents, SummaryText
panel.Dispose();                                     // detach when the view goes away
```

`AgentDashboardViewModel` is an `IDisposable` view model over one `WorkflowAgentScope`. It captures the `SynchronizationContext` it is constructed on and marshals every scope-driven update onto it; with no context it runs synchronously, which makes it testable without a dispatcher. Rows are `ToolMemberViewModel`, `McpServerMemberViewModel`, `SkillMemberViewModel` and `SubAgentStatusViewModel`. `SystemTools` includes switched-off tools so they can be switched back on. `Rebuild()` forces a pass; `WorkflowAgentScope.Changed` events are coalesced into one posted rebuild. Tool, skill and MCP rows write `IsEnabled` through to the owning scope (`WorkflowAgentScope.Config.SetToolEnabled`, `SkillScope.SetEnabled`, `McpScope.SetServerEnabled` / `SetToolEnabled`), so a switch reaches the next model request.

## The transcript and the streaming pipeline

`AgentTranscript` is the bindable conversation; `AgentTranscriptEntry` is one row with an `AgentTranscriptRole` (`User` / `Assistant` / `Reasoning` / `ToolCall` / `Error`). Answer and reasoning entries grow in place while streaming.

On a workflow scope, attach one transcript and let the scope's own pipeline fill it:

```csharp
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;

var transcript = new AgentTranscript();
scope.SetTranscript(transcript);          // one scope per conversation; the scope's pipeline writes it
// scope.Transcript is the attached transcript; CreateAgent installs scope.Pipeline.
```

A host that builds its own agent outside a scope wires the same stages through an `AgentPipeline`:

```csharp
using System.Threading;
using Microsoft.Agents.AI;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;

var transcript = new AgentTranscript();
var pipeline = new AgentPipeline()
    .Use(new TextPipeline(() => transcript, () => SynchronizationContext.Current))
    .Use(new ToolPipeline(() => transcript, () => SynchronizationContext.Current));

var agent = chatClient.AsAIAgent(providers).AsBuilder().UseAgentPipeline(pipeline).Build();
var response = await agent.RunAsync(prompt, session);
```

⚙ **Streaming is consumed by the agent, not by the host's own loop.** Call `agent.RunStreamingAsync(prompt, session)` (or `RunStreamingWithMediaAsync(...)` from [media.md](media.md)) as usual; the pipeline middleware observes each `AgentResponseUpdate` and publishes the fragments. A host that does not attach `TextPipeline` still gets the raw updates from its own enumeration.

⚙ **The events are the vocabulary.** `AgentPipelineAgent` publishes `AgentTurnStarted` (prompt and attachments), `AgentTextDelta`, `AgentReasoningDelta`, `AgentUsageReported`, `AgentMediaReceived`, `AgentTurnCompleted` and `AgentTurnFaulted` (`Cancelled` separates a user cancel from a failure); tool wrappers publish `AgentToolCallStarted` and `AgentToolCallCompleted`. A custom `IAgentPipelineStage` sees each event and calls `next` to pass it on, or drops it. `AgentPipeline.StageFailed` reports a throwing stage and the run continues.

⚙ **A fragment continues only a same-role open entry.** A tool call, reasoning block or new user message closes the answer, and the next text fragment starts a new entry. `TextPipeline` coalesces fragments (about 1 KiB) before writing, so an entry is not copied once per token; `CloseOpen` runs at each turn boundary.

⚙ **Render with `ToMarkdown(AgentMarkdownOptions?)` or `ToPlainTextLines()`.** `ToJson()` / `Restore(json)` persist the display transcript only — the model's side lives in its agent session. `AgentTranscript` is not thread-safe by design: one stage feeds it on the thread that stage is marshalled to. The markdown options are in [pipelines-and-toolkit.md](pipelines-and-toolkit.md#markdown-rendering).
