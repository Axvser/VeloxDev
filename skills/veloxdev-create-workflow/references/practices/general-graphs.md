# General graphs — PNFJ, SP, DAG, cyclic

`VeloxDev.Core`. `WorkflowEngine`, `WorkflowCompileRequest`, `WorkflowCompileOptions`, `GraphMode`, `IEngineGraphPlan`, `IGraphAnalyzer` and `IGraphTopology` are in `VeloxDev.WorkflowSystem`; `CompileRole`, `CompiledGraph`, `GraphPlan` and the runtime types are in `VeloxDev.Core.WorkflowSystem.CompilerEx`. Every graph shape compiles to the same `GraphPlan`: the properly-nested fork-join (PNFJ), series-parallel (SP), arbitrary DAG and cyclic graphs all run through the one plan executor.

## Choosing a mode

| Mode | Accepts | Use when |
|---|---|---|
| `Pnfj` | chains, routers, fan-out with one common join | ordinary flows |
| `SeriesParallel` | acyclic two-terminal SP, including crossed forks and shared joins | branch topology is not properly nested |
| `Dag` | any acyclic directed graph: multiple sources/sinks, cross edges, unequal paths | arbitrary dependency graphs |
| `Cyclic` | any directed graph; every cycle needs a guard or a finite iteration bound | loops, retries inside a region, token flow |

```csharp
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

var graphs = await WorkflowEngine.CompileAsync(new WorkflowCompileRequest
{
    Tree = tree,                      // or Nodes / Node
    Options = new WorkflowCompileOptions
    {
        RequestedMode = null,         // null = analyze and choose; or Pnfj / SeriesParallel / Dag / Cyclic
        MaxLoopIterations = 8,
    },
});
var graph = graphs[0];
Console.WriteLine(graph.Mode);           // the mode the plan was emitted for
Console.WriteLine(graph.Capabilities);
```

⚙ **`RequestedMode = null` analyzes the shape and emits the detected mode's plan.** A requested mode is validated, not guessed: `Pnfj` on a non-PNFJ graph is `GraphNotPnfj` / `UnsupportedGraphShape`; `Dag` on a cycle is `GraphContainsCycle`; an unguarded cycle is `UnboundedCycle`. The message names the offending edge.

## Inspect the plan

`CompiledGraph` carries `Mode`, `Capabilities` and `Plan` (a `GraphPlan`). There is no segment tree.

```csharp
if (graph.TryGetNodePlan(node, out var nodePlan))
{
    Console.WriteLine($"{nodePlan.Order} join={nodePlan.JoinPolicy} activation={nodePlan.Activation}");
}

var plan = graph.Plan!;
foreach (var edge in plan.Edges)
    Console.WriteLine($"{edge.Sender} -> {edge.Receiver} conditional={edge.IsConditional} key={edge.RouteKey}");
```

| Type | Carries |
|---|---|
| `GraphPlan` | nodes, edges, join policies, loop regions, iteration bounds, mode, capabilities |
| `PlanEdge` | sender/receiver, stable key, route key, conditional flag, runtime-validation flag, back-edge flag, owning loop region |
| `NodePlan` | order, join policy, activation subset, SCC, `LoopPath` (outermost → innermost), innermost / header region ids, sink flag |
| `LoopRegion` | header, body (descendants included), back edges owned by this region, `ParentId`, `Depth`, `MaxIterations`, loop policy, `Kind`, `Entries` |

⚙ **The engine graph is derived, not a second plan.** `((IEngineGraphPlan)plan).EngineGraph` is the immutable dense-id topology the executor schedules from: engine nodes (id, order, incoming/outgoing edge ids, slots, loop path), engine slots, engine edges and loop regions. It is rebuilt after deserialization and never written to a checkpoint. The Agent toolkit exposes it through `InspectEngineGraph`.

## Nested loops and loop policies

⚙ **Each cyclic SCC becomes a natural-loop forest.** `LoopForestBuilder` takes the back edges (`u → v` where `v` dominates `u`), groups them by header, closes each natural loop inside the SCC, and links each loop to the smallest loop whose body strictly contains it. One header is one region; `LoopRegion.Body` includes descendant loops, and `BackEdges` belong to exactly one region.

⚙ **Inner and outer counters are independent.** The executor drives regions recursively. A node runs only in its innermost region frame; preparing an outer iteration resets the whole subtree, so every child loop starts fresh per outer iteration. A back edge re-iterates only the region that owns it (`PlanEdge.LoopRegionId`), not the whole SCC. Outputs that leave every active region are stashed and delivered once when the outermost region exits.

⚙ **An irreducible SCC becomes one multi-entry region.** Loops that share or fail to cover the SCC compile to `LoopRegionKind.MultiEntry` with one `LoopEntry` per header; an SCC with no dominance back edge compiles to `LoopRegionKind.CyclicCluster`, with entries synthesized from its external entries. Each entry keeps its own iteration counter, body and guard, and the compiler warns with `LoopForestMultiEntry`. Only a structure with no representable entry at all is a `LoopForestIrreducible` compile error — there is no flat fallback.

### Join and loop policies

Join inference: `WaitAllActive` when any incoming edge is conditional or a back edge, a source may be inactive, or a source belongs to a cyclic component; otherwise `WaitAll`. `WaitAny` is never inferred — it must be explicit.

```csharp
partial void OnProvideJoinPolicy(EngineSignalContext c, CancellationToken ct,
    ref AsyncSignalResult<JoinPolicyKind?> result)
    => result = AsyncSignalResult<JoinPolicyKind?>.From(JoinPolicyKind.WaitAny);

partial void OnProvideLoopPolicy(EngineSignalContext c, CancellationToken ct,
    ref AsyncSignalResult<LoopPolicyOptions?> result)
    => result = AsyncSignalResult<LoopPolicyOptions?>.From(new LoopPolicyOptions
{
    Kind = LoopPolicyKind.FixedCount,
    MaxIterations = 8,
});
```

⚙ **Precedence.** Compile time: `WorkflowCompileOptions.JoinPolicyResolver` / `LoopPolicyResolver` → the node's free-mode signal → inference. Run time: `IJoinPolicy` / `ILoopPolicy` registered in the run scope override everything without recompiling; absent a host policy, the node's free-mode answer is used, then the plan's inferred policy.

⚙ **`WaitAll` never hangs.** A declared input that can no longer arrive fails the run with `DagDeadlock`; `WaitAllActive` ignores inactive inputs.

⚙ **A cycle needs a stop.** No conditional edge and no finite `MaxIterations` → `UnboundedCycle` at compile time; `WorkflowCompileOptions.MaxLoopIterations` (default **8**) fills regions that declare none. Runtime caps are `MaxIterationsPerNode`, `MaxTotalSteps` and `MaxTokensPerEdge` on `RuntimeContext.TokenOptions` (`TokenGraphOptions`); exhaustion fails with `GraphIterationLimitExceeded` or `TokenOverflow`.

## Node input at a join

- **Declared one input** → `NodeInput.Single` when an arrival arrived, `NodeInput.Empty` otherwise. `Empty.Value` throws; `Single.Value` is the arrival's payload.
- **Declared several inputs** → `NodeInput.Many` with `declaredCount = Incoming.Count`. It never collapses to `Single`, even when only one arrival is active; `Value` throws when `Count != 1`, so read `Arrivals` or use `TryGetNode` / `TryGetEdge`.
- **Entry node** → `NodeInput.Single(new InputArrival(value: Seed))` even when the seed is null. A null seed is a null payload, not an empty input.
- **Plan arrivals** carry `Source` / `EdgeId` / `EdgeKey` / `Token` / `Iteration` / `IsBackEdge`; `Input.Activation` carries the compile-time conditional-edge mask.

⚙ **A node sees only what was activated.** An unselected branch produces no input and emits `NodeSkipped`; it does not deadlock `WaitAllActive`.

## Checkpoint and redirect

The checkpoint shape, exactly-once resume, redirect target classification and the at-least-once effect contract are in [execution.md — Checkpoint and resume](execution.md#checkpoint-and-resume) and [execution.md — Redirects](execution.md#redirects). Shape-specific rule: a checkpoint is compared to the graph by mode and edge fingerprint; changing edges or mode is refused before the session is touched.

⚙ **A serialized plan snapshot is topology-only.** With `CompiledGraphEx.SerializeCompiledGraph(includeTree: false)` (the default), plan-edge slot references are excluded; restore supplies only what the document carried, and re-wiring `RuntimeValidateEdge` slot pairs needs them back.

## Replace the engine parts

The seam table, the direct-registration rule and the public `CompiledGraph.Create` factory are in [execution.md — Replace the engine parts](execution.md#replace-the-engine-parts).

⚙ **The analyzer only sees public contracts.** `IGraphAnalyzer.Analyze(IGraphTopology, WorkflowCompileOptions?)` gets a read-only topology; a custom analyzer returns a `GraphAnalysis` whose `Mode` is `Pnfj`, `SeriesParallel`, `Dag` or `Cyclic`, and the compiler follows it.
