# The execution engine

`VeloxDev.Core`. The facade types (`WorkflowEngine`, `WorkflowCompileRequest`, `WorkflowCompileOptions`, `WorkflowCompilationException`, `WorkflowRunOptions`, `ExecutionThreading`) live in `VeloxDev.WorkflowSystem`; the plan and runtime types (`CompileRole`, `CompiledGraph`, `GraphPlan`, `RuntimeContext`, `ExecutionCheckpoint`, the run-control interfaces) live in `VeloxDev.Core.WorkflowSystem.CompilerEx`. A graph is **compiled into one plan once**, then the plan is driven. Every mode — `Pnfj`, `SeriesParallel`, `Dag`, `Cyclic` — produces the same `GraphPlan`. The engine owns dispatch during a compiled run; a node returns its output from `ReceiveAsync`.

## Compile, then run

```csharp
using System.Threading;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

var graphs = await WorkflowEngine.CompileAsync(new WorkflowCompileRequest
{
    Node = controller,
    Role = CompileRole.Root,
    Options = new WorkflowCompileOptions { MaxLoopIterations = 8 },
});
var graph = graphs[0];

var session = new RuntimeContext { Seed = seed };
await WorkflowEngine.RunAsync(graph, session, CancellationToken.None);
// session.Status is "Completed" or "Stopped"; session.Outcome is the precise reading
// session.Result is the last driven node's output
```

```csharp
// Reverse — compute one node's value, no start node needed
var cone = (await WorkflowEngine.CompileAsync(someNode, CompileRole.Terminal))[0];
var probe = new RuntimeContext { Seed = seed, Target = someNode };
await WorkflowEngine.RunAsync(cone, probe, CancellationToken.None);

if (probe.TargetReached) Console.WriteLine(probe.Result);
else Console.WriteLine("target NOT reached — no value fabricated");
```

```csharp
Task<IReadOnlyList<CompiledGraph>> CompileAsync(WorkflowCompileRequest request, CancellationToken ct = default);
Task<IReadOnlyList<CompiledGraph>> CompileAsync(INodeComponent node, CompileRole role,
    GraphMode? mode = null, WorkflowCompileOptions? options = null, CancellationToken ct = default);
Task RunAsync(CompiledGraph graph, IRuntimeContext context, CancellationToken ct,
    ExecutionCheckpoint? resumeFrom = null, WorkflowRunOptions? options = null);
```

⚙ **`WorkflowCompileRequest` names exactly one source.** `Tree` compiles every open `ICompileEntryPoint`; `Nodes` compiles the open entries in the batch; `Node` compiles one node in `Role`. The requested mode has one carrier, `Options.RequestedMode`; the convenience overloads take a `GraphMode` and merge it into the options. The compiler is resolved from the compile scope: `IPlanCompiler`, then `IPlanCompilerFactory`, then the built-in `CompilerViewModel`.

⚙ **`RunAsync`'s `CancellationToken` has no default.** It is required. A graph with no `Plan` is a no-op.

⚙ **`resumeFrom` resumes instead of restarting.** The checkpoint records the nodes already done, and those are not driven again; its shape (mode, node keys, edge keys) must match the graph or the call throws `InvalidOperationException` before the session is touched.

## Compile options

| Option | Meaning |
|---|---|
| `RequestedMode` | `null` analyzes the graph and emits the detected mode's plan; set `Pnfj`, `SeriesParallel`, `Dag` or `Cyclic` to require one. A request the graph cannot honor is a compile error, never a silent downgrade. |
| `MaxLoopIterations` | Iteration cap for a loop region that declares none. Default **8**; pass a larger value when the flow needs more iterations. |
| `AllowUnboundedCycles` | When `false`, a cycle with no conditional edge and no finite cap is `UnboundedCycle` at compile time. |
| `MaxAnalyzedNodes` | Bounds the series-parallel reduction; `0` is unlimited. Exceeding it reports the graph as not series-parallel (`SeriesParallelLimitExceeded`). |
| `JoinPolicyResolver` / `LoopPolicyResolver` | Compile-time inference overrides. |
| `RouteKeyResolver` / `ConfigureContext` | Compile-time route query and per-context configuration. |

## Run controls

The run controls are optional host capabilities. `RuntimeContext` implements `IRuntimeServices` and `IRuntimeState`; the engine reads those two interfaces from the `IRuntimeContext` it is given. A custom context that implements them gets the same behaviour.

| Capability | Member | Effect |
|---|---|---|
| Resume point | `CheckpointStore` (`IExecutionCheckpointStore`) | Saves the run's current place after each successful drive; pass it back as `resumeFrom`. |
| Checkpoint cadence | `CheckpointInterval` | Saves every N completed nodes; the final successful save is always written. |
| Retry | `RetryPolicy` (`INodeRetryPolicy`) | Retries thrown exceptions; an `Error`/`Warn` a node asked for is not an exception. |
| Pause | `ExecutionGate` (`IExecutionGate`) | Awaited before each node. |
| Observation | `Observer` (`IExecutionObserver`) | Structural observations at run / node / branch boundaries. |
| Structured errors | `ErrorSink` (`IExecutionErrorSink`) | Every failure as an `ExecutionError` record. |
| Host compensation | `Compensation` (`IExecutionCompensation`) | Whole-run callback after a failed / cancelled / timed-out run. |
| Compensation timeout | `CompensationTimeout` (`TimeSpan?`) | Bound for one compensation call. |
| Fan-out cap | `MaxParallelBranches` (`int?`) | Caps one ready batch; `null` is uncapped. |
| Run identity | `RunId` | Idempotency keys and checkpoint ownership use it. Assigned when absent. |
| Timeouts | `RunTimeout`, `NodeTimeout`, `NodeTimeoutPolicy` (`INodeTimeoutPolicy?`) | Bound the run and each drive. |
| Outcome | `Outcome` (`RunOutcome`) | `Completed`, `Failed`, `Cancelled`, `TimedOut` or `Unknown`. |

`RuntimeOptions` also carries `LogWriter` (`ILogWriter`), `MaxRetainedLogs` and `HostRedirect`; a host may assign the same values directly on a `RuntimeContext`. For example, on a bare session: `session.RunTimeout = TimeSpan.FromSeconds(30); session.NodeTimeout = TimeSpan.FromSeconds(5);`.

⚙ **A run timeout is `TimedOut`, not `Cancelled`.** The error sink and compensation still run, but the final completion checkpoint is not taken. A node timeout enters the ordinary failure path, so the retry policy and redirect contract see it like any other failure.

⚙ **Thread pooling is per run, not a global switch.** Pass `WorkflowRunOptions` as the named `options` argument (the fourth positional parameter is `resumeFrom`):

```csharp
using VeloxDev.WorkflowSystem;

await WorkflowEngine.RunAsync(graph, session, CancellationToken.None,
    options: new WorkflowRunOptions
    {
        Threading = ExecutionThreading.ThreadPool,
        MaxParallelBranches = 4,
    });
```

Only the node body moves to the thread pool; observations, output registration, checkpoints, errors and cancellation remain on the host's captured `SynchronizationContext`. The default is `Inline`; omitting `options` behaves as Inline. A node whose body touches UI state must not opt in — the framework does not inspect or mark nodes.

## The plan

`CompiledGraph` holds `Plan` (`GraphPlan?`), `Mode`, `Capabilities` and the compile-identity bindings. The plan is the sole compiled content.

| Type | Carries |
|---|---|
| `GraphPlan` | `Mode`, `Capabilities`, `Nodes`, `NodePlans`, `Edges`, `Loops` |
| `NodePlan` | `Order`, join policy, activation mask, SCC, `LoopPath`, innermost / header region ids, sink flag |
| `PlanEdge` | sender/receiver, stable `Key`, route key, conditional / back-edge / runtime-validation flags, owning region |
| `LoopRegion` | header, body (descendants included), back edges owned by this region, `ParentId`, `Depth`, `MaxIterations`, policy, `Kind`, `Entries` |

⚙ **The plan is serialized; the engine graph is derived.** `GraphPlan` is archived. `((IEngineGraphPlan)plan).EngineGraph` is an immutable, dense-id topology the executor schedules from; it is rebuilt after deserialization and never written to a checkpoint. Engine node ids are indexes into `plan.Nodes`; edge ids are plan edge ids.

⚙ **Pruned static branches are absent from the plan.** There is no `Order == -1` stop marker: a compiled-out node is not in the plan at all. `TryGetNodePlan(node)` returns `false` for it.

## Scheduling and fan-out

The executor is `GeneralGraphExecutor`. One scheduling round evaluates readiness for every node, orders ready nodes by `(Order, Epoch, Sequence)` and drives them in batches capped by `MaxParallelBranches`.

### Fan-out

⚙ **A ready batch is concurrent, not sequentially run.** In the default `Inline` threading, branches interleave at their await points on the caller's `SynchronizationContext` without pool threads; `ExecutionThreading.ThreadPool` offloads each node body, with the per-run cap from `MaxParallelBranches` (the smaller of `WorkflowRunOptions.MaxParallelBranches` and the session's value).

⚙ **Each branch receives its own `BranchRuntimeContext` facade.**

| Branch-private | Forwarded to the shared session |
|---|---|
| `Input`, `Result`, `Seed`, `RedirectRequested`, `ReportedLevel` | `RunId`, `Attempt`, `IsRunning` |
| `Status`, `CurrentOrder`, `BranchKey` | `Target`, `ActiveRedirectTarget` |
| `TargetReached`, `EndedWithError` | `Set` / `TryGet`, `Logs`, `RegisterOutput` / `CollectGroupedInputs` |

⚙ **Determinism follows drive order.** Results are applied in launch order, not completion order. Logs are written in real time. When several branches request a redirect in one batch, the earliest in order wins.

⚙ **A linear chain has an internal fast path.** A plan that is one acyclic single-incoming chain is driven node by node in `Order` without the ready scan. A redirect, a missing predecessor arrival or any non-linear shape hands the rest to the full scheduler, so behaviour is identical. This is internal; there is no public API.

⚙ **A join still sees every input.** A declared multi-input node receives `NodeInput.Many` built from its edge buffers and never collapses to `Single`. A declared one-input node receives `NodeInput.Single` when an arrival arrived and `NodeInput.Empty` otherwise. An entry node always receives `NodeInput.Single(new InputArrival(value: Seed))` — a null seed is a null value, not an empty input. The full shape is in [Node input at a join](general-graphs.md#node-input-at-a-join).

## Compilation and Terminal

| `CompileRole` | Compiles | Walks |
|---|---|---|
| `Root` | the node's reachable sub-graph | downstream along `Targets` |
| `Terminal` | the node's ancestor cone | backward along `Sources`, deriving the cone's entry frontier |

⚙ **Terminal is a real cone, not a filter.** Only nodes that can reach the target are in the plan; sibling branches are absent, so their nodes are never driven. Routers on the cone keep real branch selection: if a router picks a sibling branch at runtime, the target is not reached — `TargetReached` stays `false` and no value is fabricated.

⚙ **A cyclic ancestor cone is rejected** with `UnsupportedCompileRole`: a finite forward decomposition cannot end at the target.

⚙ **`RuntimeContext.Target` is caller-set and `TargetReached` is engine-set.** Set `Target` on any run — forward or reverse — to have the engine report whether that node was driven. `Result` alone is not a reliable reverse-probe signal: the last node that ran leaves its value there.

## Compile identity

Compile identity belongs to the compiled graph, not the node. `CompiledGraph.TryGetCompileInfo(node)` reports it for every compiled node; it is runtime state and is not serialized, so a graph restored from a document reports no bindings. A node that wants it during compilation receives an `ICompileContext` snapshot through the `NodeCompiled` observation.

| Field | Meaning |
|---|---|
| `Order` | the plan's global drive order (0-based) |
| `InputNodes` | the distinct upstream nodes when the node is a join; `null` otherwise |

⚙ **Compile identity is the plan's drive order plus join inputs.** A node outside the plan has no binding.

## The context hierarchy

```text
IAccessContext              IsCompilePhase, Sender, Receiver, Value (the edge payload)
├── ITaskContext            what ReceiveAsync receives: Input (NodeInput), Attempt, CurrentOrder, Status
│   └── IRuntimeContext     + RunId, Logs, blackboard, Target, TargetReached, redirect state; RuntimeContext adds Seed / Result
└── ICompileContext         + Order, InputNodes
```

`Input` is read-only on `ITaskContext`. The engine writes it through `IInputSettable`; a custom `IRuntimeContext` must implement that interface to be driven. Inside `ReceiveAsync`, cast `context` to `IRuntimeContext` for run state, or to `ISharedVariables` for the blackboard (`Set` / `TryGet`).

## Routers

```csharp
partial void OnProvideRouterContext(EngineSignalContext c, CancellationToken ct, ref AsyncSignalResult<RouteTable?> result);
partial void OnCompileResolveRouteKey(EngineSignalContext c, CancellationToken ct, ref AsyncSignalResult<object?> result);
partial void OnRuntimeResolveRouteKey(EngineSignalContext c, CancellationToken ct, ref AsyncSignalResult<object?> result);
```

⚙ **Static vs dynamic is decided by the compile-time answer, not by `RouterCompileMode`.** A non-null `CompileResolveRouteKey` answer locks the key and selects the matching edge at compile time (`PlanEdge.RouteKey`). A `null` answer keeps every branch conditional; the executor re-resolves the key from the session payload at runtime. `RouterCompileMode` is a label for user code and the Agent surface; the compiler does not read it.

⚙ **A router returns its payload unchanged** (`return ctx.Input.Value;`). The selected edge receives that payload.

⚙ **A dynamic router that answers at compile time becomes static.** That one-line difference in behaviour is hard to spot from the node's own code.

## Joins

```csharp
var payload = context.Input.Value;                       // the only arrival; throws when Count != 1
if (context.Input.TryGetNode(sourceNode, out var value)) { … }
```

| Member | Meaning |
|---|---|
| `Value` | the only arrival's payload; requires `Count == 1` |
| `Arrivals` | every `InputArrival` in delivery order |
| `TryGetNode(source, out value)` | reads the arrival from that source node |
| `TryGetEdge(edgeId, out value)` | reads the arrival on that plan edge |
| `IsJoin` / `DeclaredCount` | the declared shape; neither follows the active `Count` |

⚙ **The shape follows the declared incoming count.** A declared join stays `Many` even when only one source delivered. An inactive branch produces no arrival; `WaitAllActive` ignores inactive inputs, while `WaitAll` reports `DagDeadlock` if a declared input can never arrive.

⚙ **Join and loop policy precedence** is covered in [Join and loop policies](general-graphs.md#join-and-loop-policies). A host `IJoinPolicy` / `ILoopPolicy` in the run scope wins at execution time without recompiling.

## Loops

Loop regions, nested counters, irreducible SCCs, join/loop policy precedence and the runtime caps are covered once in [Nested loops and loop policies](general-graphs.md#nested-loops-and-loop-policies). A loop target selected by a redirect re-enters at its region header.

## Redirects

⚙ **`Warn` is a note.** The value is passed on and the run continues.

⚙ **`Error` is a stop unless the node answers `ResolveRedirect`.** An uncaught exception takes the same path. When the node gives no answer, a `HostRedirect` (`Func<IRuntimeContext, INodeComponent, INodeComponent?>`) on the run scope is asked for a target; returning `null` ends the flow.

| Target relationship | What the engine does |
|---|---|
| Both outside every loop (`Acyclic`) | resets the target's forward cone and re-drives it |
| Failure outside, target inside a loop (`Into`) | resets the target region's subtree and force-enters it from its header |
| Target's region is the failing node's own region or an ancestor (`Upward`) | resets that region's subtree and restarts at its header |
| Target's region is inside the failing node's region (`Downward`) | enters the nearest reachable descendant region from its header and resets its subtree |
| Sibling regions under a common region (`Sideways`) | resets the common region's subtree and restarts at its header |
| Disjoint top-level regions (`Escape`) | unwinds the active frames and resets and force-enters the target region from its header |
| Failure inside a loop, target outside every loop (`Out`) | unwinds the active region frames and drives the target from the top-level scheduler |

Any node with a compiled plan entry is a valid target. The executor classifies the target's relationship to the failing node, resets the target's forward cone plus the restart region's subtree (nodes, edge buffers, region iterations and execution records), and re-delivers preserved upstream outputs. A loop target re-enters at its region header. Only a target with no compiled plan entry — outside the plan or statically pruned — is rejected with `RedirectUnsupported`. **50 redirects** is the cap. Each accepted redirect increments `Attempt`, the pass epoch.

⚙ **Compensation is node-level and component-first.** A `Completed` or `Failed` drive of a node whose component or helper implements `ICompensator` registers a record; the component is preferred (`node as ICompensator ?? node.GetHelper() as ICompensator`). A redirect reset compensates the reset scope before the epoch increments; a failed or cancelled run compensates every unprocessed record in reverse order. `IExecutionCompensation` on the run scope stays a whole-run host callback; it is not a second per-node mechanism.

## Checkpoint and resume

`ExecutionCheckpoint` v3 carries `Mode`, `EdgeShape`, `ActivationStates`, `EdgeBuffers`, `RegionIterations`, `EntryIterations`, `LoopStack`, `NodeExecutions`, `Compensations`, `PassEpoch`, `RedirectRegionPath`, `NextTokenId` and `TokensInFlight`. A v2 checkpoint is migrated; node keys, region paths and edge keys are strings, never engine ids. Mode or edge-shape mismatch is refused before the session is touched.

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;

var store = new FileCheckpointStore("run.checkpoint.json");
session.CheckpointStore = store;
var resume = await store.LoadAsync(ct);
await WorkflowEngine.RunAsync(graph, session, ct, resume);
```

⚙ **Resume is exactly-once at the state level.** A drive is identified by `(NodeKey, RegionPath, Iteration, PassEpoch)`. A `Completed` or `Skipped` record is not driven again; its saved output still flows (an unpublished output is republished once). `Pending` and `Failed` records are driven again.

⚠ **External side effects remain at-least-once.** A node that must deduplicate reads `IIdempotentTaskContext.CurrentIdempotencyKey` (in `VeloxDev.Core.WorkflowSystem.CompilerEx`): `RunId:Order:Iteration:PassEpoch` on a compiled drive. It is stable across retries and resume and changes on a redirect. `IdempotencyLedger` (same namespace) provides `TryBegin` / `MarkCompleted` / `Abandon` around the effect:

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;

var ledger = new IdempotencyLedger("effects.ledger");   // no path = in-memory
// inside ReceiveAsync(ITaskContext context, CancellationToken ct):
if (context is IIdempotentTaskContext idem && idem.CurrentIdempotencyKey is { } key && ledger.TryBegin(key))
{
    try
    {
        await ApplyExternalEffectAsync(ct);
        ledger.MarkCompleted(key);
    }
    catch
    {
        ledger.Abandon(key);
        throw;
    }
}
```

## Two-phase transactions for external effects

2PC is opt-in and per node drive. The engine never scans a helper or infers an effect.

```csharp
using VeloxDev.WorkflowSystem.Transactions;

public async Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
{
    WorkflowTransaction.Enlist(myResource);      // requires 2PC: throws when the run has no coordinator
    // WorkflowTransaction.TryEnlist(myResource) // transaction-compatible: false when none is active
    // ... the effect itself
    return result;
}
```

`WorkflowTransaction`, `IEnlistableResource`, `ITransactionStore`, `TransactionOptions` and `ITransactionResourceResolver` are in `VeloxDev.WorkflowSystem.Transactions`. Use `Enlist` when the node requires 2PC; use `TryEnlist` when it must also work without a coordinator.

`IEnlistableResource` has `ResourceId`, `PrepareAsync`, `CommitAsync`, `RollbackAsync`. All three must be idempotent; rollback must tolerate "not prepared". The coordinator writes `Open → Preparing → Prepared → Committing → Committed` to `ITransactionStore`; `Committing` is the durable decision point. A commit happens **before** `RegisterOutput`, so a failed commit cannot leave a `Completed` drive.

⚙ **Enable it on the run scope**: register `ITransactionStore` (Core's `InMemoryTransactionStore` for tests, `new FileTransactionStore("transactions")` from `VeloxDev.Extensions.Execution` for disk), `TransactionOptions { Enabled = true }`, and — when durable records enlist resources — an `ITransactionResourceResolver` that recreates each enlisted `ResourceId`. `WorkflowRunContext.Create` builds the coordinator only when the store exists and `TransactionOptions.Enabled` is `true`; recovery of a record that enlisted resources throws `TransactionRecoveryException` and refuses to start when the resolver is missing or cannot map an id. Without DI, assign both properties on the session:

```csharp
session.Transactions = new TransactionCoordinator(store, new TransactionOptions { Enabled = true }, resolver);
session.TransactionsEnabled = true;
```

`TransactionCoordinator` is in `VeloxDev.Core.WorkflowSystem.CompilerEx`; the store, options and resolver interfaces are in `VeloxDev.WorkflowSystem.Transactions`.

⚙ **`Committing` is never rolled back.** A commit failure after the decision does not retry the node; recovery retries the commit. A failure before it rolls back and may be retried as a new attempt (new `TransactionId`, same `IdempotencyKey`).

⚙ **Crash recovery closes the gap.** `WorkflowEngine.RunAsync` recovers before the executor: a committed record whose checkpoint was not written is merged as `Completed` with `Published = false`, so the node is not driven again and its output is republished once. Recovery takes a run-level lease; a failed lease refuses to start.

⚠ **Only enlisted resources are covered.** An effect the node performs without `Enlist` is still at-least-once. After a post-commit redirect/reset, `ICompensator` is the only way to undo it; the compensation record carries the `TransactionId`.

## Snapshots

`WorkflowSnapshotEx` (in `VeloxDev.Extensions.Execution`, namespace `VeloxDev.Serialization`) captures a graph or a whole tree as one versioned document. `WorkflowSnapshot`, `SnapshotCaptureOptions`, `SnapshotRestoreOptions`, `DefaultComponentFactory` and `WorkflowSnapshotException` are in `VeloxDev.WorkflowSystem.Snapshots`.

```csharp
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;

var engineSnapshot = graph.CaptureEngine(checkpoint);              // executable, headless
var fullSnapshot   = tree.CaptureFull(graph, checkpoint);          // editable diagram

string json = engineSnapshot.Serialize();
var restored = WorkflowSnapshotEx.Deserialize(json)!
    .Restore(new DefaultComponentFactory(),                      // or your IComponentFactory
             new SnapshotRestoreOptions { AllowedTypeKeys = allowed });

await WorkflowEngine.RunAsync(restored.Graph!, session, ct, restored.Checkpoint);
```

| Scope | Carries | Restore result |
|---|---|---|
| `Engine` | plan-referenced nodes/slots, type keys, topology-free state, `SnapshotPlan`, checkpoint, bindings | headless `CompiledGraph`; no tree |
| `Full` | every node/slot/link, tree collections, anchors, sizes, layout, links map | editable `ITreeComponent`; empty undo stack |

⚙ **The `EngineGraph` is not stored.** Restore rebuilds the `GraphPlan` from `SnapshotPlan`; the engine graph is derived again.

⚙ **Components activate by archive type key only.** `DefaultComponentFactory` consults the archive registry, then the DI container, then the generated reader's parameterless constructor. There is no `Type.GetType`, `Activator` or JSON type-name activation; an unknown node/slot/link/helper key throws `WorkflowSnapshotException` before a partial result is returned.

⚙ **Helpers are recreated, not restored.** No helper state is written; a helper with required configuration rebuilds it in `Install` or its constructor, or comes from the container.

⚙ **The checkpoint is re-keyed by position.** Fresh `RuntimeId`s are assigned by restore; `ExecutionCheckpoint.Rekey` maps the records onto them. Transaction ids and `Published = false` recovery records survive.

⚙ **Engine state is topology-free.** Node/slot state is one archive fragment with every outward member excluded (`Parent`, `Slots`, `Targets`/`Sources`, tree collections, `LinksMap`, helper references). Engine scope also drops `Anchor`/`Size`; full scope keeps them.

⚙ **A future schema is rejected** before any component is created (`WorkflowSnapshot.CurrentVersion`). `SnapshotCaptureOptions.IncludeState` / `IncludeCheckpoint` can omit either half.

## Replace the engine parts

`AddVeloxDev` / `WorkflowApp` register the factories, the analyzer, the topology builder, the node driver and the component factory; the rows naming `IPlanCompiler`, `IPlanExecutor`, `IJoinPolicy`, `ILoopPolicy` and `ICompensator` are fallbacks the engine uses when nothing is registered.

| Seam | Scope | Default |
|---|---|---|
| `IPlanCompiler` / `IPlanCompilerFactory` | Compile | `CompilerViewModel` |
| `IGraphAnalyzer` | Compile | `GraphAnalyzer` |
| `IGraphTopologyBuilder` | Compile | `GraphTopologyBuilder` |
| `IPlanExecutor` / `IPlanExecutorFactory` | Runtime | `GeneralGraphExecutor` |
| `INodeDriver` | Runtime | `DefaultNodeDriver` |
| `IJoinPolicy` / `ILoopPolicy` | Runtime | inferred from the plan |
| `ICompensator` | Node / helper | none (opt-in per node) |

⚙ **A direct registration beats its factory.** `IPlanCompiler` / `IPlanExecutor` registered in the scope are used as-is; the factory is consulted only when the direct service is absent.

⚙ **A Core-external compiler builds a graph with the public factories.**

```csharp
var graph = CompiledGraph.Create(plan, compileBindings);
var info = NodeCompileInfo.Create(order, inputNodes);
```

## Inspecting the plan and the engine graph

```csharp
using VeloxDev.WorkflowSystem;

if (graph.TryGetNodePlan(node, out var nodePlan)) { … }
var plan = graph.Plan;
var engine = ((IEngineGraphPlan)plan!).EngineGraph;
```

`CompiledOutline.Of(graph)` flattens the plan for a list view. The Agent toolkit exposes the same data through `CompileWorkflow` / `CompileNodeResult` (compile), `InspectPlan` (plan without recompiling) and `InspectEngineGraph` (dense engine ids).

## Checking a run

⚙ **Recompile after editing the graph.** The plan is a snapshot; `CompileAsync` refreshes it.

⚙ **Return the value from `ReceiveAsync` and let the engine dispatch.** `ReceiveCommand` and `BroadcastCommand` belong to the GUI path.

⚙ **Cancellation propagates unchanged** — a cancelled run surfaces as `Status = "Stopped"` with `Outcome = Cancelled`.

When a run ends early or a node seems to be skipped, read [references/pitfalls/execution.md](../pitfalls/execution.md).
