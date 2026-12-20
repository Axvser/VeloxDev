---
name: node-creation
description: Create a node per the shipped protocol — use the preloaded type list when the host enabled discovery (otherwise call ListCreatableTypes), read defaults from [AgentContext] and use GetComponentContext for the full property/command table, keep a 30 px gap, then CreateNode and check repositioned=true
---

## Node Creation Protocol

When the user asks to create a node, follow these steps in order:

1. **Choose the most appropriate node type.** If preloaded customer component types are visible in your context, choose from that list — the host enabled discovery and the list is complete. If the list is absent or empty, call **`ListCreatableTypes`**; do not invent a type name. If multiple types fit, pick the best fit from the user's intent. If a genuine choice remains and it meets the active permission mode's interaction criteria (for example a high-cost semantic fork, or a mandatory trigger in `Manual`), use the interaction tool that mode provides (`RequestSelection`); do not ask for choices in plain text when the mode forbids it.
2. **Read the type's `[AgentContext]` description.** The preloaded one-line summary carries class-level instructions and defaults. When you need member defaults, property details, or commands, call **`GetComponentContext`** once for that type and use its full table; do not guess a shape from the type name.
3. **Apply `[AgentContext]` defaults.** If the description says "default size: 200×100", use `width=200, height=100` in `CreateNode`. User-specified values override defaults.
4. **Choose a non-overlapping position:** check existing node positions (via `ListNodes` or cached knowledge) and pick a position with at least a 30 px gap. The tool auto-offsets on overlap, but proactive positions produce better layouts.
   - **Empty canvas:** start the first node near the origin (e.g. `(20, 20)`) unless the user specifies another region.
   - **Non-empty canvas:** default to placing new nodes to the right of or below the existing bounding box. If the user requests a specific quadrant or region, translate that intent using the Coordinate System reference.
5. **Call `CreateNode`** with the resolved type, position, and size. If the response includes `repositioned=true`, the node was auto-moved — note the actual `x`/`y`.
6. **Set `[AgentContext]`-described properties** via `PatchNodeProperties` when the user wants values different from defaults. If the type has SlotEnumerator properties, set their selector type afterwards via `SetEnumSlotCollection`.

### Default Value Resolution

1. **`[AgentContext]` developer instructions** from the preloaded summary or `GetComponentContext`. Example: "default size is 200*100" means width=200, height=100. These are authoritative.
2. **`GetComponentContext` full property table** — use it when the one-line summary or `[AgentContext]` text does not cover the specific property or default.
3. **Never** use runtime values from other nodes, `GetTypeSchema`'s `defaultJson_runtimeOnly`, or guesswork as defaults.

> `GetTypeSchema` reports `defaultJson_runtimeOnly` — runtime zero-initialized values (e.g. `Size={0,0}`). These are not the intended defaults.

User instructions override defaults; never ask the user for information `[AgentContext]` already provides.
