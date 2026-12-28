# Node selection — shared channel, marquee, group frame, group drag, Escape and overflow

Selection is Core state, not a parallel host set: every tree has exactly one `WorkflowSelection` channel and both the GUI group selection and the Agent working set read and write it. Node views, the group frame, group drag, Agent focus and TS hosts all observe that one model. `tree.SelectGroup(...)`, `tree.Fork(...)`, `NodeGroup` and `NodeMoveGesture` are extension types in `VeloxDev.WorkflowSystem.StandardEx`; `WorkflowSelection`, `SurfaceOverflow*` and input types are in `VeloxDev.WorkflowSystem` / `VeloxDev.WorkflowSystem.Input`.

## The channel

```csharp
var selection = WorkflowSelection.For(tree); // one instance per tree, runtime only
selection.Set(new[] { nodeA, nodeB });       // attached node references; detached/duplicates ignored
selection.Add(new[] { nodeC });              // union
selection.Remove(new[] { nodeC });
selection.Clear();
var bounds = selection.GetBounds(12d);       // collapsed canvas-local bounds + padding, Viewport.Empty when empty
```

⚙ **Members are attached node references.** Links are never members. One selected node is still an active group selection (`IsActive` is count > 0); “single selection” is host policy built on top. New nodes are not auto-selected. The channel is runtime state and is never serialized: a loaded/replaced tree starts empty.

⚙ **The channel reconciles membership itself.** It subscribes `tree.Nodes.CollectionChanged` (Remove/Replace drop old items; Reset reconciles attached nodes), replaces its `Nodes` subscription when the collection property changes (clears), watches each selected node's `Parent` (leaving the tree drops it) and `INodeEvents.Deleted` for membership reconciliation; `Anchor`/`Size` and `Layout.Scale` trigger `BoundsChanged`. `Changed`, `BoundsChanged` and `MemberRemoved` fire from the channel; hosts subscribe instead of re-subscribing node/collection events by hand.

⚙ **Agent focus is the same channel.** `WorkflowAgentSelection` (in `VeloxDev.Extensions.Agent`) only renders identities; `SelectForAgent`/`DeselectForAgent`/`ClearAgentSelection`/`GetAgentSelection` delegate to `WorkflowSelection.For(tree)`. `SelectForAgent` is a union (`Add`), `DeselectForAgent` removes through `RemoveFromAny`; `Set`/`Clear` on the channel update both GUI and Agent views. `RemoveFromAny` releases detached nodes through the channel's reverse owner table.

⚙ **The frame shows from two nodes up.** `IsFrameVisible` requires `Count >= 2`; selection state, node highlight and hit-testing do not check count beyond that. `selection.GetBounds(FramePadding)` (or `NodeGroup.Bounds`) is already in collapsed canvas-local coordinates — assign it directly to the frame properties.

⚙ **Link operations never touch the node selection.** Selecting/hovering/right-clicking/deleting a link leaves node members intact; a link's selected appearance is separate host view state.

## Host view model and gestures

`Examples/Workflow/Common/Lib/ViewModels/Workflow/NodeSelectionViewModel.cs` is the reference host view over the channel: it exposes the collapsed frame/marquee bindable properties, `IsSelected(node)`, `ContainsFramePoint(x, y)`, `IsMarqueeActive` and `SelectedNodes` (from `selection.Nodes`). Subscribe to the tree's input relay (`((IInputEvents)tree.GetHelper()).Input`) and keep only transient gesture state in the host.

| Event | Do |
| --- | --- |
| `PointerPressed`, left, `Alt`, over canvas | Clear the old selection, `PreventDefault`, start a marquee at the collapsed point, wait for the drag threshold, claim pointer capture with `WorkflowInput.CapturePointer(owner, scope)`, push an Escape cancel scope. |
| `PointerPressed`, left, on a selected node or its slot | Do not clear or replace the group: let the node's own drag / slot's own connection drag run. |
| `PointerPressed`, left, inside the visible group frame on blank canvas / a non-selected element (capture maps it to `Target is null`) | `PreventDefault`, keep the selection, start a group drag with `NodeMoveGesture.Begin(tree, selection.Nodes)` and push an Escape cancel scope. |
| `PointerPressed`, left, on an unselected node/link or blank canvas | Do not enter the group-selection path and do not clear; the target's own behavior runs. |
| `PointerPressed` on blank canvas, `ClickCount >= 2`, **any left/right button** | Cancel the active gesture step if any, then `selection.Clear()`; single blank click never clears. |
| `PointerPressed`, right | Never cancel the selection; open the node's own menu or the group menu on a selected node / frame body. |
| `PointerMoved` | Update marquee bounds once movement passes a small threshold; during group drag flush `NodeGroup.Move(new Offset(dx, dy))` at frame cadence with the already-collapsed delta, then refresh the frame and call `WorkflowInput.RequestOverflow` with the padded frame bounds. |
| `PointerReleased`, left | Marquee: select every node whose world bounds intersect the marquee. Group drag: flush pending delta, commit `NodeMoveGesture` (one undo step when net displacement is non-zero), release the gesture scope. |
| `PointerExited` | Ignore exits with non-null `Target`; when `Target is null` cancel a marquee or finish/commit a group drag. |

⚙ **Select by world bounds, draw in collapsed coordinates.** Pointer positions arrive collapsed; expand them with `new Anchor(x, y, 0).Expand(tree.Layout.Scale)` only for hit testing against `node.GetWorldAnchor()` / `GetWorldSize()`. The frame, marquee bounds and `NodeGroup.Bounds` stay collapsed. Check presses against `tree.GetHelper().Viewport` first.

⚙ **Group drag is undoable once.** `NodeGroup.Move` is non-submitting; the host commits exactly one `NodeMoveGesture` at release/cancel/pointer-capture loss/unload. Zero net movement submits nothing. Cancelling a drag does **not** roll back positions — the lower layer self-checks for net change and commits it as one atomic undo step.

⚙ **Group drag keeps the selection visible through the overflow region detector.** Send overflow each flush; pointer press clears the previous active request and drive:

```csharp
var expected = selection.GetBounds(FramePadding); // collapsed canvas-local, actual component geometry
input.RequestOverflow(new SurfaceOverflowContext
{
    Context = selection,
    CurrentViewport = currentViewport,
    ExpectedViewport = expected,
    Actions = SurfaceOverflowActions.ExpandCanvas | SurfaceOverflowActions.Scroll,
});
```

Use `selection.GetBounds(...)` (or the rendered frame bounds), never the pointer position, as `ExpectedViewport`. The default `ISurfaceOverflowRegionDetector` treats the area outside the viewport as the overflow region: when the selection frame extends past an edge it returns a per-axis drive ramped to full within 10% of the viewport span beyond the edge; the backend smooths the drive (`DriveSmoothing` = 0.25, max step 2% of the viewport span per step) and a FixedUpdate ticker keeps detecting and scrolling while the frame stays in the region — even when the pointer is held still. Axes without overflow receive no drive and are not expanded. `ExpandCanvas` completes first, growing each needed side by `max(excess, DefaultPanExtendRatio × axis extent)` until the scroll targets are reachable, then `Scroll` writes those targets. Each `OverflowStepped` result that moved the viewport local origin should move the group by the same local delta (keeping it on screen inside the region) and call `UpdateOverflowExpectedViewport` with the new frame bounds; then the FixedUpdate ticker keeps pulling the group outward while the user holds still, until the group is dragged out of the region or the drag ends. Call `ClearOverflowRequest()` (or `clearOverflowRequest()` from TS) when the group drag ends; the route also clears on pointer release. `resetOverflowDrive()` only clears the smoothed drive and keeps the active request/ticker alive. In the TS Full demo, pressing an unselected node does not enter the group selection channel; dragging a node also sends overflow with the node bounds as `ExpectedViewport` and follows the same `surface.overflow` event. Razor/Blazor group drag must rebase the JS optimistic `baseLeft/baseTop` when server `setNodePosition` or selection-frame styles arrive, so overflow-driven group movement is visible while the pointer is stationary. Assign a custom `ISurfaceOverflowRegionDetector` to `WorkflowInput.OverflowRegionDetector` to change detection zones, or pass a custom `ISurfaceOverflowHandler` to replace the handler.

⚙ **Frame interaction layers and gesture ownership.** A transparent blocker covers only the frame rectangle, above non-selected content and below selected nodes/slots, with the frame border on top; inside the frame only selected nodes/slots stay interactive, frame-body left drag moves the group, right click opens the group menu, and double click clears the selection like blank canvas; covered non-selected nodes/slots/links get no hit, hover or context actions, while content outside the frame keeps normal hit testing. An active gesture owns the pointer until release/cancel/loss: overlays such as the minimap never steal moves or releases; hosts without native capture call `WorkflowInput.BeginPointerGesture()`/`EndPointerGesture()` and bypass their minimap-source filter while `IsPointerGestureActive`. An active connection drag resolves target slots geometrically, so it can drop on slots under the frame or on unselected nodes.

⚙ **The frame is a background plate, not a button.** Draw it input-transparent and block non-selected elements beneath it while visible (hit-test disable on non-selected node views, capture scope mapping non-selected targets inside the frame to the tree). Selected nodes/slots keep their own targets. Adapters exclude presses whose source is inside `MinimapOverlay`, and hosts exclude HUD/scrollbars/sidebars so chrome never clears the selection.

⚙ **The marquee background owns the pointer while active.** Keep a transparent hit-test layer over the canvas bound to `IsMarqueeActive`; the pointer capture sends events only to the tree so crossing components cannot highlight, drag or click underneath.

## Escape preset

⚙ **Adapters and `Core.WebAssembly` register the preset; hosts do not bind another Escape.** Call `WorkflowInput.For(tree).EnableEscapePreset()` while attaching a surface. Keys reaching `WorkflowInput.Route(KeyEventArgs)` skip the preset when a subscriber called `PreventDefault` or the event is an auto-repeat.

⚙ **Register each transient step with `PushCancelScope(Func<bool>)`.** The closure returns `true` when it cancelled an active step and `false` when already finished (removed from the stack). Returned `IDisposable` removes the scope when the step ends normally. Observed order on Escape:

1. topmost active scope is cancelled (`EscapePresetAction.CancelledStep`) — e.g. marquee, group drag (kept movement committed as one undo step), Core connection drag, host menu/tool/link drag;
2. only when no step was cancelled is `WorkflowSelection.For(tree)` cleared (`EscapePresetAction.ClearedSelection`); clearing selection never enters undo history;
3. otherwise `EscapePresetAction.None`.

⚙ **A host that consumes Escape itself must not also run the preset on the same press.** For example the Razor surface closes its open link menu on Escape and returns before `RouteKeyAsync`; otherwise the same key would close the menu and clear the group selection.

## Group actions

```csharp
var group = tree.SelectGroup(selection.Nodes, margin: FramePadding);
selection.Clear();
var deleted = group.Delete();                    // one undo step for nodes + touching links

var fork = tree.SelectGroup(selection.Nodes, margin: FramePadding);
var result = fork.Fork(new Offset(80, 80));      // relative copy, one undo step
selection.Set(result.Nodes);                     // selection moves to the copies
```

⚙ **Clear before deleting.** Deleting removes nodes and raises collection changes; clear the channel first so frame/views do not refresh removed nodes. `group.Delete()` skips detached/foreign nodes and `Deleting` vetoes.

⚙ **Fork copies only the selected group.** Internal links are copied; cross-boundary links stay. Both `Offset` (canvas-local delta) and `Anchor` (expanded group top-left) overloads are collapsed-frame inputs. Select `result.Nodes`, not the originals.

## Wiring the view

⚙ **One selection channel per tree.** Do not keep a separate `HashSet<INodeComponent>` for GUI vs Agent or a second frame refresh subscription; bind node highlight to `IsSelected(node)` (which is the channel for both GUI and Agent focus) and frame visibility to the `>= 2` rule.

⚙ **Re-bind on tree replacement.** `WorkflowInput.For(tree)` and `WorkflowSelection.For(tree)` belong to the tree instance; when a new tree is assigned, the host input subscriptions rebind and the new channel starts empty. Dispose releases pointer capture and drops gesture scopes.

⚙ **Chrome is not canvas.** Surface behaviors may forward presses from the whole host; exclude minimap/HUD/scrollbar/sidebar sources before selection gestures so interactions there keep the selection.

## Checking your work

⚙ At zoom other than 100%, Alt-drag over part of a node and drag the frame: marquee/frame stay glued to the pointer and nodes move by the displayed distance; one Undo restores the group.

⚙ With a group selected: single-click blank canvas and links keep the selection; double-click blank canvas with left or right button clears it; clicking a selected node keeps the group; right-click opens the menu while keeping the group.

⚙ With the context menu open, first Escape closes the menu and keeps the selection; second Escape clears the group selection; Escape during a group drag stops the drag, keeps the moved positions and Undo restores them in one step.

⚙ Drag a group past the viewport edge: the canvas expands when needed and the viewport scrolls just enough to keep the padded frame fully visible.

⚙ Remove / delete / reparent a selected node and replace the tree: it leaves the channel automatically; load/reset a new tree and the selection is empty.

## Reference

⚙ [input.md](input.md) — the relay, routed pointer arguments, Escape preset and overflow pipeline.  
⚙ [canvas-math.md](canvas-math.md) — collapsed/world frames, `Expand` / `Collapse`, and `Viewport`.  
⚙ [view-layer.md](view-layer.md) — surface transforms, separate input subscriptions and the veto handle.  
⚙ [toolbox-drop.md](toolbox-drop.md) — another host-side gesture built on the same input relay.
