# VeloxDev.Extensions.Agent

> **MAF (Microsoft.Extensions.AI) Workflow Agent + MCP support** — the optional companion to [VeloxDev.Core](https://www.nuget.org/packages/VeloxDev.Core) for building **AI-controllable visual workflow editors**. Works with WPF / Avalonia / WinUI / MAUI / WinForms / Blazor.

## What's inside

| Module | Description |
|---|---|
| **Workflow Agent** | `WorkflowAgentScope` + `WorkflowAgentToolkit`: 60+ function-calling tools that let an Agent add/remove nodes & links, patch properties, execute nodes, compile routing, inspect/preview/apply the tree's layout solution, lay out the canvas, and read a versioned compact graph state (`GetWorkflowState`) |
| **Compiler support** (via `VeloxDev.Extensions.Execution`) | `CompileWorkflow` / `CompileNodeResult` / `InspectPlan` / `InspectEngineGraph` / `GetCompileStatus` / `RunCompiledWorkflow` / `GetNodeResult` / `GetExecutionLog`; **holding and carrying on** a run (`StartCompiledWorkflow`, `PauseCompiledRun`, `ResumeCompiledRun`, `StopCompiledRun`, `GetCompiledRunStatus`, `ContinueCompiledWorkflow`) together with the checkpointing behind them (`CheckpointEx`, `FileCheckpointStore`) |
| **MCP** | `McpScope` (stdio local + remote Streamable HTTP), `McpAgentToolkit` (Agent-managed servers), global bindable status VM (`McpStatusViewModel`) — **usable on its own** via `McpScope.CreateContextProvider()` |
| **Skills** | `SkillScope` + `ISkillSource` (Agent-Skills folders on disk or host-supplied sources), per-skill enable/disable, bindable `SkillsViewModel` — **usable on its own** via `SkillScope.CreateContextProvider()` |
| **System prompt** | Minimal workflow architecture rules in `ProvideProgressiveContextPrompt()`; dynamic selection, output language and custom-tool instructions are rendered per turn by the context providers |

## Quick start: Workflow Agent

```csharp
var scope = tree.AsAgentScope()                       // tree: ITreeComponent
    .SetAutoDiscovery(assemblyName: "MyLib")         // auto-discover components/enums/interfaces
    .SetSynchronizationContext(SynchronizationContext.Current) // marshal tools to the UI thread
    .SetSkills("skills")                             // switchable host skills from a disk root
    .SetMcps(mcp);                                   // MCP servers join the tool set per turn
scope.Config.PromptLanguage = AgentLanguages.English;
scope.Config.OutputLanguage = AgentLanguages.Chinese;
scope.Config.AllowNodeExecution = true;              // explicitly allow node business code

// The static prompt carries only the workflow architecture rules. Everything that changes — the
// selection, output language, custom-tool instructions, skill list, tool set, connected MCP servers —
// is rendered per invocation by the context providers.
var agent = chatClient.AsAIAgent(new ChatClientAgentOptions
{
    ChatOptions = new ChatOptions { Instructions = scope.ProvideProgressiveContextPrompt() },
    AIContextProviders = scope.CreateContextProviders(),
});

// No run options: the tools arrive with the context, so a skill switched off or a server loaded
// mid-session takes effect on the next model request without rebuilding the agent.
var response = await agent.RunAsync(message, session);
```

⚙ **Do not also pass the tools through `ChatOptions.Tools`.** The framework unions that list with what
the providers contribute and does **not** deduplicate by name, so a tool offered through both channels
reaches the model twice. The provider is the single source of tools.

⚙ **Tool calls run on the tree's host context — including work after an await.** Creating the tree
captures its install `SynchronizationContext`, and `WorkflowAgentScope` also captures
`SynchronizationContext.Current` at construction; `SetSynchronizationContext` overrides that choice.
The prompt, by contrast, is rendered on the agent's own
thread: bind `Mcp.Status.Servers` / `Skills.Status.Skills` from your UI, and read their `Snapshot`
counterparts from anywhere else.

## Reading graph state cheaply

`GetWorkflowState` is the state surface to prefer when the model needs the whole graph. The first call
returns a compact, columnar snapshot keyed by runtime ID (`nodeCols` + `nodes`, `linkCols` + `links`).
Pass the returned `version` back as `sinceVersion` and the next call returns only
`addedNodes` / `removedNodes` / `modifiedNodes` and `addedLinks` / `removedLinks`. The version is
server-owned: a missing, stale or never-issued value returns a full snapshot with `reason`
(`initial` / `stale` / `unknown`) instead of a diff against a baseline the server never handed out.
When the client's context was compacted, it must omit `sinceVersion`; a version number proves what the
server issued, not what the client still holds.
Property values longer than `maxValueChars` (default 256) become `{length, hash, readWith}`, so a 12 KB
script costs a few bytes in the snapshot until the model reads it explicitly. `ReadComponentProperty`
fetches one such value in `maxChars` chunks by runtime ID and property name; pass `nextOffset` back as
`offset` and keep the first reply's `hash` as `expectedHash` so an edit between chunks answers
`status:"stale"` instead of silently mixing two versions. `GetNodeDetail` / `GetNodeDetailById` follow
the same cap, and `maxValueChars: 0` turns it off.

**Paging and skeleton views are not baselines.** `maxNodes` + `nodeOffset` page the node rows (links are
kept only when both of their endpoint slots are in the returned page, and the reply reports
`totalNodes` / `returnedNodes` / `nextNodeOffset` / `truncated` and `linksOmitted` / `linksTruncated`).
`skeleton: true` returns topology only — node rows are `[id, type]` and link rows are
`[id, sender, receiver]`, with no title, geometry, slots or properties. Both forms carry
`resumable: false` and no `version`: they do not become the baseline, and the next unpaged full reply
starts a fresh one. A model that has seen only part of the graph is never handed a delta against it.

## Multimodal input

Media is a `DataContent` (local bytes) or `UriContent` (remote URL) inside the **user** message. The library
adds the part the framework leaves to the caller: it sniffs the container, classifies the kind, corrects a
wrong media type, reads image dimensions, enforces per-kind limits, and can hand the payload to a host
transcoder before anything is sent.

| Kind | Containers recognised by content |
| --- | --- |
| **Image** | PNG, JPEG, WebP, GIF, BMP, TIFF, AVIF, HEIC, SVG |
| **Audio** | MP3, WAV, FLAC, Ogg, AAC, M4A |
| **Video** | MP4, WebM, Matroska, AVI, MPEG, QuickTime, FLV |
| **Document** | PDF, RTF, Office (OOXML), OpenDocument, EPUB (ZIP-based, classified by the declared type) |
| **Text** | plain, Markdown, HTML, CSV, JSON, XML |
| **Binary** | anything else; opt-in via `AllowedKinds` |

```csharp
var image = await AgentMedia.FromFileAsync("var/preview/agent/frame-001.000.png");
var audio = await AgentMedia.FromFileAsync("var/audio/note.mp3");
var pdf   = await AgentMedia.FromFileAsync("docs/spec.pdf");

var options = AgentMediaOptions.CreateVisionDefault();   // images: 1280×720
options.Transcoder = myHostTranscoder;                   // optional; see below

await foreach (var update in agent.RunStreamingWithMediaAsync(
    "Check the frame, the voice note and the spec.", new[] { image, audio, pdf }, options, session))
{
    // each payload travelled as its own image_url / input_audio / file block
}

// Or build the message yourself:
var message = await AgentMessage.CreateUserAsync("Review these", new[] { image, pdf }, options);

// Escape hatch for raw AIContent blocks this layer does not wrap:
var raw = AgentMessage.FromContents(new TextContent("raw"), new DataContent(bytes, "application/octet-stream"));
```

⚙ **Media belongs in a user message, not in a tool result.** On OpenAI-compatible chat completions the tool
message has a text channel only; a `DataContent` returned by an `AIFunction` reaches the model as a base64
JSON string, not as pixels or sound. A screenshot/audio tool returns its report (and a path); the host sends
the payload back as a user turn.

⚙ **Provider support is per kind and per model.** An endpoint that accepts `image_url`, `input_audio` or a
file block does not mean the selected model consumes it. That is a model choice, not something this layer
can detect; keep a text-only fallback.

⚙ **The declared media type is not trusted.** `AgentMedia.FromBytes` sniffs the bytes; an alias such as
`image/jpg` is normalised, and a contradiction is corrected unless `AgentMediaOptions.StrictMediaType` is
set.

⚙ **Unrecognised containers.** A declared image with no image magic is kept as an image with an unknown
container and can only pass through a transcoder; without one, `Normalize` throws `UnknownFormat` rather than
sending bytes under a type no provider can read. A non-image declaration without a sniffable header is
trusted (some containers have none); the policy still checks kind, media type and size. Bytes with no
declaration at all are text if they are valid UTF-8, otherwise `application/octet-stream` / `Binary`, which
is opt-in. `AgentMediaReference` never fetches the URL, so its bytes are the provider's responsibility.

⚙ **The file extension is a hint, not the truth.** `FromFile` maps Markdown to `text/markdown` and common
source/configuration extensions (`.cs`, `.py`, `.ts`, `.yaml`, …) to `text/plain`; a text hint is accepted
only when the bytes really look like text, so a binary file misnamed `.md` becomes `Binary` rather than
Markdown. An explicit `mediaType` argument overrides the extension; a recognised magic still overrides both.
An unknown extension leaves the content heuristic in charge.

⚙ **What the OpenAI chat-completions adapter actually accepts.** Its `DataContent` mapping is: image/* →
`image_url`; audio/mpeg or audio/wav → `input_audio`; application/pdf → a `file` part; **every other media
type is dropped**. `UriContent` is mapped for images only. The library therefore inlines Text-kind media as
`TextContent` (with a short file header) instead of sending a text file as `DataContent`. PDF/audio/file
support still depends on the endpoint and model: a `file` part in the schema is not proof that the model
accepts a PDF, and an audio part is not proof that the model hears it. Check the provider's
[file-input guide](https://developers.openai.com/api/docs/guides/file-inputs) and the model's modality
support.

⚙ **There is no media codec in this package.** Converting BMP/TIFF/AVIF/HEIC/SVG, flattening animation,
shrinking an image, transcoding audio/video or reading a non-PDF document needs a platform codec. Implement
`IAgentMediaTranscoder` (or wrap a lambda in `DelegateAgentMediaTranscoder`) and set
`AgentMediaOptions.Transcoder`; the library validates the returned payload against the same kind, type,
byte/dimension and animation limits, so a transcoder cannot silently return something disallowed. Without a
transcoder such a payload is rejected with an `AgentMediaException` that names the reason — no request is
made, no tokens are spent.

```csharp
// SkiaSharp host example (the resize overload depends on your SkiaSharp version);
// WPF can do the same with BitmapDecoder + TransformedBitmap + BitmapEncoder.
options.Transcoder = new DelegateAgentMediaTranscoder((source, request, _) =>
{
    if (source.Kind != AgentMediaKind.Image)
        throw new NotSupportedException("This sample host only transcodes images.");

    using var bitmap = SKBitmap.Decode(source.Bytes.ToArray());
    var scale = Math.Min(1d, Math.Min(
        (double)request.MaxWidth / bitmap.Width,
        (double)request.MaxHeight / bitmap.Height));
    var width = Math.Max(1, (int)(bitmap.Width * scale));
    var height = Math.Max(1, (int)(bitmap.Height * scale));
    using var resized = bitmap.Resize(new SKImageInfo(width, height), SKFilterQuality.High)
        ?? throw new InvalidOperationException("SkiaSharp could not resize the frame.");
    using var image = SKImage.FromBitmap(resized);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    return Task.FromResult(AgentMedia.FromBytes(data.ToArray(), "image/png", source.Name));
});
```

⚙ **Limits are per kind.** `MaxBytesByKind` defaults to 10 MiB for images, 25 MiB for audio/documents,
100 MiB for video, 2 MiB for text. `MaxWidth` / `MaxHeight` / `AllowAnimated` apply to images only.
`AllowedMediaTypes` is the fine-grained switch; `null` allows every type of an allowed kind.

⚙ **Base64 inflates by about a third.** The limits are raw bytes; the request body is larger. For long
sessions, send only the frames/notes that matter: media remains in the agent session's history and is
charged on later turns.

⚙ **The transcript shows attachments without keeping them.** `AgentTurnStarted.Attachments` carries name,
media type and size (not pixels or sound), `AgentTranscript.ToMarkdown` renders a `附件：…` line, and
`AgentAttachment.Kind` derives the broad class.

## Telemetry

Nothing in this library emits telemetry: `AgentEvent` and `AgentTranscript` are the in-process surface, and
neither leaves the process. Traces and metrics come from the Agent Framework — this only makes the wiring one
call. The host still owns the provider, the exporter, flushing and shutdown.

```csharp
var agent = chatClient.AsAIAgent(new ChatClientAgentOptions { /* … */ })
    .SetAgentTelemetry("MyApp.WorkflowAgent");
// or, when already using a builder: .AsBuilder().UseAgentTelemetry("MyApp.WorkflowAgent").Build()

// Register the same source name yourself — the framework creates the activities, it does not export them.
using var tracerProvider = Sdk.CreateTracerProviderBuilder()
    .AddSource("MyApp.WorkflowAgent")
    .AddOtlpExporter()
    .Build();
```

⚙ `EnableSensitiveData` is **off** by default. Turned on, the spans carry the whole conversation — prompts,
responses, tool arguments and their results — so it belongs in development and testing only.

⚙ Instrument the agent **or** the chat client, not both under one source name: the chat context would be
captured by each instrumented layer and every span would appear twice.

## MCP and Skills on their own

Neither subsystem needs the workflow layer. Each exports its own context provider, which contributes its
prompt text and its tools on every turn:

```csharp
var mcp = new McpScope()
    .SetSynchronizationContext(SynchronizationContext.Current)
    .SetServers(new McpServerConfiguration
    {
        Name = "Microsoft Learn", RunMode = McpServerRunMode.Http,
        Endpoint = "https://learn.microsoft.com/api/mcp",
    });

var agent = chatClient.AsAIAgent([mcp.CreateContextProvider()]);

await mcp.LoadAsync(mcp.RegisteredServers);   // management + server tools arrive with it
```

```csharp
var skills = new SkillScope()
    .SetSynchronizationContext(SynchronizationContext.Current)
    .SetSkillRoot("skills");
skills.Refresh();

var agent = chatClient.AsAIAgent([skills.CreateContextProvider()]);
```

The workflow layer simply composes the two — `scope.CreateContextProviders()` returns
`[workflow, skills, mcp]` — and hands each subsystem's provider **its own** tool policy, so a tool from
MCP or a skill counts against the same budgets, raises the same `ToolCalled`, and marks the tree dirty
exactly like a built-in one. Attached on their own, the subsystems get thread-marshalling only. The MCP
and sub-agent providers contribute only factual inventory/status text; the skill provider contributes
enabled host skills and the per-turn advertisement.

⚙ **`AsAIAgent(providers, instructions)` has no tools parameter on purpose.** The framework unions a
provider's tools with `ChatOptions.Tools` without deduplicating by name, so a tool offered through both
channels reaches the model twice. Leaving the parameter out makes that mistake unavailable. (Its
parameters are ordered providers-first because MAF's own `AsAIAgent(this IChatClient, string
instructions = null, …)` would otherwise capture a single-string call.)

## Execution entries (do not confuse them)

| Entry | Tool | Semantics |
|---|---|---|
| **Node-level** | `ExecuteNode` | A single node's `ReceiveCommand` (EXEC/RECV) |
| **Chain-level, waits** | `RunCompiledWorkflow` | Drive the whole compiled plan via `WorkflowEngine.CompileAsync` + `RuntimeEngine`, and return when it is over |
| **Chain-level, returns a handle** | `StartCompiledWorkflow` | The same run, handed back as a handle while it is still going |

## Holding a run

`RunCompiledWorkflow` only returns once the run is over, so nothing the model could say would reach a run in flight.
`StartCompiledWorkflow` starts the same run and returns a handle at once; the tools below act on it — this is how the
Agent drives the capabilities that need a hand (`IExecutionGate`, the checkpoint store), rather than only the ones
that configure themselves.

Thread-pool threading (`WorkflowRunOptions`), two-phase transactions (`IEnlistableResource`) and component snapshots
(`WorkflowSnapshotEx`) are host-level: the host configures them on the run scope/context or calls them directly. They
are not part of the Agent tool surface.

```text
StartCompiledWorkflow(startNodeIndex)        → { handle }
PauseCompiledRun(handle)                     → held at the next node boundary
ResumeCompiledRun(handle)                    → let go
StopCompiledRun(handle)                      → ends as Cancelled, its place stays in the store
GetCompiledRunStatus(handle, maxDataChars, dataOffset) → isRunning / outcome / isPaused / failures / log tail / logFile / paged final data
ContinueCompiledWorkflow(startNodeIndex)     → a new run from the last checkpoint: the nodes it records as done are not driven again
```

⚙ **`outcome` is the precise ending, `runStatus` is not.** `Status` has to share one word — `"Stopped"` — between a
failure and a cancellation, so a result carries both and the Agent reads `outcome`
(Completed / Cancelled / Failed).

⚙ **Failures travel as records, not only as lines.** Every result and status carries `failures`: phase, level
(Warning / Error), message, attempt and compile order. What a failure *means* is the host's business, so the library
hands over the fields and stops there.

⚙ **Reading the log depends on how the host configured it, and the result says which.** With a file-backed
`ILogWriter` the result carries `logFile` — an absolute path — and the model opens it with whatever file tool its host
gave it; there is nothing special for the library to do, because a path is a path. With the default in-memory log the
run's `logs` are the record, and no file tool is needed at all.

⚙ **A large final payload is paged, not dropped.** `GetCompiledRunStatus` renders `context.Result` as its
canonical JSON text. When it does not fit `maxDataChars`, `data` becomes
`{status:"truncated", dataOffset, maxChars, totalLength, hash, chunk, nextOffset}`; pass `nextOffset`
back as `dataOffset` until `nextOffset` is null and concatenate the chunks to rebuild the value. A finished
run is retired only once its final chunk has been delivered (or its data already fits whole); a run
abandoned half-read stays registered until `ClearFinishedRuns`.

⚙ **The host's session configuration reaches Agent runs.** `SetSessionConfiguration(context => ...)` sets the retry
policy, the observer, the error sink, the compensator, the gate and the checkpoint store on the session a run is about
to use — they are host policy, not the model's to guess. What the tools need is only filled in where the host left it
unset: the pause gate and the checkpoint store are the Agent's own only when nobody else set one.

## The compiled graph as a document

`CompiledGraph` is an ordinary VeloxDev view model — it holds one `GraphPlan` (nodes, node plans, edges and loop regions in `ObservableCollection`s) plus its `Mode` / `Capabilities` and the compile-identity bindings, with no slots and no links of its own. So it binds to a list over the plan and it serializes:

```csharp
var json = graph.SerializeCompiledGraph();                    // snapshot — the default
var restored = json.DeserializeCompiledGraph();

var full = graph.SerializeCompiledGraph(includeTree: true);   // keeps what a re-mount needs
```

⚙ **A snapshot is not re-mountable.** It drops the two outward edges — a node's `Parent` (which would otherwise drag
the whole tree in, and come back as a second, orphan tree) and a slot's `Targets`/`Sources` (which would otherwise
drag in every node connected to the graph) — so the document is the plan plus each node's own state. The
restored nodes have no `Parent`: their geometry no longer collapses for the canvas zoom, and moving them no longer
marks a tree dirty. Reach for `includeTree: true` when the result must go back onto a canvas, and expect that
document to cost about the size of the tree.

⚙ **A restored node gets a fresh `RuntimeId`, and the restored graph has no compile bindings.** Neither member is
writable and the binding table is runtime state, so a round trip cannot preserve them. Compile identity belongs to
the graph, not the node: the restored graph has no binding table, so `TryGetCompileInfo` returns `false` for every
node. The plan itself is serialized and rebuilt.

⚙ **Branch keys are the exception that is repaired.** An enum key would come back as its number — JSON has no notion
of an enum inside an `object` member, measured, and no setting changes that — the archive format has no per-member
type tag to spend on it — which would leave a
*dynamic* branch matching no option at all. The compiler therefore records the key's type beside it.

⚙ **A flat outline is one call away.** `CompiledOutline.Of(graph)` returns one read-only row per plan node and loop
region — its depth, its kind, a label and the nodes it names — for a list that shows the whole structure at once.
The graph is frozen once compiled, so the outline is computed once and never has to be kept in step.
`InspectPlan` and `InspectEngineGraph` expose the same data to the model: the plan with node plans, and the dense
engine ids the executor schedules from.

## File-backed save and load

`SetWorkflowDirectory(existingDir)` registers `SaveWorkflowToFile(path, format?, backup?)` and
`LoadWorkflowFromFile(path)`. Paths are relative to that directory; absolute paths and anything resolving outside it
are refused. Tree access stays on the calling thread and file I/O runs on the thread pool, so a large document does not
block the UI. The save holds `<path>.lock` (5-second wait), is atomic (temporary file, then replace) and keeps
`<path>.bak` by default. The load is capped by `SetWorkflowFileMaxBytes` (default 64 MiB, `0` = no cap) and replaces
the scope's tree through the host's `SetWorkflowLoader`, so the host must rebind on `TreeChanged`.

`SerializeWorkflow(mode: "full")` returns the document when it fits `Config.MaxToolResultChars`; over the cap it returns a
truncation envelope whose `suggestedTool` is `SaveWorkflowToFile`. Use the file tools for large graphs instead of
asking the model to retype the document into `LoadWorkflow(json)`.

## Compiled-run logs

```csharp
// Through the Agent:
var scope = tree.AsAgentScope().SetLogWriter(TextWriterLogWriter.For("workflow.log"));

// Or driving the engine yourself:
var session = new RuntimeContext { LogWriter = TextWriterLogWriter.For("workflow.log"), MaxRetainedLogs = 500 };
```

Lines reach the writer **in the order they happened** — a fan-out's branches interleave — and the same lines land in
the session's `Logs` in the same order, so the file and the in-memory view compare line for line.

⚙ `MaxRetainedLogs` bounds only the in-memory copy (`0` keeps none, the writer still gets everything). The default is
unbounded on purpose: the Agent's `RunCompiledWorkflow` reports `Logs` back to the model, so trimming by default would
quietly change what the model is shown.

⚙ A writer that throws does not break the run — the line is dropped and `RuntimeContext.LogWriteFailed` reports it.
Diagnostics never change what a run does.

⚙ `Write` is called on the thread driving the run (normally the UI thread). Queue the line inside your writer if that
IO must not happen there; `TextWriterLogWriter.For` flushes per line, so a host reading the file sees it immediately.

## Checkpointing a run

```csharp
var store = new FileCheckpointStore("run.place.json");
var session = new RuntimeContext { CheckpointStore = store };

await new RuntimeEngine().RunAsync(graph, session, ct);        // writes its place after each node succeeds
// … the process stops, the app closes, the host decides to carry on tomorrow …
var place = await store.LoadAsync(ct);
await new RuntimeEngine().RunAsync(graph, newSession, ct, place);
```

⚙ **Resume skips by node, not by position.** The checkpoint records which nodes are done; those are not driven
again, and what they produced is restored for the nodes behind them. Position would have been simpler and wrong — a
fan-out's branches carry interleaved compile orders, so any single threshold skips siblings that never ran.

⚙ **A checkpoint belongs to one graph.** Its `Shape` is the graph's nodes in drive order, and resuming onto a graph
whose shape differs is refused with an `InvalidOperationException` *before the session is touched* — the alternative
is driving these nodes with that graph's outputs.

⚙ **A graph that came back from serialization is refused — until it is re-keyed.** Restoring a graph gives every node
a fresh `RuntimeId`, so the shape no longer matches, and the refusal is right: those really are different node
objects. `ExecutionCheckpoint.Rekey(place, restoredGraph)` is the opt-in that says *I know they are, and here is the
mapping* — positional, checked against the node types in drive order. That is the shape a crash recovery has.

⚙ **Saving is best effort.** The store is written from inside the drive, so a fan-out's branches can save at once
(they interleave rather than run on threads, but an `await` is enough to overlap them) — implementations serialise
their own writes, and `FileCheckpointStore` does. A store that throws costs one log line and changes nothing else.

⚙ **What a file does not keep.** Payload values round-trip through JSON, which has one integer type: an `int` comes
back as a `long`, a `float` as a `double` (measured — no setting changes it). The engine's own
fields are exact, and `InMemoryCheckpointStore` keeps the object graph as it is. A group payload is filed by node
key, since a node reference cannot be written down.

## MCP servers

### Generic command (`Normal`)

`McpServerRunMode.Normal` runs `Package` exactly as written and passes `Arguments` verbatim; there is no
install step and no `mcpRoot` prefix. The OS resolves the command (`node`, `/usr/bin/python3`,
`C:\tools\server.exe`, or a PATH command). Every other local mode is a wrapper that resolves to the same
`(command, arguments)` contract.

```csharp
new McpServerConfiguration
{
    Name = "My server",
    RunMode = McpServerRunMode.Normal,
    Package = "node",
    Arguments = ["server.js", "--port", "0"],
    Options = Map(("env", Map(("TOKEN", "…"))), ("workingDirectory", "C:/work")),
};
```

### Reading `.mcp.json`

`McpConfigurationFile` reads the common `{ "mcpServers": { … } }` document. A `command` entry becomes
`Normal` (its args are preserved exactly), a `url` entry becomes `Http`; `env`, `cwd`, `headers` and
`type: "sse"` map to `Options`, and `disabled: true` entries are skipped. `${VAR}` and `${VAR:-default}`
references are expanded from the process environment.

```csharp
var configs = McpConfigurationFile.Load(".mcp.json");   // or Parse(json)
mcp.SetServersFromFile(".mcp.json");                   // pre-register, load by name later
await mcp.LoadConfigurationFileAsync(".mcp.json", ct);  // load now (replace semantics)
```

### stdio local (npm / npx / pip / dotnet / exe)

```csharp
var mcp = new McpScope().SetSynchronizationContext(SynchronizationContext.Current);

var configs = new[]
{
    new McpServerConfiguration
    {
        Name = "Filesystem (npx)",
        RunMode = McpServerRunMode.Npx,
        Package = "@modelcontextprotocol/server-filesystem",
        Arguments = ["C:/data"],                                   // allowed directories
        Options = Map(("env", Map(("FILESYSTEM_ROOT", "C:/data")))),    // per-server env vars
    },
};
var tools = await mcp.LoadAsync(configs);
```

### Remote HTTP + auth

```csharp
new McpServerConfiguration
{
    Name = "Microsoft Learn",
    RunMode = McpServerRunMode.Http,
    Endpoint = "https://learn.microsoft.com/api/mcp",
    Options = Map(("connectionTimeout", 30)),                       // seconds
};
// With auth:
Options = Map(
    ("headers", Map(("Authorization", "Bearer <token>"))));        // header-based auth
// or OAuth 2.0 (PKCE):
// Options = Map(("oauth", Map(
//     ("clientId", "..."), ("clientSecret", "..."),
//     ("redirectUri", "..."), ("scopes", new[] { "read" }))));
// For OAuth the host must register the authorization redirect:
mcp.SetOAuthAuthorizationRedirect(async (authUri, redirectUri, ct) =>
{
    await OpenBrowserAsync(authUri);
    return await WaitForCallbackAsync(redirectUri, ct);            // return the callback URL string with the code
});
```

> `McpServerConfiguration.Options` is a name → value map (`IReadOnlyDictionary<string, object?>`) — a nested map for a sub-section, an array for a list. Known keys: `headers` (HTTP headers), `oauth` (OAuth2), `connectionTimeout` (seconds or TimeSpan string), `transportMode` (`AutoDetect`/`StreamableHttp`/`Sse`), `ownsSession`, `env` (stdio environment variables), `workingDirectory`. **Unknown keys are rejected** (throws, never silently ignored).

### Agent-managed servers

`McpScope.CreateContextProvider()` contributes the management tools — `ListMcpServers` (status), `DescribeMcpServer` (export tool-capability prompts), `LoadMcpServers` (install & connect), `UnloadMcpServer` (disconnect while keeping the configuration), `RemoveMcpServer` (unregister the configuration, status row, switches and tools), and the four reading tools `ListMcpResources` / `ReadMcpResource` / `ListMcpPrompts` / `GetMcpPrompt` — plus the tools of every connected server. Do not also register them with `SetTools`: the framework unions tool lists without deduplicating, so they would reach the model twice.

Adding, reconfiguring or removing a server is always offered as a tool; whether a call runs is decided at call time by the session's permission mode and the host's rules. Those actions are `Curate`, so `Auto` and `AutoEdit` ask about them (`Manual` asks about every non-read call) and an unanswerable prompt denies; a refusal names the mode or rule that blocked it. A granted view registers only the reading tools (`McpAgentToolkit.ReadToolNames`), because loading installs software and unloading or removing tears down a connection the parent may still be using.

`SetServers(...)` pre-registers the configurations the Agent may load by name; `LoadAsync` and `AddAsync` also record whatever they are given, so a host that only loads directly still ends up with a reloadable set. A failed connect leaves the configuration registered in `Error` state for retry (`LoadMcpServers`) or removal (`RemoveMcpServer`).

### Global status VM (`McpStatusViewModel`)

Bind `McpScope.Status`: per-server `Name` / `StateText` (NotStarted / Installing / Connecting / Connected / Error) / `ToolCount` / `Error`, plus aggregates `ConnectedCount` / `ErrorCount` / `WorkingCount`. Updates marshal to the UI thread via `SetSynchronizationContext`.

## Dependency injection

`VeloxDev.Extensions.DependencyInjection` can supply the agent's optional seams from the tree's graph scope. Register them with the ordinary builders; the scope reads them from `tree.GetHelper()` / `tree` when it builds its toolkit, prompt or pipeline.

```csharp
services.AddVeloxDev(workflow =>
{
    workflow.GraphServices.AddSingleton<IAgentToolProvider, MyToolProvider>();
    workflow.GraphServices.AddSingleton<IWorkflowTreeValidator, MyDomainValidator>();
    workflow.GraphServices.AddSingleton<IAgentPipelineStage, MyAuditStage>();
    workflow.GraphServices.AddSingleton<ISkillSource, MySkillSource>();
    workflow.GraphServices.AddSingleton<IAgentPermissionJudge, MyJudge>();
    workflow.RuntimeServices.AddScoped<IExecutionObserver, MyObserver>();

    // Session forwarding: every turn, tool call and LLM reply becomes an AgentSessionMessage.
    workflow.GraphServices.AddSingleton<IAgentSessionObserver, MySessionObserver>();
    workflow.GraphServices.AddSingleton<IAgentSessionInterceptor, MySessionInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentSessionAccessor, MySessionMetadata>();
    workflow.GraphServices.AddSingleton<IAgentMessageStore, MySessionStore>();
    workflow.GraphServices.AddSingleton<IAgentAuditSink, MyAuditSink>();
    workflow.GraphServices.AddSingleton<IAgentToolInterceptor, MyToolInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentToolResultTransformer, MyResultTransformer>();
    workflow.GraphServices.AddSingleton<IAgentPromptInterceptor, MyPromptInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentUserContextProvider, MyUserContext>();
    workflow.GraphServices.AddSingleton<IAgentChatInterceptor, MyChatInterceptor>();
    workflow.GraphServices.AddSingleton<IAgentModelSelector, MyModelSelector>();
    workflow.GraphServices.AddSingleton<IAgentContextCompactionPolicy, MyCompactionPolicy>();
    workflow.GraphServices.AddSingleton<IMcpServerProvider, MyMcpServers>();
    workflow.GraphServices.AddSingleton<AgentConfigViewModel, MyAgentConfig>();
    workflow.GraphServices.AddSingleton<IAgentConfigStore, MyConfigStore>();
    workflow.GraphServices.AddSingleton<ISubAgentObserver, MySubAgents>();
    workflow.GraphServices.AddSingleton<IAgentSynchronizationContextProvider, MyUiContext>();
    workflow.GraphServices.AddSingleton<IAgentFactory, MyAgentFactory>();
});
```

The durable configuration lives in the DI `AgentConfigViewModel` (permissions, rules, languages, budgets, node execution, generic commands, tool switches); `IAgentConfigStore` loads it when the agent is created and saves every change (default file: `./veloxdev/workflow/config.agent.json`). An unbound tree keeps the default configuration. Agent-started compiled runs open a normal run scope, so `RuntimeServices` capabilities (gate, observer, retry, error sink, compensation, checkpoint store, `RuntimeOptions`) reach them without `SetSessionConfiguration`.

### Session messages

`AgentSessionObserver` and `AgentSessionInterceptor` receive an `AgentSessionContext` (session id, native `AgentSession`, tree, metadata, loaded history) plus an `AgentSessionMessage`. Kinds cover `SystemContext`, `UserMessage`, `Reasoning`, `ToolCall`, `ToolResult`, `AssistantText`, `Media`, `Usage`, and turn boundaries. Observers and sinks are best-effort; an interceptor returning `null` drops the message, and an interceptor that throws keeps the original.

The seams are graph-scoped singletons: a session is a value passed through them, not a DI scope. `IAgentMessageStore.SaveAsync` runs for every message; `LoadAsync` supplies the history exposed on `AgentSessionContext.History`. `IAgentToolInterceptor` sees the full `ToolInvocation` (arguments included) and the final result; it is the only session seam allowed to fail a call when it throws.

### Agent and chat wrappers

`scope.CreateAgent(chatClient, options)` resolves `IAgentFactory` when present, otherwise builds the agent through `AsAIAgent`, and always attaches the scope pipeline. Chat interceptors and the model selector only run when the client is wrapped — `CreateAgent` does that through `SetAgentSession`; a host building its own agent calls `chatClient.SetAgentSession(scope).AsAIAgent(...)`.

### Forking and queued input

```csharp
// Independent copy at the current position; the original session is untouched.
AgentSession fork = await agent.ForkSessionAsync(session);

// One turn at a time. Messages sent while a run is active are buffered and drained in order.
var queue = new AgentMessageQueue();
await queue.EnqueueAsync(message, (text, ct) => RunTurnAsync(text, ct));
// or, when the agent/session pair is fixed:
await queue.SendAsync(agent, session, message, streaming: true);
```

`ForkSessionAsync` uses MAF's session serialization, so the payload is sensitive. The queue resolves the agent/session at execution time through the delegate, which is what lets a fork taken between turns apply to the next message; `EnqueueOperationAsync` puts the fork itself in the same ordered stream. A cancelled or failed run clears pending messages. The full demo wires `TreeViewModel.AskAsync` to the queue and exposes `ForkAgentSessionAsync` as a command.

## Links

- Repository: https://github.com/Axvser/VeloxDev
- Dependencies: [VeloxDev.Core](https://www.nuget.org/packages/VeloxDev.Core) · Microsoft.Extensions.AI · ModelContextProtocol · Microsoft.Agents.AI
