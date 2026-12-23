# Auto-layout for the Agent

The layout solution belongs to the **tree**, not to the Agent and not to a demo. A tree helper that implements `IWorkflowLayoutHost` exposes `LayoutSolver`; register one solution there and every entry point uses it — a host button, the node's context menu, and the Agent's single `ArrangeLayout` tool.

The full contract (pipeline, options, planner/stage/cost, DryRun and the one-undo rule) is in [the workflow skill's layout reference](../../../veloxdev-create-workflow/references/practices/layout.md).

## The layout tool

`ArrangeLayout` is catalogued in [tools.md](tools.md), with its result shape. It is a thin wrapper over `Tree.Arrange(new WorkflowLayoutOptions())`: options, defaults and quality belong to Core, and the tool returns the solver's applied/skipped counts, changed count, cost (overlaps, crossings, displacement, `measured`), bounds and diagnostics. There is no Agent-side preview or option-tuning surface.

⚙ **The default pipeline treats every link as a hierarchy edge.** `WorkflowLayoutProblem` stores node rectangles and directed edges; it has no record of which slot a link came from, so every link is a parent→child edge to `HierarchyAlignmentStage`. A graph that mixes semantics — a sequence/timeline chain beside ownership fan-out — interleaves the sequence successor into its predecessor's fan-out group.

⚙ **The Agent applies the whole tree with default options.** Scoped layout, pinning, gaps and sweep tuning remain host/Core options; the Agent chooses only whether to invoke automatic layout. `ArrangeLayout` writes in one undoable action.
