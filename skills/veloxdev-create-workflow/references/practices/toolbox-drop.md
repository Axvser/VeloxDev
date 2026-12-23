# Toolbox drop — drag a tool onto the canvas to create a node

A node toolbox is host UI, not a workflow component: the tool list is ordinary platform UI, and the result is `tree.CreateNodeCommand`. The gesture still runs on the tree's standard input relay so it uses the same routed `PointerEventArgs` coordinates as every other canvas interaction. Keep the session in a view model obtained from the tree. `Anchor`, `Size`, `Viewport` and `Offset` are in `VeloxDev.WorkflowSystem`; the routed input types are in `VeloxDev.WorkflowSystem.Input`.

## The gesture

Subscribe on `((IInputEvents)tree.GetHelper()).Input` and keep the session state in the view model.

| Event | Do |
|---|---|
| `PointerPressed` | Left button only: clear the previous row selection and mark a press in progress. If the router delivers the press after the row already selected itself (a bubbling host), arm that already-selected tool instead of clearing it, unless the press is over the canvas. |
| row selected | When a tool row becomes selected while a press is in progress, arm that tool as the dragged one. Clear the selection on every press, drop and cancel so choosing the same row again still raises a selection change. |
| `PointerMoved` | Ignore until the pointer moves a few pixels from the press anchor; then set dragging and show the preview. Recompute the preview and drop point on every move. |
| `PointerReleased` | Left button only: if dragging and the pointer is over the canvas, create the node; clear the session and the row selection. |
| `PointerExited` | Cancel only when `e.Target is null`. A `PointerExited` with a non-null `Target` is the route's synthetic leave of one component for another — not the pointer leaving the surface. |

⚙ **The row is the pick, the routed press is the clock.** The press that arms a drag comes from `PointerPressed`; the row selection only names which tool it is. Bind selection in the view (on WPF, `TreeViewItem.IsSelected` two-way to a `[VeloxProperty]` `IsSelected` on the tool item) instead of handling mouse-down in code-behind.

⚙ **Handle both press/selection orders.** Tunnel routing delivers the press before the row selects itself; a bubbling host delivers it after. The session is complete only when it arms a row that selects later and also adopts a row that is already selected when the press arrives. Ignore an already-selected row when the press point is inside `Viewport`, so a keyboard selection carried over to a canvas click does not arm a drag.

⚙ **The pointer position is collapsed canvas-local, not screen or world.** Every `PointerEventArgs.Position` is in the same frame as `node.Anchor` (the collapsed getter). This holds for pointer events delivered over the toolbox too, because the surface host reports them relative to the canvas.

⚙ **The surface host must forward the events.** Adapters forward pointer events from the host control that carries the surface behavior. Put the toolbox under that host (the full workbench layout), or forward the platform's pointer events into the same route in canvas-local coordinates when the adapter's pointer listeners cover only the canvas/scroller.

⚙ **Unsubscribe on tree swap or dispose.** The subscription belongs to the tree helper instance, not to the view.

## Coordinates and preview

```csharp
var scale = tree.Layout.Scale;
var world = new Anchor(x, y, 0).Expand(scale);                       // world drop point
var collapsed = new Size(designWidth, designHeight).Collapse(scale); // preview size

GhostWidth = collapsed.Width;
GhostHeight = collapsed.Height;
GhostLeft = x - collapsed.Width / 2d;
GhostTop = y - collapsed.Height / 2d;
DropWorldX = world.Horizontal - designWidth / 2d;
DropWorldY = world.Vertical - designHeight / 2d;
```

⚙ **Place the preview in the collapsed frame.** Size it with `Size.Collapse(scale)` and position it at `Position − collapsedSize / 2`; apply the same canvas transform the node templates use (`WorkflowCanvasTransformBehavior.Transform` on the markup adapters, the camera on WinForms). Preview and created node then coincide at any zoom.

⚙ **Take the design size from the node type, not the view.** `[DefaultSize]` is the generated node size; an unattached node instance reports it through `Size` because no parent layout collapses it yet. The same size drives the preview and the centering offset.

⚙ **Test the drop area in collapsed coordinates.**

```csharp
var viewport = tree.GetHelper().Viewport;
bool over = viewport.Width > 0d && viewport.Height > 0d
    && x >= viewport.Horizontal && x <= viewport.Horizontal + viewport.Width
    && y >= viewport.Vertical   && y <= viewport.Vertical + viewport.Height;
```

`Viewport` is the visible region in the same collapsed frame as `Position`; it already accounts for the adapter's scroll offsets and viewport size. Do not compare against `Layout.ActualSize` or raw window bounds. The preview and the drop both require `over`.

## Creating the node

```csharp
var node = tool.CreateNode();                       // unattached node instance
node.Anchor = new Anchor(worldX, worldY, 0);        // world frame, stored as-is
tree.CreateNodeCommand.Execute(node);               // structural, undoable
```

⚙ **Assign a world `Anchor` through the setter.** Before attachment the node has no parent layout, so the value is stored unchanged. Mutating `node.Anchor.Horizontal` on the getter writes to a collapsed copy and is lost.

⚙ **Create through `CreateNodeCommand`.** It runs `StandardCreateNode` (attaches the node, adds it to `Nodes`, records the undo entry); adding to `Nodes` directly skips the undo history and the tree's collection observers. The node view then materializes from the visible set like any other node.

## Wiring the toolbox view

⚙ **The view renders, the view model runs the gesture.** Bind the row's tool item, the preview visibility/position and the one-line status; no drag event handlers belong in code-behind.

⚙ **WPF rows must stay focusable to select.** A `TreeViewItem` styled `Focusable="False"` does not select on click, so the selection change that arms the drag never fires. Hide the focus chrome with `FocusVisualStyle="{x:Null}"` and bind `IsSelected` two-way to the tool item.

## Checking your work

⚙ Drag at a zoom other than 100%, along a path that crosses an existing node; the preview must keep the node's on-screen size and the created node must land under it.

⚙ Release over the toolbox/sidebar or outside the canvas; nothing is created and the row selection clears.

⚙ Drag the same row twice in a row; the second drag starts. Created nodes undo with the tree's history.

## Reference

⚙ [input.md](input.md) — the relay, pointer arguments and routed event semantics.  
⚙ [canvas-math.md](canvas-math.md) — collapsed/world frames, `Expand` / `Collapse`, and `Viewport`.  
⚙ [model.md](model.md) — `CreateNodeCommand` and structural undo.
