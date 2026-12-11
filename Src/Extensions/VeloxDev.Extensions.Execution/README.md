# VeloxDev.Extensions.Execution

> Execution and persistence extensions for [VeloxDev.Core](https://www.nuget.org/packages/VeloxDev.Core). No AI dependencies.

## What's inside

| Type | Purpose |
|---|---|
| `CheckpointEx` / `FileCheckpointStore` | Atomic, file-backed `IExecutionCheckpointStore` with RunId sidecars and cross-process locking |
| `IdempotencyLedger` | Optional durable ledger for effect-level exactly-once with `IIdempotentTaskContext.CurrentIdempotencyKey` |
| `CompiledGraphEx` | Serializes a `CompiledGraph` as its own document (snapshot or re-mountable) |
| `FileTransactionStore` | Durable `ITransactionStore` for two-phase transactions: one file per attempt, atomic replace, per-run recovery lease |
| `WorkflowSnapshotEx` | One versioned snapshot schema for an executable graph (`CaptureEngine`) or an editable tree (`CaptureFull`), with typed restore through `IComponentFactory` |

The engine remains at-least-once. A node gets effect-level exactly-once only when it actually uses `IdempotencyLedger` or enlists an `IEnlistableResource` in a two-phase transaction; the ledger assumes one writer per path, and 2PC covers only explicitly enlisted resources.

## Snapshots

```csharp
var engineSnapshot = graph.CaptureEngine(checkpoint);          // headless
var fullSnapshot = tree.CaptureFull(graph, checkpoint);        // editable
var json = fullSnapshot.Serialize();

var restored = WorkflowSnapshotEx.Deserialize(json)!
    .Restore(new DefaultComponentFactory());
await new RuntimeEngine().RunAsync(restored.Graph!, session, ct, restored.Checkpoint);
```

`Engine` scope writes the plan-referenced nodes/slots, their topology-free state, the plan and the checkpoint; `Full` adds every node, slot, link and the tree (anchors, sizes, layout). The engine graph is derived on restore, helper state is never written, and a type key only activates through the archive registry / DI factory — never `Type.GetType` or `Activator`. Restore is atomic and rejects a future schema version.

## Two-phase transactions

```csharp
public async Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
{
    WorkflowTransaction.Enlist(chargeResource);   // Prepare/Commit/Rollback
    return await ChargeAsync(ct);
}
```

Register `ITransactionStore` (a `FileTransactionStore`) and `TransactionOptions { Enabled = true }` in the run scope. `Committing` is the durable decision point: recovery commits it and merges a `Completed` record with `Published = false`, so the node is not driven twice and its output is republished once.

## Checkpoint

```csharp
var store = new FileCheckpointStore("run.checkpoint");
var engine = new RuntimeEngine();
await engine.RunAsync(graph, context, ct, resumeFrom: await store.LoadAsync(ct));
```

Use the same store on the context (`context.CheckpointStore = store`) for periodic saves and crash recovery.

## Effect ledger

```csharp
if (context is IIdempotentTaskContext idem && ledger.TryBegin(idem.CurrentIdempotencyKey!))
{
    await ApplySideEffectAsync();
    ledger.MarkCompleted(idem.CurrentIdempotencyKey!);
}
```

`TryBegin` rejects a concurrent duplicate; `Abandon` releases a key whose effect failed. `IsCompleted` is the read-only check.
