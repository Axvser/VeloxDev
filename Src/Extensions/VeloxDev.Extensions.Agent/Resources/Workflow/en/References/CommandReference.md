## ⚠️ Command-First Rule

**Structural mutations go through the framework's command/undo pipeline.** Do NOT call Helper methods directly or set command-backed properties via reflection. The pipeline dispatches on the UI thread and synchronizes the view; it feeds the undo stack only for operations that record history — position, size and channel writes do not. Bypassing the tools causes invisible changes. A custom property with no backing command is the one exception — `PatchNodeProperties` / `PatchComponentById` write it directly.

| Operation | Tool | Command Used |
|---|---|---|
| Move node | MoveNode | MoveCommand |
| Position node | SetNodePosition | SetAnchorCommand |
| Resize node | ResizeNode | SetSizeCommand |
| Create node | CreateNode | Tree.CreateNodeCommand |
| Create slot | CreateSlotOnNode | Node.CreateSlotCommand |
| Connect (preferred) | **ConnectByProperty** | Tree.Send/ReceiveConnectionCommand |
| Connect (by index) | ConnectSlots | Tree.Send/ReceiveConnectionCommand (⚠️ indices unstable — see below) |
| Connect (by ID) | ConnectSlotsById | Tree.Send/ReceiveConnectionCommand (⚠️ IDs stale after SlotEnumerator reconfig) |
| Disconnect | DisconnectSlots | Link.DeleteCommand |
| Delete node | DeleteNode | Node.DeleteCommand |
| Delete slot | DeleteSlot | Slot.DeleteCommand |
| Broadcast | BroadcastNode | Node.BroadcastCommand |
| Execute node | ExecuteNode | Node.ReceiveCommand (ITaskContext) |
| Any other | ExecuteCommandOnNode / ExecuteCommandById | Resolved by name |
| Patch custom props | PatchNodeProperties / PatchComponentById | Direct (non-command props only) |
| Add slot to collection | AddSlotToCollection | Node.CreateSlotCommand |
| Remove slot from collection | RemoveSlotFromCollection | Slot.DeleteCommand |
| Set enum on slot collection | SetEnumSlotCollection | SlotEnumerator.SetSelector (rebuilds branches as one undoable step) |
| Find nodes by filter | FindNodes | Introspection (no mutation) |
| Resolve slot ID by property | ResolveSlotId | Introspection (no mutation) |
| **Full graph snapshot** | **GetFullTopology** | All nodes + slots + connections in one call |
| **Mark workflow dirty** | **MarkDirty** | TreeHelper.MarkDirty |
| **Reverse broadcast** | **ReverseBroadcastNode** | Node.ReverseBroadcastCommand |
| **Search downstream** | **SearchForward** | BFS via SearchForwardNodes extension |
| **Search upstream** | **SearchReverse** | BFS via SearchReverseNodes extension |
| **Search both directions** | **SearchAllRelative** | BFS via SearchAllRelativeNodes extension |
| **Check connectivity** | **IsConnected** | Transitive reachability check |
| **Find path** | **FindPath** | Shortest forward path between two nodes |
| Disconnect by IDs | DisconnectSlotsById | Link.DeleteCommand |
| Set slot channel | SetSlotChannel | Slot.SetChannelCommand |
| Inspect link | GetLinkDetail | Introspection (no mutation) |
| Execute node (many) | ExecuteNodes | Node.ReceiveCommand × N |
| Compile plan (Root / Terminal) | CompileWorkflow / CompileNodeResult | WorkflowEngine.CompileAsync (one GraphPlan per mode) |
| Inspect the last plan | InspectPlan | Plan nodes / node plans / edges / loop regions (no recompile) |
| Inspect the engine graph | InspectEngineGraph | Dense engine nodes / slots / edges / regions |
| Compile identity | GetCompileStatus | Per-node Order (no recompile) |
| Run compiled chain | RunCompiledWorkflow | WorkflowEngine + RuntimeEngine (Root role) |
| Run a single node's result (Terminal) | GetNodeResult | WorkflowEngine + RuntimeEngine (Terminal role) |
| Node statistics | GetNodeStatistics | In/out degree, connected nodes |
| List creatable types | ListCreatableTypes | Discover available node/slot types |
| Validate workflow | ValidateWorkflow | Check for issues (zero size, isolated nodes) |

## Context Hierarchy

Node execution has one terminal path: **`INodeHelper.ReceiveAsync(ITaskContext, ct) → Task<object?>`**. A direct invoke enters through **`Node.ReceiveCommand`**; the compiled engine calls `Helper.ReceiveAsync` itself (it does not dispatch `ReceiveCommand`).

- `IAccessContext` — a dataflow access (edge): `IsCompilePhase` (true = compile-time static check, false = runtime real-time), `Sender` / `Receiver`, `Value`; the parameter of the `CompileValidateEdge` / `RuntimeValidateEdge` signals.
- `ITaskContext` — what `ReceiveAsync` receives: `Input` (`NodeInput`; read-only here, written through `IInputSettable`), `Attempt`, `CurrentOrder`, `Status`, plus `Sender` / `Receiver`. To actively invoke a node, construct it — e.g. `ExecuteNode`'s `parameter` becomes the single input arrival (`NodeInput.Single(new InputArrival(value: parameter))`).
- `IRuntimeContext` — compiler runtime session (UID / logs / shared variables / status / redirect state); the concrete `RuntimeContext` adds `Seed` (host entry) and `Result` (current/final payload); it is the `ReceiveAsync` argument during compiled runs.
- `ICompileContext` — compile-time identity (`Order`, `InputNodes`); the `NodeCompiled` observation carries an optional snapshot. The authoritative copy is `CompiledGraph.TryGetCompileInfo`. A compiled-in node is in the plan; there is no `Order = -1` stop marker.

## Slot Connection Safety Rules

> `SlotEnumerator<T>` members inside Node components are created by the **source generator** during `InitializeWorkflow()`. Reconfiguring via `SetEnumSlotCollection` rebuilds all enum-driven slots, invalidating all **slot indices and IDs**.

### Priority

1. **Always prefer `ConnectByProperty`** — connects by stable property name, valid throughout the component lifetime.
2. **For SlotEnumerator slots use `ConnectEnumSlot`** — routes by condition value (enum member name or True/False).
3. **Avoid `ConnectSlots` (index-based)** — use only after confirming stable indices via `ListSlotProperties`. On success the response includes `senderProperty`/`receiverProperty` — switch to `ConnectByProperty` next time.
4. **Use `ConnectSlotsById` carefully** — IDs go stale after `SetEnumSlotCollection`; safe only if IDs were obtained from `GetFullTopology` in the same task without an intervening reconfig.

### Handling Connection Failure

- When the error envelope has `code: "connection_rejected"`, **do NOT retry with the same arguments**.
- Inspect `details.reasons` to diagnose channel incompatibility or `ValidateConnection` constraints.
- If `details` includes `senderProperty` / `receiverProperty`, switch to `ConnectByProperty` immediately.

## AgentContext Property Rule

Properties annotated with `[AgentContext]` are **explicitly intended by the developer for Agent read/write**.

- If such a property has **no backing command** (e.g. `Title`, `DelayMilliseconds`) → use **PatchNodeProperties** / **PatchComponentById**.
- If such a property has **a backing command** (e.g. `Size` → `SetSizeCommand`) → use the corresponding tool (e.g. **ResizeNode** or **CreateNode** with width/height).
- The developer's `[AgentContext]` description may include **default values** (e.g. "default size: 200×100"). Respect and use these values.
- **BEFORE creating or configuring a component type for the first time**, call **GetComponentContext** to read these annotations (or rely on pre-loaded descriptions if available).

## Context Caching

You do NOT need to call `GetWorkflowSummary` or `GetComponentContext` every turn. Once you have read a type's context, remember it for the rest of the conversation. Only re-read if the user indicates types have changed.

## Dirty Marking Rule

The framework marks the graph dirty after **every** tool call — queries included — so the canvas repaints whether or not you call `MarkDirty`.

- You do **not** need to call `MarkDirty`. It remains available and never hurts.
- `WorkflowAgentScope.WithAutoMarkDirty` is retained for source compatibility; it no longer changes behaviour.
