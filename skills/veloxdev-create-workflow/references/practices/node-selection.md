# Node selection — marquee, group frame, group drag and group actions

Multi-selection is host policy, not a workflow component: Core owns the nodes, geometry and undoable commands; the host owns which nodes are selected, how the frame is drawn, and which gestures act on the set. Keep the selection in a host view model built on the tree's standard input relay, so every GUI uses the same coordinates and event semantics.

`tree.SelectGroup(...)`, `tree.Fork(...)` and `node.GetWorldAnchor()` / `GetWorldSize()` are extension methods in `VeloxDev.WorkflowSystem.StandardEx`; `NodeGroup` (the selection snapshot type) is in the same namespace. `Anchor`, `Size`, `Viewport`, `Offset` and the input types are in `VeloxDev.WorkflowSystem` / `VeloxDev.WorkflowSystem.Input`.

## The selection model

Keep a separate selected-node set; do not add selection fields to the node model. Track nodes by reference and keep the set in step with the tree:

- subscribe `tree.Nodes.CollectionChanged` and drop nodes that left the tree;
- subscribe selected nodes' `PropertyChanged` for `Anchor` / `Size` to refresh the frame;
- subscribe the layout's `PropertyChanged` for `Scale` to re-map both the frame and the marquee;
- unsubscribe everything on dispose / tree swap.

Expose the collapsed-frame bounds (`FrameLeft` / `FrameTop` / `FrameWidth` / `FrameHeight` and the marquee bounds) as bindable properties, plus `IsSelected(node)` for node views, `ContainsFramePoint(x, y)` for the group menu and frame drag, and `IsMarqueeActive` so the host can enable its native hit-test layer for the active marquee. The frame is rendered in the same collapsed canvas-local frame as node views; the world bounds are only for hit testing and Fork.

## Gestures

Subscribe on `((IInputEvents)tree.GetHelper()).Input` and keep the gesture state in the view model.

| Event | Do |
| --- | --- |
| `PointerPressed`, left, `Alt` | Clear the old selection, set `PreventDefault`, start a marquee at the collapsed point, wait for the drag threshold, and claim pointer input through `WorkflowInput.CapturePointer(owner, scope)` for the whole gesture (scope covers the Alt press itself while it lands in the canvas viewport). |
| `PointerPressed`, left, on a selected node or its slot | Do not clear: the surface keeps its normal single-node drag or connection drag. |
| `PointerPressed`, left, inside the group frame on blank canvas or a non-selected element (the capture maps it to `Target is null`) | Set `PreventDefault`, keep the selection, and start a group drag from the press point. |
| `PointerPressed`, left, outside the group frame on a non-selected node / link or blank canvas | Clear the selection. |
| `PointerPressed`, right | Never cancel the selection; open the node's layout menu or the group menu. |
| `PointerMoved` | Update the marquee bounds after the move exceeds a small threshold, or move every selected node by the collapsed delta while a group drag is active. |
| `PointerReleased`, left | Finish the marquee: select every node whose world bounds intersect the marquee; otherwise end the group drag; release the pointer capture. |
| `PointerExited` | Ignore exits with a non-null `Target` (a synthetic component change); cancel an active marquee/group drag only when `e.Target is null`, and release the capture. |

⚙ **Select by world bounds, draw in the collapsed frame.** Pointer positions arrive in collapsed canvas-local coordinates. Expand them with `new Anchor(x, y, 0).Expand(tree.Layout.Scale)` for marquee hit testing against `node.GetWorldAnchor()` / `node.GetWorldSize()`. Build the selection frame from a `NodeGroup` with the padding configured once as its margin; `NodeGroup.Bounds` is already in the collapsed canvas-local frame, so assign its left/top/width/height directly to the frame properties bound by the node views.

```csharp
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

var scale = tree.Layout.Scale;
var world = new Anchor(e.Position.Horizontal, e.Position.Vertical, 0).Expand(scale);

var group = tree.SelectGroup(selected, margin: FramePadding);
var bounds = group.Bounds;
FrameLeft = bounds.Horizontal;
FrameTop = bounds.Vertical;
FrameWidth = bounds.Width;
FrameHeight = bounds.Height;
```

`NodeGroup` is a snapshot of node references. `tree.SelectGroup(IReadOnlyList<INodeComponent> nodes, double margin = 0)` includes exactly the attached nodes from the list, in tree order, and ignores other nodes inside their bounds; use it for an existing host selection. `tree.SelectGroup(Viewport viewport, double margin = 0)` selects every node whose collapsed canvas-local bounds intersect the viewport. Both overloads store a finite non-negative margin in canvas-local units; `group.Margin` never changes membership, and `group.Bounds` recomputes the attached nodes' current content bounds expanded by that margin. `group.Nodes`, `group.Tree` and `group.Count` expose the snapshot.

⚙ **Check the press against the visible viewport first.** Test `tree.GetHelper().Viewport` in collapsed coordinates as [toolbox-drop.md](toolbox-drop.md) does; a press outside it is not a canvas gesture.

⚙ **Group drag uses `NodeGroup.Move` with view-space deltas.** The frame drag delta is already collapsed; `group.Move(new Offset(dx, dy))` passes it through each node's helper so it is scaled to world coordinates, respects per-node moving vetoes and marks the tree dirty. Do not expand the delta before moving. Moving is not undoable, matching node drags. `Move` returns the number of nodes whose position changed.

```csharp
var group = tree.SelectGroup(selected, FramePadding);
var moved = group.Move(new Offset(dx, dy));
```

⚙ **Set `PreventDefault` only on the presses you own.** Setting it on the Alt marquee press and on the frame-body press keeps the adapter from starting its blank-canvas pan; leaving it unset on a selected node keeps the framework's node drag intact. Do not set it on a right press, or the adapter cannot open its own link menu / the host's menu cannot run.

⚙ **The frame is a background plate, not a button.** Draw the persistent frame passively (`IsHitTestVisible="False"` / `InputTransparent="True"`), but block everything beneath it that is not in the selection: keep non-selected node views out of platform hit testing while `IsFrameVisible` is true, and let the pointer-capture scope treat every pointer event inside the frame whose target is not a selected node or selected slot as a frame event. Presses, hover and right-clicks on non-selected nodes or links under the translucent plate then never reach them and cannot clear the selection; a press inside the frame starts the group drag (or opens the group menu), while selected node views and their slots keep their own target and stay interactive.

⚙ **The marquee background owns the pointer while the drag is active.** While `CapturePointer` holds the route, `Route` delivers pointer events only to the tree — the component under the pointer receives nothing, no enter/leave is synthesized, and the previous hover target is cleared once — so crossing nodes or links cannot cancel the marquee or trigger hover/drag. Pair it with a transparent hit-test layer over the canvas (or the surface host) bound to `IsMarqueeActive`, so platform controls underneath do not receive native pointer input either; keep the layer inactive when no marquee is running. Adapter-level pointer exit must ignore exits that only leave a child element and keep the position inside the host (bounds guard), otherwise crossing a node sends a fake exit.

⚙ **A marquee needs a drag threshold.** Do not select on the press itself; require a few pixels of movement before showing the marquee, and treat a press without movement as a plain canvas press.

⚙ **A group drag must not re-enter the frame refresh for every node.** Suppress the frame rebuild while moving the selected nodes, then refresh once after the loop; otherwise each node's `Anchor` change recomputes the frame from a half-moved group.

## When the selection clears

Cancellation is a host policy; decide it in one place instead of scattering `ClearSelection` calls. The normal rule:

| Press / event | Selection |
| --- | --- |
| left on a selected node or slot | keep |
| left in the frame body on a non-selected element | keep (treated as frame body; start group drag) |
| left on blank canvas or an unselected node / link outside the frame | clear |
| Alt + left | start a new marquee; clear the previous set |
| right press | keep |
| minimap, HUD, scroll bars, sidebars and other chrome | keep; do not start a selection gesture |

⚙ **Chrome is not canvas.** Surface behaviors may forward presses from the whole host — that is how a sidebar toolbox receives routed input — so a selection listener can also see presses on the minimap, HUD, scroll bars or sidebar. Adapters exclude pointer events whose source is inside the resolved `MinimapOverlay` part (the MAUI link overlay checks `WorkflowMinimapOverlay.IsMinimapSource`) so a minimap drag never clears the selection or starts a marquee/group drag; hosts that forward platform overlays must exclude them the same way, and any floating HUD above the canvas needs the same exclusion.

⚙ **A right press is a menu press.** `OnPointerPressed` should return before any clear when `e.Button != MouseButton.Left`; otherwise right-clicking a selected node clears the group before the group menu can act on it.

⚙ **Do not clear on a synthetic exit.** `PointerExited` with a target is the route reporting a move from one component to another, not the pointer leaving the canvas. Cancel an active marquee/group drag only when `e.Target is null`.

## Group actions

### Delete the selection

Create the group once from the selected nodes with the frame padding as its margin, clear the selection, then delete through the group so it is one undoable step:

```csharp
using VeloxDev.WorkflowSystem.StandardEx;

var group = tree.SelectGroup(selected, margin: FramePadding);
ClearSelection();
var deleted = group.Delete();
```

`group.Delete()` removes every still-attached group node and all links touching them in one `ActionPair`; undo restores the nodes in their original tree order together with slots and links. Duplicate, foreign and detached nodes are skipped, and a node whose helper raises `Deleting` with `PreventDefault` is skipped while the rest still delete. Clear the selection first: deleting nodes raises `Nodes.CollectionChanged`, and a set still containing them would try to refresh removed views.

### Fork the selection

`group.Fork(Offset)` and `group.Fork(Anchor)` copy exactly the still-attached group nodes and every link with both endpoints in the group, clone through the archive serializer, and return the created nodes and internal links. Cross-boundary links stay behind. The group is a snapshot, so a node dragged into the bounds after marquee selection is not copied; the lower-level region overload `tree.Fork(source, destination)` still selects every node intersecting `source`.

```csharp
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

var group = tree.SelectGroup(selected, margin: FramePadding);
var result = group.Fork(new Offset(offsetX, offsetY)); // relative copy
// var result = group.Fork(new Anchor(left, top));     // place group bounds at a top-left corner
SetSelection(result.Nodes);                            // select the copies
```

⚙ **Use the `Offset` overload for relative copies.** `Offset` is a canvas-local delta; every copied node moves by exactly that delta. The group margin expands both the source and destination bounds, so it cancels in an offset fork and does not add spacing.

⚙ **The `Anchor` overload places the expanded group bounds.** `Anchor.Horizontal` / `Anchor.Vertical` are the canvas-local top-left corner of the bounds **including `Margin`**, so copied content starts `Margin` to the right and below the anchor. `Anchor.Layer` is ignored; copied nodes keep their source layers. Use it when the host knows the destination corner, such as tiling a copied group beside another region.

⚙ **All inputs are collapsed canvas-local coordinates.** `Viewport` selection, `group.Margin`, `group.Bounds`, `Offset` and `Anchor.Horizontal`/`Anchor.Vertical` use the same frame as the `node.Anchor` / `node.Size` getters. The extensions convert the collapsed translation to world coordinates once with `tree.Layout.Scale` before writing copied node anchors; do not pre-expand `Offset` or `Anchor`, and do not assign collapsed values directly to node setters.

⚙ **Fork is one undoable step.** The copied nodes and their internal links arrive together; undo removes them together and redo restores them. Select `result.Nodes`, not the original set.

⚙ **Fork uses the archive codec and the component factory.** A node/slot/link type that has no archive writer is rejected with `WorkflowSnapshotException` instead of being silently dropped; pass an `IComponentFactory` when the tree uses custom types or DI-created helpers, otherwise `DefaultComponentFactory` is used.

## Wiring the view

⚙ **Draw the frame as a passive overlay in the canvas.** Put the frame and marquee in the same canvas/overlay layer as the node views, bind them to the collapsed bounds, give them the same canvas transform the node templates use on that GUI (see [view-layer.md](view-layer.md) and the GUI reference), and make them input-transparent. Do not put them in a sibling overlay outside the canvas transform, or they will drift as soon as the zoom changes.

⚙ **Node highlight is a view effect.** Bind each node view's selected visual to `IsSelected(node)` (or an attached property driven by `SelectionChanged`) and keep it independent from the Agent working-set highlight; the two selections answer different questions.

⚙ **The menu decides the target.** On right-click, a selected node or slot opens the group menu; an unselected node opens its normal node/layout menu; blank canvas inside the frame opens the group menu too. A selected node's normal layout menu must not swallow the group actions.

⚙ **Re-subscribe when the tree is replaced.** The input subscription, node collection subscription and layout subscription all belong to the tree instance; reset the selection when a new tree is bound.

## Checking your work

⚙ At a zoom other than 100%, Alt-drag over part of a node and drag the frame: the marquee and frame must stay glued to the pointer and the nodes must move by the displayed distance.

⚙ Alt-drag starting on empty canvas and sweep across nodes, links and buttons: the marquee must stay active to release, and nothing under the marquee may highlight, drag or click.

⚙ With nodes selected, drag the minimap viewport and click a link or a non-selected node under the translucent frame: the selection frame and highlights must survive; pressing a selected node must still start that node's own drag.

⚙ Drag the minimap viewport, scroll with the wheel, and click the HUD while nodes are selected: the viewport moves, but the selection frame stays and no nodes move.

⚙ Right-click a selected node, a selected slot and blank canvas inside the frame: the group menu opens; Delete removes the set and Fork offsets the copies with internal links only. Undo / redo restores the structure in one step.

⚙ Press a selected node and drag it: only that node moves; press blank canvas inside the frame: every selected node moves together.

## Reference

⚙ [input.md](input.md) — the relay, routed pointer arguments and event semantics.  
⚙ [canvas-math.md](canvas-math.md) — collapsed/world frames, `Expand` / `Collapse`, and `Viewport`.  
⚙ [view-layer.md](view-layer.md) — surface transforms, separate input subscriptions and the veto handle.  
⚙ [toolbox-drop.md](toolbox-drop.md) — another host-side gesture built on the same input relay.
