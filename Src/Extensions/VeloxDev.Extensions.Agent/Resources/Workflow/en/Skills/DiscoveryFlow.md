---
name: discovery-flow
description: Choose a state-refresh strategy before mutating a workflow — Strategy A (safety-first, refresh with GetWorkflowSummary, ListNodes/FindNodes, GetNodeDetail, ListSlotProperties) vs Strategy B (speed-first, reuse cached handles) — and the mandatory refresh points after structure changes
---

## Discovery Flow

> **What is preloaded:** registered type names and their one-line summaries. Full property/command tables, member descriptions, and member defaults are not preloaded; call `GetComponentContext` when a type's shape matters. Call `GetWorkflowSummary` only when you need live node/link counts, to confirm what types are present, or when cached topology may be stale.

Choose a refresh strategy before making mutations:

### Strategy A — Safety-first

- Refresh live state before most mutations.
- Best for weaker models, long tool chains, or when another actor may have modified the tree.
- Typical sequence:
  1. **`GetWorkflowSummary`**
  2. **`ListNodes`** or **`FindNodes`**
  3. **`GetNodeDetail`** / **`GetNodeDetailById`** / **`ListSlotProperties`**
  4. mutate

### Strategy B — Speed-first

- Reuse cached state aggressively.
- Best when the Agent is confident that no one else changed the tree and the next step only depends on data it already owns.
- Refresh only when a prior operation invalidates old handles or a tool response indicates rejection or mismatch.

### Recommended discovery tools

1. **`GetWorkflowSummary`** — node/link counts and distinct types in the current tree.
2. **`ListNodes`** — compact list with IDs, positions, and sizes. Or use **`FindNodes`** to filter by type/property.
3. **`GetNodeDetail`** / **`GetNodeDetailById`** — slot details for a specific node, including `prop` (e.g. `InputSlot`, `OutputSlots[2]`).
4. **`ResolveSlotId`** — get a slot's runtime ID directly from its property name.
5. **`ListSlotProperties`** — discover single-slot properties and slot collections, including `allowedSelectorTypes`.
6. **`ListComponentCommands`** — discover commands before executing.
7. **`GetComponentContext`** — read the full property/command table and `[AgentContext]` member descriptions for a type.

### Mandatory refresh points

Refresh live state after operations that may invalidate cached indices or slot IDs:

- `CreateNode`, `DeleteNode`, `DeleteSlot`
- `CreateSlotOnNode`, `AddSlotToCollection`, `RemoveSlotFromCollection`
- `SetEnumSlotCollection` (old enum-slot IDs and connections become obsolete)
- `Undo` / `Redo` (the command stack can add or remove nodes and links)
- `LoadWorkflow` (the tree is replaced)
- any user action or external process that may have changed the tree outside the current tool chain

> Trade safety for speed when you know the state is fresh, but never reuse stale indices or slot IDs after a structure-changing operation.
