# VeloxDev.Extensions.Execution

> Execution and persistence extensions for [VeloxDev.Core](https://www.nuget.org/packages/VeloxDev.Core). No AI dependencies.

## What's inside

| Type | Purpose |
|---|---|
| `CheckpointEx` / `FileCheckpointStore` | Atomic, file-backed `IExecutionCheckpointStore` with RunId sidecars and cross-process locking |
| `IdempotencyLedger` | Optional durable ledger for effect-level exactly-once with `IIdempotentTaskContext.CurrentIdempotencyKey` |
| `CompiledGraphEx` | Serializes a `CompiledGraph` as its own document (snapshot or re-mountable) |

The engine remains at-least-once. A node gets effect-level exactly-once only when it actually uses `IdempotencyLedger`; the ledger assumes one writer per path and has no cross-process file lock.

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
