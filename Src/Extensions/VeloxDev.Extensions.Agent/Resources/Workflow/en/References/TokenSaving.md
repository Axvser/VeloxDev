## 💡 Token-Saving Tips

> **Reads can be batched; mutations cannot.** There is no composite tool — every mutation is one command per call (see OperationOrdering). Savings come from **read-side** batching (e.g. `GetFullTopology` for the whole graph) and **stable-handle reuse** (`RuntimeId`s), never from bundling edits.

Prefer read-side batching and stable handles over unnecessary re-reading:

| Instead of… | Use… | Saves |
|---|---|---|
| ResolveSlotId × 2 + ConnectSlots | **ConnectByProperty** | 2 calls |
| ListNodes + GetNodeDetail × N + ListConnections | **GetFullTopology** | N+1 calls |

> **Large results are capped, not delivered whole.** `GetFullTopology` takes `maxNodes`, `GetExecutionLog` takes `maxEntries`, and `ListNodes`/`FindNodes` take `maxNodes`/`maxMatches`; a capped reply reports `truncated` and the total. A tool result over the host's character limit is replaced by a truncation envelope. When a reply says it was truncated, narrow the query — do not repeat the same call. `GetCompiledRunStatus` instead pages the final run payload: pass its `nextOffset` back as `dataOffset` until `nextOffset` is null, and concatenate `chunk`.

**Other efficiency tools:**

- **GetWorkflowState** — versioned compact snapshot; pass the last `version` back to receive only the delta (added/removed/modified nodes and links). Large property values come back as `{length, hash, readWith}`, so it is the cheapest whole-graph refresh. Read one back with **ReadComponentProperty** instead of re-reading the whole graph. If your context was compacted and you no longer hold the earlier snapshot, omit `sinceVersion`; a version alone cannot prove you still have the baseline. To budget a very large graph, page the node rows with `maxNodes`/`nodeOffset` (links are kept only when both endpoints are in the page) or ask for `skeleton:true` (`[id,type]` nodes and `[id,sender,receiver]` links, no geometry or properties). A paged or skeleton reply has `resumable:false` and no `version`: it is not a baseline, so the next unpaged full reply starts a fresh one.
- **ReadComponentProperty** — pages one large scalar/enum value (by runtime ID + property name) in `maxChars` chunks. Pass `nextOffset` back as `offset`; `nextOffset` is null on the last chunk. Keep the first reply's `hash` and pass it as `expectedHash` on later chunks so a mid-read edit answers `status:'stale'` instead of mixing two versions. `GetNodeDetail`/`GetNodeDetailById` also report large values as `{length, hash, readWith}`.
- **TakeSnapshot** / **GetChangesSinceSnapshot** — diff only, avoids re-reading everything.
- **FindNodes** — filter by type name or property value, avoids manual filtering of ListNodes.
- **SearchForward / SearchReverse / SearchAllRelative** — graph traversal without walking connections manually.
- **IsConnected** — check reachability in one call.
- **FindPath** — shortest route between two nodes.
- **ExecuteNodes** — trigger the receive path on several nodes in one call (each is awaited in turn).
- **ValidateWorkflow** — check for issues before prompting the user.
- **ListCreatableTypes** — discover available node/slot types.
- **ResolveSlotId** — get slot ID by property name without full GetNodeDetail.
- Prefer **RuntimeId** over indices for multi-step operations (stable across add/remove).
- Use **ConnectSlotsById** when you already have slot IDs, or **ConnectByProperty** when you know property names.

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

If a structure-changing call happened since the cache was read, refresh first (the list is in the Discovery Flow skill). Otherwise reuse cached IDs and topology.
