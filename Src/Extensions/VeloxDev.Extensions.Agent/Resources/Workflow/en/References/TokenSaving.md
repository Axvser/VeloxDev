## Token-Saving Tips

> **Reads can be batched; mutations cannot.** There is no composite mutation tool — every mutation is one command per call (see Operation Ordering). Savings come from read-side batching (e.g. `GetFullTopology` for the whole graph) and stable-handle reuse (`RuntimeId`s), never from bundling edits.

| Instead of… | Use… | Saves |
|---|---|---|
| ResolveSlotId × 2 + ConnectSlots | **ConnectByProperty** | 2 calls |
| ListNodes + GetNodeDetail × N + ListConnections | **GetFullTopology** | N+1 calls |

> **Large results are capped, not delivered whole.** Tools with `max*` limits report `truncated` and the total. A result over the host's character limit becomes a truncation envelope. When a reply is truncated, narrow the query instead of repeating it. `GetCompiledRunStatus` pages its final payload with `nextOffset` → `dataOffset` and `chunk` until `nextOffset` is null.

**Other efficiency tools:**

- **GetWorkflowState** — compact versioned graph state and deltas; see its tool description for baseline, paging, and skeleton rules. Large values come back as `{length, hash, readWith}`; read one with **ReadComponentProperty** instead of re-reading the graph.
- **ReadComponentProperty** — chunked reads of one large scalar/enum value; use `nextOffset` as `offset` and the first `hash` as `expectedHash` to detect a changed value.
- **FindNodes** — filter by type name or property value.
- **SearchForward / SearchReverse / SearchAllRelative** — graph traversal without walking connections manually.
- **IsConnected** — reachability in one call.
- **FindPath** — shortest route between two nodes.
- **ExecuteNodes** — trigger the receive path on several nodes in one call (each awaited in turn).
- **ValidateWorkflow** — check issues before prompting the user.
- **ListCreatableTypes** — discover available node/slot types.
- **ResolveSlotId** — get a slot ID by property name without a full `GetNodeDetail`.
- Prefer `RuntimeId` over indices for multi-step operations (stable across add/remove).
- Use `ConnectSlotsById` when you already have slot IDs, or `ConnectByProperty` when you know property names.

### Query tools — pick the right one, don't call several

| Need… | Use… |
|---|---|
| Quick orient (counts + distinct types) | **GetWorkflowSummary** |
| Whole graph state, then deltas | **GetWorkflowState** |
| Compact node list | **ListNodes** |
| Full graph (nodes + slots + connections, one call) | **GetFullTopology** |
| One node's full detail | **GetNodeDetail** / **GetNodeDetailById** |
| Connections only | **ListConnections** (GetFullTopology already includes them) |
| Type shape + runtime-only values | **GetTypeSchema** |
| Developer docs of a type | **GetComponentContext** |

If a structure-changing call happened since the cache was read, refresh first (see Discovery Flow). Otherwise reuse cached IDs and topology.
