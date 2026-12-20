## Command-First Rule

**Structural mutations go through the framework's command/undo pipeline.** Do not call Helper methods directly or set command-backed properties through reflection. The pipeline dispatches on the UI thread and synchronizes the view; it adds undo history only for operations that record it — position, size and channel writes do not. Bypassing the tools causes invisible changes. A custom property with no backing command is the one exception — `PatchNodeProperties` / `PatchComponentById` write it directly.

| Operation | Tool | Command Used |
|---|---|---|
| Move node | MoveNode | MoveCommand |
| Position node | SetNodePosition | SetAnchorCommand |
| Resize node | ResizeNode | SetSizeCommand |
| Create node | CreateNode | Tree.CreateNodeCommand |
| Create slot | CreateSlotOnNode | Node.CreateSlotCommand |
| Connect (preferred) | **ConnectByProperty** | Tree.Send/ReceiveConnectionCommand |
| Connect (by index) | ConnectSlots | Tree.Send/ReceiveConnectionCommand (indices are unstable) |
| Connect (by ID) | ConnectSlotsById | Tree.Send/ReceiveConnectionCommand (IDs go stale after SlotEnumerator reconfiguration) |
| Disconnect | DisconnectSlots | Link.DeleteCommand |
| Delete node | DeleteNode | Node.DeleteCommand |
| Delete slot | DeleteSlot | Slot.DeleteCommand |
| Broadcast | BroadcastNode | Node.BroadcastCommand |
| Execute node | ExecuteNode | Node.ReceiveCommand (ITaskContext) |
| Any other command | ExecuteCommandOnNode / ExecuteCommandById | Resolved by name |
| Patch custom props | PatchNodeProperties / PatchComponentById | Direct (non-command props only) |
| Add slot to collection | AddSlotToCollection | Node.CreateSlotCommand |
| Remove slot from collection | RemoveSlotFromCollection | Slot.DeleteCommand |
| Set enum selector on collection | SetEnumSlotCollection | SlotEnumerator.SetSelector (rebuilds branches as one undoable step) |
| Find nodes by filter | FindNodes | Introspection (no mutation) |
| Resolve slot ID by property | ResolveSlotId | Introspection (no mutation) |
| Full graph snapshot | GetFullTopology | All nodes + slots + connections in one call |
| Mark workflow dirty | MarkDirty | TreeHelper.MarkDirty |
| Reverse broadcast | ReverseBroadcastNode | Node.ReverseBroadcastCommand |
| Search downstream | SearchForward | BFS via SearchForwardNodes extension |
| Search upstream | SearchReverse | BFS via SearchReverseNodes extension |
| Search both directions | SearchAllRelative | BFS via SearchAllRelativeNodes extension |
| Check connectivity | IsConnected | Transitive reachability check |
| Find path | FindPath | Shortest forward path between two nodes |
| Disconnect by IDs | DisconnectSlotsById | Link.DeleteCommand |
| Set slot channel | SetSlotChannel | Slot.SetChannelCommand |
| Inspect link | GetLinkDetail | Introspection (no mutation) |
| Execute nodes | ExecuteNodes | Node.ReceiveCommand × N |
| Compile plan (Root / Terminal) | CompileWorkflow / CompileNodeResult | WorkflowEngine.CompileAsync (one GraphPlan per mode) |
| Inspect the last plan | InspectPlan | Plan nodes / node plans / edges / loop regions (no recompile) |
| Inspect the engine graph | InspectEngineGraph | Dense engine nodes / slots / edges / regions |
| Compile identity | GetCompileStatus | Per-node Order (no recompile) |
| Run compiled chain | RunCompiledWorkflow | WorkflowEngine + RuntimeEngine (Root role) |
| Run a single node's result | GetNodeResult | WorkflowEngine + RuntimeEngine (Terminal role) |
| Node statistics | GetNodeStatistics | In/out degree, connected nodes |
| List creatable types | ListCreatableTypes | Discover available node/slot types |
| Validate workflow | ValidateWorkflow | Check for issues (zero size, isolated nodes) |

## Context Hierarchy

Node execution has one terminal path: **`INodeHelper.ReceiveAsync(ITaskContext, ct) → Task<object?>`**. A direct invoke enters through `Node.ReceiveCommand`; the compiled engine calls `Helper.ReceiveAsync` itself and does not dispatch `ReceiveCommand`.

- `IAccessContext` — one dataflow access (edge): `IsCompilePhase` (true = compile-time static check, false = runtime real-time), `Sender` / `Receiver`, `Value`; the parameter of the `CompileValidateEdge` / `RuntimeValidateEdge` signals.
- `ITaskContext` — what `ReceiveAsync` receives: `Input` (`NodeInput`; read-only here, written through `IInputSettable`), `Attempt`, `CurrentOrder`, `Status`, plus `Sender` / `Receiver`. To invoke a node actively, construct it — e.g. `ExecuteNode`'s `parameter` becomes the single input arrival (`NodeInput.Single(new InputArrival(value: parameter))`).
- `IRuntimeContext` — the compiler runtime session (UID / logs / shared variables / status / redirect state); concrete `RuntimeContext` adds `Seed` (host entry) and `Result` (current/final payload); it is the `ReceiveAsync` argument during compiled runs.
- `ICompileContext` — compile-time identity (`Order`, `InputNodes`). A compiled-in node is in the plan; use `GetCompileStatus` to query orders.

## Slot Connection Safety Rules

> `SlotEnumerator<T>` members inside Node components are created by the source generator during `InitializeWorkflow()`. Reconfiguring through `SetEnumSlotCollection` rebuilds all enum-driven slots, invalidating all slot indices and IDs.

1. **Prefer `ConnectByProperty`** — it connects by stable property name for the component's lifetime.
2. **For SlotEnumerator slots use `ConnectEnumSlot`** — route by condition value (enum member name, True/False, or port name).
3. **Use `ConnectSlots` only after `ListSlotProperties` confirms stable indices.** On success the reply includes `senderProperty` / `receiverProperty`; switch to `ConnectByProperty` next time.
4. **Use `ConnectSlotsById` only with IDs from the same task**, with no intervening `SetEnumSlotCollection` or slot-collection change.

### Handling Connection Failure

- When the error envelope has `code: "connection_rejected"`, do not retry the same arguments.
- Inspect `details.reasons` for channel incompatibility or `ValidateConnection` constraints.
- If `details` includes `senderProperty` / `receiverProperty`, switch to `ConnectByProperty` immediately.

## AgentContext Property Rule

Properties annotated with `[AgentContext]` are explicitly intended by the developer for Agent read/write.

- A property with **no backing command** (e.g. `Title`, `DelayMilliseconds`) is written with `PatchNodeProperties` / `PatchComponentById`.
- A property with a **backing command** (e.g. `Size` → `SetSizeCommand`) is changed with the corresponding tool (`ResizeNode`, `CreateNode` with width/height, ...).
- Developer `[AgentContext]` descriptions may include default values (e.g. "default size: 200×100"). Respect and use them.
- Before creating or configuring a component type for the first time, call `GetComponentContext` to read its full property/command table and member descriptions.

## Context Caching

You do not need to call `GetWorkflowSummary` or `GetComponentContext` every turn. Once you have read a type's context, remember it for the rest of the conversation. Re-read only when the user indicates types have changed.

## Dirty Marking Rule

The framework marks the tree dirty after every **executed** tool call (including failures and cancellations); refused calls and calls cancelled before the body do not run and do not mark it.

- You do not need to call `MarkDirty`. It is optional.
- `MarkDirty` is a normal `Edit` tool call: it consumes a write-budget call and may ask for approval under `Manual`. Call it only when you explicitly want an extra dirty request.
