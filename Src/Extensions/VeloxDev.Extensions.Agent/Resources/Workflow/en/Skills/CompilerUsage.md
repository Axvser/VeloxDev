---
name: compiler-usage
description: Drive the workflow compiler — CompileWorkflow (Root) vs CompileNodeResult (Terminal cone), InspectPlan / InspectEngineGraph / GetCompileStatus, RunCompiledWorkflow vs GetNodeResult vs ExecuteNode, one plan for every mode, static/dynamic routing, join/loop policies, recover when the target was NOT reached
---

## Skill: Compiler & Compile-Time Routing

WorkflowSystem compiles a sub-graph into one `GraphPlan` — nodes, node plans, edges and loop regions — for every mode: `Pnfj`, `SeriesParallel`, `Dag`, and `Cyclic`. The compile tools return that same view.

Every compile call names one node and a role:

- **Root** — the node is the start/entry (e.g. a controller); compile its reachable sub-graph downstream.
- **Terminal** — the node is the result you want; compile only its ancestor cone (upstream producers traced backward along `Sources`), starting automatically from the cone's entry frontier. No controller/start node is required.

### Three execution entries — do not confuse them

| Entry | Tool | What it drives |
|---|---|---|
| **Node-level** | `ExecuteNode` / `ExecuteNodes` | One node (`ReceiveAsync` through `ReceiveCommand`); the node's own receive logic decides whether anything goes downstream. |
| **Chain-level (Root)** | `RunCompiledWorkflow(nodeIndex)` | The whole compiled plan from a start/entry node; the engine selects edges, handles redirects, and owns downstream dispatch. |
| **Result-level (Terminal)** | `GetNodeResult(nodeIndex)` | Only the queried node's ancestor cone, from its entry frontier; the queried node's output becomes the result. Router branch selection stays real. |

Plan-only equivalents: `CompileWorkflow(nodeIndex)` compiles a Root plan; `CompileNodeResult(nodeIndex)` compiles a Terminal plan. `InspectPlan` reads the last compiled plan; `InspectEngineGraph` exposes the executor-facing dense engine ids.

Choose `RunCompiledWorkflow` for "run the workflow / execute the whole chain"; `GetNodeResult` for one node's value without running from a controller; `ExecuteNode` only to drive one node's logic in isolation.

### Compile options

| Argument | Meaning |
|---|---|
| `role` (`CompileWorkflow` only) | `Root` (default) or `Terminal`. |
| `mode` | `Auto` (default) analyzes the graph; `Pnfj`, `SeriesParallel`, `Dag`, or `Cyclic` requests one. An unsupported request is a compile error, never a silent downgrade. |
| `maxLoopIterations` | Cap for loop regions that declare none. Default 8. |
| `allowUnboundedCycles` | When `true`, a cycle with no finite bound compiles instead of failing. |

### Terminal (result) semantics — routers are not bypassed

Terminal compile is consistent with forward semantics: a router on the target's cone keeps its real branch selection, and only the branch leading into the cone is present in the plan.

- If the router's actual decision picks the branch leading to the target, the target runs and its output is returned.
- If the router selects a sibling branch at runtime, the target is not reached. `GetNodeResult` returns an error envelope whose `message` names the target (`... was NOT reached ... No result was produced.`). Never treat another branch's payload as this node's result.

To get a value for such a node, point the router at the branch that leads to it (via `PatchNodeProperties` or `SetEnumSlotCollection`) and retry `GetNodeResult`; or ask for a node on the branch the router actually selects.

A cyclic ancestor cone is rejected with `UnsupportedCompileRole` — there is no finite forward decomposition ending at the target. Compile the cycle with `CompileWorkflow` in `Root`, or remove the cycle from the target's ancestors.

### Compile identity

Compile identity is the plan's global `Order` (0-based), plus `InputNodes` when the node is a join. A node compiled out by a static branch is absent from the plan, not marked. Query the orders with `GetCompileStatus` (no recompilation).

### Routing, joins, and loops

- **Static vs dynamic routing** is decided by whether the router answers a route key at compile time: a non-null key is locked into the plan; no key leaves the branches conditional and re-resolved at runtime. A router that resolves at compile time becomes static.
- **Policy precedence**: host compile options → the node's free-mode signal → inference; runtime host join/loop policies override without recompiling.
- `WaitAny` is never inferred — it must be explicit.
- A cycle needs a stop: a conditional edge or a finite `MaxIterations` (default 8); otherwise compile fails with `UnboundedCycle`.
- Runtime caps are `MaxIterationsPerNode`, `MaxTotalSteps`, and `MaxTokensPerEdge`; exhaustion fails with `GraphIterationLimitExceeded` or `TokenOverflow`.
- Node-level compensation: a node whose component or helper supports compensation is registered after a `Completed`/`Failed` drive and compensated on redirect reset or a failed/cancelled run.

### How to operate

1. **Compile first** — call `CompileWorkflow(startNodeIndex, role, mode, maxLoopIterations)` from the controller/entry node. Read `mode`, `capabilities`, `nodePlans`, and `nodeOrders`. For a single node's result plan use `CompileNodeResult(nodeIndex)`.
2. **Inspect without recompiling** — `InspectPlan` for the last plan; `InspectEngineGraph` for executor-facing engine ids.
3. **Respect the plan** — a node absent from the plan is not driven. Do not invent order numbers.
4. **Run the whole chain** — call `RunCompiledWorkflow(nodeIndex)` and read `runStatus`, `outcome`, `logs`, `data`, and `endedWithError`.
5. **Get one node's result** — call `GetNodeResult(nodeIndex)`. If it reports the node was NOT reached, follow the recovery above instead of fabricating a value.
6. **Runtime session** — during a compiled run every node receives an `IRuntimeContext` (run id / logs / shared variables / execution position) as its `ReceiveAsync` argument. Shared variables use `Set(key, value)` and `TryGet(key, ...)`.

### Long, holdable, or recoverable runs

`RunCompiledWorkflow` and `GetNodeResult` wait for the run to end. Use the handle form when a run may be long or must be held:

1. **Start** — `StartCompiledWorkflow(nodeIndex, seed?)` returns a handle immediately.
2. **Poll** — `GetCompiledRunStatus(handle)`; a final `data` over `maxDataChars` is paged, so pass `nextOffset` back as `dataOffset` until it is null and concatenate `chunk`. `ListCompiledRuns` finds a lost handle.
3. **Hold or end** — `PauseCompiledRun` / `ResumeCompiledRun` / `StopCompiledRun`.
4. **Continue after a checkpoint** — `ContinueCompiledWorkflow(...)`; nodes recorded as done are not driven again.
5. **Retire** — `ClearFinishedRuns` releases finished handles; running handles are untouched.

The waiting entries (`RunCompiledWorkflow`, `GetNodeResult`, `ExecuteNode`, `ExecuteNodes`, `BroadcastNode`, `ReverseBroadcastNode`) accept `timeoutMs`. A timed-out call returns an error; work already done is not rolled back, so check what ran before continuing.

> Prefer `InspectPlan` / `GetCompileStatus` over recompiling when you only need the current plan or identity. Use `RunCompiledWorkflow` for a whole chain and `GetNodeResult` for a single node's value unless you deliberately want to drive one node in isolation.
