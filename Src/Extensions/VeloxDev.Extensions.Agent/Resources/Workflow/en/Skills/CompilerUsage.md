---
name: compiler-usage
description: Drive the workflow compiler — CompileWorkflow (Root) vs CompileNodeResult (Terminal cone), InspectPlan / InspectEngineGraph / GetCompileStatus, RunCompiledWorkflow vs GetNodeResult vs ExecuteNode, one plan for every mode, static/dynamic routing, join/loop policies, recover when the target was NOT reached
---

## 🧭 Skill: Compiler & Compile-Time Routing

The WorkflowSystem compiles a sub-graph into **one plan** — a `GraphPlan` of nodes, node plans, edges and loop regions — for every mode: `Pnfj`, `SeriesParallel`, `Dag` and `Cyclic`. There is no second, structured pipeline. The compile tools give you the same view the compiler produces.

Every compile call names one node and a role for it:

- **Root** — the node is the start/entry (e.g. a controller); compile its reachable sub-graph downstream.
- **Terminal** — the node is the result you want; compile only its **ancestor cone** (the upstream producers feeding it, traced backward along `Sources`), starting automatically from the cone's own entry frontier — no controller/start node required.

### ⚠ Three execution entries — do not confuse them

| Entry | Tool | What it drives | Semantics |
|---|---|---|---|
| **Node-level** | `ExecuteNode` / `ExecuteNodes` | One node (its own `ReceiveAsync` via `ReceiveCommand`) | `EXEC`/`RECV`; the node's own receive logic decides whether anything goes downstream. |
| **Chain-level (Root)** | `RunCompiledWorkflow(nodeIndex)` | The whole compiled plan from a start/entry node | Injects an `IRuntimeContext` session, selects edges, handles redirects; the engine owns downstream dispatch (no auto-broadcast). |
| **Result-level (Terminal)** | `GetNodeResult(nodeIndex)` | Only the node's ancestor cone, from its entry frontier | Compiles the cone and runs it so the queried node's own output becomes the result. Router branch selection stays REAL (see below). |

Plan (read-only) equivalents: `CompileWorkflow(nodeIndex)` compiles a **Root** plan; `CompileNodeResult(nodeIndex)` compiles a **Terminal** plan. Use `InspectPlan` for the last compiled plan and `InspectEngineGraph` for the executor-facing engine ids.

Choose `RunCompiledWorkflow` when the task is "run the workflow / execute the whole chain". Choose `GetNodeResult` when you need **one node's value** without running from a controller. Choose `ExecuteNode` only when you need to poke exactly one node's logic in isolation.

### Compile options

| Argument | Meaning |
|---|---|
| `role` (`CompileWorkflow` only) | `Root` (default) or `Terminal`. |
| `mode` | `Auto` (default) analyzes the graph; `Pnfj`, `SeriesParallel`, `Dag` or `Cyclic` requests one. A request the graph cannot honor is a compile error, never a silent downgrade. |
| `maxLoopIterations` | Cap for loop regions that declare none. Default **8**; pass more only when a loop legitimately needs it. |
| `allowUnboundedCycles` | When `true`, a cycle with no finite bound compiles instead of failing. |

The returned entry carries `mode`, `capabilities`, `nodes`, `nodePlans` (order, join policy, activation mask, SCC, loop path / region ids), `edges` (keys, conditional / back-edge / validation flags, route keys) and `loops` (body, back edges, entries, policy). `nodeOrders` maps each compiled node to its `Order`.

### Terminal (result) semantics — routers are NOT bypassed

Terminal compile is **consistent with forward semantics**: a router on the target's cone keeps its real branch selection, and only the branch that leads into the cone is present in the plan (sibling branches are simply absent).

- If the router's actual decision picks the branch that leads to the target → the target runs and its output is returned (`targetReached: true`).
- If the router decides on a **sibling branch** at runtime → the target is **not reached**. `GetNodeResult` returns `status: error` whose `message` names the target (… `was NOT reached` … `No result was produced.`). **Never treat another branch's final payload as this node's result** — no value is fabricated.

To get a value for such a node:

1. Point the router at the branch that leads to it first — set its selection via `PatchNodeProperties` or `SetEnumSlotCollection` — then retry `GetNodeResult`.
2. Alternatively, ask for a node that sits on the branch the router actually selects.

Other Terminal notes:

- A cyclic ancestor cone is rejected with `UnsupportedCompileRole` — there is no finite forward decomposition that ends at the target. Compile the cycle with `CompileWorkflow` (Root), or remove the cycle from the target's ancestors.

### Compile identity

Compile identity belongs to the compiled graph, not the node: `CompiledGraph.TryGetCompileInfo(node)` reports it for every compiled node, whether or not the node implements anything. A node that wants it during compilation receives an `ICompileContext` snapshot through the `NodeCompiled` observation; it is a notification for display — the engine never reads it back.

| Member | Meaning |
|---|---|
| `Order` | the plan's global drive order (0-based). |
| `InputNodes` | the distinct upstream nodes when the node is a join; `null` otherwise. |

Compile identity is the plan's `Order` plus `InputNodes` on a join. There is no in-chain index, no sub-graph offset and no stop marker. A node compiled out by a static branch is absent from the plan, not marked.

Query the orders with `GetCompileStatus` (returns `{i, id, t, order}` per compiled node, no recompile).

### Routing modes (static vs dynamic)

The compiler decides between static and dynamic **solely** from the `CompileResolveRouteKey` answer:

- A non-null answer → **Static**: the key is locked into `PlanEdge.RouteKey`; only the matching edge is active.
- `null` → **Dynamic**: every branch stays conditional; the executor re-resolves the key from the session payload at runtime.

`RouterCompileMode` (`Static` / `Dynamic`) is a label for you and the node's own code; the compiler does not read it. A dynamic router that answers at compile time becomes static — check the node's `OnCompileResolveRouteKey` if the behaviour surprises you.

### Join and loop policies

Precedence at compile time: `WorkflowCompileOptions.JoinPolicyResolver` / `LoopPolicyResolver` → the node's free-mode signal (`OnProvideJoinPolicy` / `OnProvideLoopPolicy`) → inference. At run time a host `IJoinPolicy` / `ILoopPolicy` in the run scope overrides without recompiling; otherwise the node's free-mode answer applies, then the plan's inferred policy.

- `WaitAny` is never inferred — it must be explicit.
- A cycle needs a stop: a conditional edge or a finite `MaxIterations` (default 8). Otherwise compile fails with `UnboundedCycle`.
- Runtime caps are `MaxIterationsPerNode`, `MaxTotalSteps`, `MaxTokensPerEdge`; exhaustion fails with `GraphIterationLimitExceeded` or `TokenOverflow`.
- Node-level compensation: a `Completed`/`Failed` drive of a node whose component or helper implements `ICompensator` is registered and compensated on a redirect reset or a failed/cancelled run. The host `IExecutionCompensation` remains a whole-run callback.

### How to operate

1. **Compile first** — call `CompileWorkflow(nodeIndex, role, mode, maxLoopIterations)` from the controller/entry node. Read `mode`, `capabilities`, `nodePlans` and `nodeOrders` to understand the plan. For a single node's result plan use `CompileNodeResult(nodeIndex)`.
2. **Inspect without recompiling** — `InspectPlan` returns the last plan (node plans, edges, loop regions); `InspectEngineGraph` returns the engine nodes/slots/edges/regions with dense engine ids (node id = index in `nodes`).
3. **Respect the plan** — a node absent from the plan is not driven. Do not invent order numbers.
4. **Run the whole chain** — call `RunCompiledWorkflow(nodeIndex)` to execute the compiled plan end-to-end (the demo's Run path). Read `runStatus` (`Completed` / `Stopped`), `outcome` (`Completed` / `Cancelled` / `Failed` — the precise reading), `logs`, `data` and `endedWithError`.
5. **Get one node's result** — call `GetNodeResult(nodeIndex)` to compute just that node from its ancestor cone. If it returns an error saying the node was NOT reached, the router selected a different branch (see above) — do not fabricate, follow the recovery steps instead.
6. **Runtime session** — during a compiled run every node receives an `IRuntimeContext` session (run id / logs / shared variables / execution position) as its `ReceiveAsync` argument. Shared variables are written with `Set(key, value)` and read with `TryGet(key, ...)`.

### Long, holdable or recoverable runs

`RunCompiledWorkflow` and `GetNodeResult` wait for the run to end. When the run may be long, may need holding, or you have other work to do meanwhile, use the handle form instead:

1. **Start** — `StartCompiledWorkflow(nodeIndex, seed?)` returns a handle at once; the run keeps going on the host's thread.
2. **Poll** — `GetCompiledRunStatus(handle)` reports `isRunning`, `runStatus`, `outcome` (`Completed` / `Cancelled` / `Failed` — the precise reading, since `runStatus` shares `Stopped` between failure and cancellation), `isPaused`, attempts, failures, final data and the log tail. A final `data` over `maxDataChars` is paged as `{status:'truncated', dataOffset, maxChars, totalLength, hash, chunk, nextOffset}`: pass `nextOffset` back as `dataOffset` until it is null, then concatenate `chunk`. A finished run is retired only after its last chunk is delivered. `ListCompiledRuns` finds a handle you lost.
3. **Hold or end** — `PauseCompiledRun` / `ResumeCompiledRun` / `StopCompiledRun`.
4. **Continue after a checkpoint** — `ContinueCompiledWorkflow(...)` carries on from the saved checkpoint: nodes it records as done are not driven again.
5. **Retire** — `ClearFinishedRuns` releases finished handles; running ones are left alone.

The waiting entries — `RunCompiledWorkflow`, `GetNodeResult`, `ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode` — accept `timeoutMs`. Use it instead of letting a stuck node hold the turn. A timed-out call returns an error; work already done is not rolled back, so check what ran before continuing.

> Prefer `InspectPlan` / `GetCompileStatus` (cheap, no recompile) over re-running the compile tools once you only need the current plan or identity. To execute: use `RunCompiledWorkflow` for a whole chain, `GetNodeResult` for a single node's value — not `ExecuteNode` — unless you genuinely intend to poke a single node.
