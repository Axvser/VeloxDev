# Pitfalls — compiled execution

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [execution.md](../practices/execution.md).

## A node produces nothing during a compiled run

**Symptom:** the run completes, but a node's output is `null` or the downstream node never runs.

**Cause:** one of four things — a custom or corrupted `INodeComponent` whose `GetHelper()` returns `null`, `ReceiveAsync` was not overridden (the base returns `null`), the edge signals (`OnCompileValidateEdge` / `OnRuntimeValidateEdge`) rejected the edge, or the node was compiled out because its slot topology did not reach it. The engine drives nodes itself; a node's own `BroadcastAsync` does nothing during a compiled run.

**Fix:** check `node.GetHelper()`; return the value from `ReceiveAsync`; make the edge partial answer `true` for a live edge; inspect the plan `CompileAsync` returned for the node.

## A fan-out branch sees another branch's data, or a sibling overwrites it

**Symptom:** two branches write the same payload, or one branch reads a value it did not produce.

**Cause:** treating the run as one shared `Result`. A fan-out gives each branch its own `BranchRuntimeContext`: `Input`, `Result`, `Seed`, redirect state and report level are branch-private. The shared parts are identity, logs, the blackboard and the output table.

**Fix:** the branch's `Result` is its chained payload; read a join from `context.Input` (`TryGetNode` or `Arrivals`). Use the blackboard (`Set` / `TryGet`) only for genuinely shared values, and remember the engine interleaves branches at await points.

## A branch's redirect state leaks into a sibling

**Symptom:** one branch's `Error` or redirect request changes another branch's outcome.

**Cause:** the code reached the shared session instead of the branch facade, or it cached the context across an await in a way that crossed branches.

**Fix:** use the `IRuntimeContext` handed to `ReceiveAsync` / `OnRuntimeValidateEdge` for that drive. The branch facade forwards identity/logs/blackboard and keeps redirect state private.

## Assuming fan-out branches run to completion in source order

**Symptom:** a branch reads state written by a later branch, or a test that passed sequentially now races.

**Cause:** fan-out is concurrent. The executor drives one ready batch with interleaved asynchronous branches; they interleave at await points. In the default `Inline` threading it is not thread-parallel (no `Task.Run`), but it is not sequential either; with `ExecutionThreading.ThreadPool` the node bodies additionally run on pool threads.

**Fix:** do not depend on cross-branch ordering. For a join, wait for the group; for determinism, rely on the documented policies — logs in real time, redirect winner by branch order, final `Result` from the last branch. `IRuntimeServices.MaxParallelBranches` (or `WorkflowRunOptions.MaxParallelBranches`) caps a group.

## A fan-out saturates the UI thread

**Symptom:** many branches make the host unresponsive.

**Cause:** in the default `Inline` threading, asynchronous concurrency does not create threads. CPU-bound branches time-share the caller's synchronization context; a large group can monopolize it.

**Fix:** keep branch bodies I/O-shaped and await; cap the group with `MaxParallelBranches`; move CPU work out of the branch body, or opt the run into `ExecutionThreading.ThreadPool` (`WorkflowRunOptions.Threading`) so node bodies leave the UI thread.

## A join receives a single value instead of a join input

**Symptom:** `context.Input.IsJoin` is false and `Input.Value` is one branch's output, or `Input.TryGetNode` finds no arrival for a source.

**Cause:** the node has at most one incoming edge in the compiled plan, so the executor built `NodeInput.Single`; when `INodeDriver.DriveAsync` is called directly with a `NodePlan`, a `NodePlan.InputNodes` list of at most one entry gives the same shape.

**Fix:** wire a second incoming edge (or a second distinct source) and recompile. A declared join keeps `IsJoin == true` even when only one source delivered; read `Arrivals` / `Count` instead of assuming `Value`.

## A reverse query reports a value but `TargetReached` is false

**Symptom:** `session.Result` is non-null, but the target was never driven.

**Cause:** the last node that did run left its value in `Result`; a router on the cone selected a sibling branch.

**Fix:** treat `TargetReached` as the only reliable reverse-probe signal. Point the router at the branch that leads to the target and recompile.

## A redirect never happens

**Symptom:** `ResolveRedirectAsync` returns a target, but the run carries on as if nothing happened.

**Cause:** the node did not answer `ResolveRedirect`; the returned node has no compiled plan entry (outside the plan or statically pruned); or the 50-redirect cap was hit and the run threw.

**Fix:** implement `OnResolveRedirect` (or `INodeFreeMode.ResolveRedirectAsync`); return any node that has a compiled plan entry — the executor classifies acyclic, upward, downward, sideways, escape and out-of-loop targets, resets the target's forward cone plus the restart region's subtree, and re-enters a loop target at its region header. Read the rejection log line when the target had no plan entry.

## A warning stops the run, or an error does not

**Symptom:** the run ends on a `Warn`, or continues after an `Error`.

**Cause:** `Warn` is a note and continues; `Error` is a stop unless the node answers `ResolveRedirect`, which then places the run. An uncaught exception takes the `Error` path.

**Fix:** use `Warn` for "this branch has nothing to do"; use `Error` only for a failure no downstream can bypass; implement `OnResolveRedirect` when the node can route around it.

## A run does not see a graph edit

**Symptom:** a node added after compilation never runs.

**Cause:** the plan is a snapshot. `CompileAsync` produced it once; the engine drives the plan.

**Fix:** recompile after structural edits. For a live editor, recompile at the same point the GUI would.

## A retry repeats an external effect

**Symptom:** a retried or resumed node charges a card, appends a row or sends a message twice.

**Cause:** the engine is at-least-once for effects; a retry, redirect, or resumed run can drive the same logical node again. A plan resume does not redrive a `Completed` record, but an effect performed before the checkpoint write is not covered by that guarantee.

**Fix:** read `IIdempotentTaskContext.CurrentIdempotencyKey` and pass it through an `IdempotencyLedger` (`TryBegin` / `MarkCompleted` / `Abandon`; both types in `VeloxDev.Core.WorkflowSystem.CompilerEx`). The compiled pipeline assigns `RunId:Order:Iteration:PassEpoch`; the two-part `RunId:Order` form is only what a direct `INodeDriver.DriveAsync(..., plan: null)` call uses. The key is stable across retries and resume. Only effects that use it get effect-level exactly-once.

## A timed-out node keeps running

**Symptom:** the run reports `TimedOut`, but the node's side effect lands after the run has moved on.

**Cause:** a node that ignores the cancellation token is not force-killed; the engine stops waiting and observes the abandoned task.

**Fix:** honor the token in `ReceiveAsync`; use `NodeTimeoutPolicy` for the nodes whose work can hang; make effects idempotent so a late completion is harmless.

## Two workers overwrite each other's checkpoint

**Symptom:** a resumed run starts at the wrong place or a save throws after another process wrote the file.

**Cause:** two stores without a shared run identity or lock.

**Fix:** construct `FileCheckpointStore` (in `VeloxDev.Serialization`) with the same `runId` on every worker and let its `.lock` serialize access; a checkpoint from another run is refused, and the sidecar records the owner.

## A terminal compile throws `UnsupportedCompileRole`

**Symptom:** `CompileAsync(node, CompileRole.Terminal)` fails before the run.

**Cause:** the ancestor cone is cyclic, so there is no finite forward decomposition that ends at the target.

**Fix:** compile the cycle with `CompileRole.Root`, or remove the cycle from the target's ancestors.

## A snapshot restore creates the wrong type (or an arbitrary one)

**Symptom:** restore fails with `WorkflowSnapshotException(UnknownComponentType)` / `UnknownHelperType`, or a security review asks where the type comes from.

**Cause:** the document named a type key this build never registered, or the host expected JSON type names to activate CLR types.

**Fix:** type keys are archive wire names, never `Type.GetType` input. Provide the components through `IComponentFactory` (or register them in the container for `DefaultComponentFactory`); for an untrusted document pass `SnapshotRestoreOptions.AllowedTypeKeys`. A helper key must resolve the same way.

## A full snapshot restores, but editing or a helper's state is missing

**Symptom:** the restored tree cannot undo, or a helper lost configuration that was set at capture time.

**Cause:** this is by design. Full restore writes collections directly, so the undo stack starts empty; no helper state is serialized.

**Fix:** call `tree.Services(provider)` after restoring if the helpers need graph/run scopes. Rebuild helper configuration in `Install` / its constructor, or register the configured helper in the container. Do not expect helper fields to round-trip.

## A 2PC transaction rolls back after the commit decision

**Symptom:** an effect is committed, then a later failure or recovery rolls it back again.

**Cause:** calling `RollbackAsync` on a record in `Committing` or `Committed`. The durable decision point has already been written.

**Fix:** roll back only before `Committing`; after it, retry `CommitAsync`. Post-commit reversal is `ICompensator`, using the `TransactionId` on the compensation record.

## An external effect still repeats despite 2PC being enabled

**Symptom:** a retry or resumed run performs the effect twice.

**Cause:** the effect was not enlisted, or the resource's methods are not idempotent. 2PC covers only what the node explicitly passes to `WorkflowTransaction.Enlist`; the engine does not scan helpers.

**Fix:** enlist the resource and make prepare/commit/rollback idempotent. Effects outside the enlisted set keep the ordinary at-least-once contract.

## A thread-pooled node updates the UI from the wrong thread

**Symptom:** platform binding exceptions or stale visuals after opting into `ExecutionThreading.ThreadPool`.

**Cause:** the node body really runs on a pool thread with no synchronization context.

**Fix:** keep UI work out of `ReceiveAsync` when the run opts in, or marshal it yourself. The framework only guarantees that its own seams return to the host context; it does not inspect or mark node bodies.
