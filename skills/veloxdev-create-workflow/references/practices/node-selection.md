# Node selection — marquee, group frame, group drag and group actions

Multi-selection is host policy, not a workflow component: Core owns the nodes, geometry and undoable commands; the host owns which nodes are selected, how the frame is drawn, and which gestures act on the set. Keep the selection in a host view model built on the tree's standard input relay, so every GUI uses the same coordinates and event semantics.

## The selection model

Keep a separate selected-node set; do not add selection fields to the node model. Track nodes by reference and keep the set in step with the tree:

- subscribe `tree.Nodes.CollectionChanged` and drop nodes that left the tree;
- subscribe selected nodes' `PropertyChanged` for `Anchor` / `Size` to refresh the frame;
- subscribe the layout's `PropertyChanged` for `Scale` to re-map both the frame and the marquee;
- unsubscribe everything on dispose / tree swap.

Expose the collapsed-frame bounds (`FrameLeft` / `FrameTop` / `FrameWidth` / `FrameHeight` and the marquee bounds) as bindable properties, plus `IsSelected(node)` for node views and `ContainsFramePoint(x, y)` for the group menu and frame drag. The frame is rendered in the same collapsed canvas-local frame as node views; the world bounds are only for hit testing and Fork.

## Gestures

Subscribe on `((IInputEvents)tree.GetHelper()).Input` and keep the gesture state in the view model.

| Event | Do |
| --- | --- |
| `PointerPressed`, left, `Alt` | Clear the old selection, set `PreventDefault`, start a marquee at the collapsed point, and wait for the drag threshold. |
| `PointerPressed`, left, on a selected node or its slot | Do not clear: the surface keeps its normal single-node drag or connection drag. |
| `PointerPressed`, left, `Target is null` inside the group frame | Set `PreventDefault`, keep the selection, and start a group drag from the press point. |
| `PointerPressed`, left, outside the selection | Clear the selection. |
| `PointerPressed`, right | Never cancel the selection; open the node's layout menu or the group menu. |
| `PointerMoved` | Update the marquee bounds after the move exceeds a small threshold, or move every selected node by the collapsed delta while a group drag is active. |
| `PointerReleased`, left | Finish the marquee: select every node whose world bounds intersect the marquee; otherwise end the group drag. |
| `PointerExited` | Ignore exits with a non-null `Target` (a synthetic component change); cancel an active marquee/group drag only when `e.Target is null`. |

⚙ **Select by world bounds, draw in the collapsed frame.** Pointer positions arrive in collapsed canvas-local coordinates. Expand them with `new Anchor(x, y, 0).Expand(tree.Layout.Scale)` for marquee hit testing against `node.GetWorldAnchor()` / `node.GetWorldSize()`. Collapse the resulting bounds with `Anchor.Collapse` / `Size.Collapse` before writing the frame properties, because the node views bind their `Canvas.Left` / `Top` / `Width` / `Height` (or camera-space geometry) to the collapsed getters.

```csharp
var scale = tree.Layout.Scale;
var world = new Anchor(e.Position.Horizontal, e.Position.Vertical, 0).Expand(scale);

// Frame bounds: world extent → collapsed coordinates
var anchor = new Anchor(minX, minY, 0).Collapse(scale);
var size = new Size(maxX - minX, maxY - minY).Collapse(scale);
FrameLeft = anchor.Horizontal - FramePadding;
FrameTop = anchor.Vertical - FramePadding;
FrameWidth = size.Width + FramePadding * 2d;
FrameHeight = size.Height + FramePadding * 2d;
```

⚙ **Check the press against the visible viewport first.** Test `tree.GetHelper().Viewport` in collapsed coordinates as [toolbox-drop.md](toolbox-drop.md) does; a press outside it is not a canvas gesture.

⚙ **Group drag uses view-space deltas.** The frame drag delta is already collapsed, which is what `INodeDeltaMove.MoveBy(dx, dy)` and `node.MoveCommand.Execute(new Offset(dx, dy))` expect. Do not expand the delta before moving: `StandardMove` scales it to world itself. Prefer `INodeDeltaMove.MoveBy` when the helper implements it, and fall back to `MoveCommand.Execute(new Offset(dx, dy))` otherwise.

```csharp
foreach (var node in selected)
{
    if (node.GetHelper() is INodeDeltaMove delta) delta.MoveBy(dx, dy);
    else node.MoveCommand.Execute(new Offset(dx, dy));
}
```

⚙ **Set `PreventDefault` only on the presses you own.** Setting it on the Alt marquee press and on the frame-body press keeps the adapter from starting its blank-canvas pan; leaving it unset on a selected node keeps the framework's node drag intact. Do not set it on a right press, or the adapter cannot open its own link menu / the host's menu cannot run.

⚙ **The frame body is not a button.** A persistent transparent frame drawn with `IsHitTestVisible="False"` (or `InputTransparent="True"` on MAUI) lets blank-canvas presses inside the frame reach `Target == null`; test `ContainsFramePoint` there. Presses on selected node views keep their own target and are handled by the selected-node branch.

⚙ **A marquee needs a drag threshold.** Do not select on the press itself; require a few pixels of movement before showing the marquee, and treat a press without movement as a plain canvas press.

⚙ **A group drag must not re-enter the frame refresh for every node.** Suppress the frame rebuild while moving the selected nodes, then refresh once after the loop; otherwise each node's `Anchor` change recomputes the frame from a half-moved group.

## When the selection clears

Cancellation is a host policy; decide it in one place instead of scattering `ClearSelection` calls. The normal rule:

| Press / event | Selection |
| --- | --- |
| left on a selected node or slot | keep |
| left on the frame body | keep (start group drag) |
| left on blank canvas or an unselected node / link | clear |
| Alt + left | start a new marquee; clear the previous set |
| right press | keep |
| minimap, HUD, scroll bars, sidebars and other chrome | keep; do not start a selection gesture |

⚙ **Chrome is not canvas.** Surface behaviors may forward presses from the whole host — that is how a sidebar toolbox receives routed input — so a selection listener can also see presses on the minimap, HUD, scroll bars or sidebar. If the host forwards another platform surface's press, check that the original press source belongs to the canvas/scroll content (or explicitly exclude overlays and scroll bars) before treating it as a canvas press. A minimap drag must not clear the selection and must not start marquee or group drag; the same applies to any floating HUD above the canvas.

⚙ **A right press is a menu press.** `OnPointerPressed` should return before any clear when `e.Button != MouseButton.Left`; otherwise right-clicking a selected node clears the group before the group menu can act on it.

⚙ **Do not clear on a synthetic exit.** `PointerExited` with a target is the route reporting a move from one component to another, not the pointer leaving the canvas. Cancel an active marquee/group drag only when `e.Target is null`.

## Group actions

### Delete the selection

Snapshot the selected nodes before mutating the collection, clear the selection, then delete each node through its standard helper:

```csharp
var nodes = selected.ToArray();
ClearSelection();
foreach (var node in nodes)
{
    if (node.Parent is null) continue;
    node.GetHelper().Delete();
}
```

The node helper's `Delete()` is the standard node-deletion path, so connections are removed and the tree's lifecycle hooks run. Remove the selection first: deleting a node raises `Nodes.CollectionChanged`, and a set still containing it would try to refresh removed views.

### Fork the selection

`tree.Fork(source, destination)` copies every node intersecting `source` and every link with both endpoints inside the selection, offsets the copies by `destination − source`, clones through the archive serializer, and returns the created nodes and internal links. Cross-boundary links stay behind. Pass both regions in the **collapsed canvas-local frame** that `node.Anchor` / `node.Size` read; the extension converts the translation to world anchors.

```csharp
double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
foreach (var node in selected)
{
    var anchor = node.Anchor;          // collapsed getter, the frame Fork reads
    var size = node.Size;
    minX = Math.Min(minX, anchor.Horizontal);
    minY = Math.Min(minY, anchor.Vertical);
    maxX = Math.Max(maxX, anchor.Horizontal + size.Width);
    maxY = Math.Max(maxY, anchor.Vertical + size.Height);
}

var source = new Viewport(minX, minY, maxX - minX, maxY - minY);
var destination = new Viewport(
    source.Horizontal + offsetX, source.Vertical + offsetY,
    source.Width, source.Height);
var result = tree.Fork(source, destination);
SetSelection(result.Nodes);            // select the copies
```

⚙ **Fork is one undoable step.** The copied nodes and their internal links arrive together; undo removes them together and redo restores them. Select `result.Nodes`, not the original set.

⚙ **Fork uses the archive codec and the component factory.** A node/slot/link type that has no archive writer is rejected with `WorkflowSnapshotException` instead of being silently dropped; pass an `IComponentFactory` when the tree uses custom types or DI-created helpers, otherwise `DefaultComponentFactory` is used.

## Wiring the view

⚙ **Draw the frame as a passive overlay in the canvas.** Put the frame and marquee in the same canvas/overlay layer as the node views, bind them to the collapsed bounds, give them the same canvas transform the node templates use on that GUI (see [view-layer.md](view-layer.md) and the GUI reference), and make them input-transparent. Do not put them in a sibling overlay outside the canvas transform, or they will drift as soon as the zoom changes.

⚙ **Node highlight is a view effect.** Bind each node view's selected visual to `IsSelected(node)` (or an attached property driven by `SelectionChanged`) and keep it independent from the Agent working-set highlight; the two selections answer different questions.

⚙ **The menu decides the target.** On right-click, a selected node or slot opens the group menu; an unselected node opens its normal node/layout menu; blank canvas inside the frame opens the group menu too. A selected node's normal layout menu must not swallow the group actions.

⚙ **Re-subscribe when the tree is replaced.** The input subscription, node collection subscription and layout subscription all belong to the tree instance; reset the selection when a new tree is bound.

## Checking your work

⚙ At a zoom other than 100%, Alt-drag over part of a node and drag the frame: the marquee and frame must stay glued to the pointer and the nodes must move by the displayed distance.

⚙ Drag the minimap viewport, scroll with the wheel, and click the HUD while nodes are selected: the viewport moves, but the selection frame stays and no nodes move.

⚙ Right-click a selected node, a selected slot and blank canvas inside the frame: the group menu opens; Delete removes the set and Fork offsets the copies with internal links only. Undo / redo restores the structure in one step.

⚙ Press a selected node and drag it: only that node moves; press blank canvas inside the frame: every selected node moves together.

## Reference

⚙ [input.md](input.md) — the relay, routed pointer arguments and event semantics.  
⚙ [canvas-math.md](canvas-math.md) — collapsed/world frames, `Expand` / `Collapse`, and `Viewport`.  
⚙ [view-layer.md](view-layer.md) — surface transforms, separate input subscriptions and the veto handle.  
⚙ [toolbox-drop.md](toolbox-drop.md) — another host-side gesture built on the same input relay.
