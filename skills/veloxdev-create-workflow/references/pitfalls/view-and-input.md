# Pitfalls — input, links and the surface

Failures the repository has actually hit. Each entry names the symptom, the rule it violates, and the fix. The correct rules are in [input.md](../practices/input.md), [view-layer.md](../practices/view-layer.md) and [canvas-math.md](../practices/canvas-math.md).

## A click near a link misses

**Symptom:** the pointer is next to a painted line, but the link does not answer.

**Cause:** the curve was never published, was retracted, or the point is outside the hit radius; a node card may also be covering the point; the coordinates may be in a different space than the published curve.

**Fix:** publish the curve you draw, retract only on the paths that draw nothing, and pass `WorkflowInput.HitRadius` when resolving. Check that the curve and the query are in the same coordinate space; check the node-occlusion rule and the link's own ports.

## The wheel scrolls the wrong surface, or does not scroll at all

**Symptom:** the wheel scrolls a child control, the page, or nothing.

**Cause:** the adapter's wheel hook did not receive the event, or a subscriber set `PreventDefault` and did not call `Scroller.ScrollBy`, or the delta sign was inverted. An inner `ScrollViewer` consuming the wheel while it still has room in that direction is by design; the adapter problem is when the wheel is swallowed after that viewer reaches its edge.

**Fix:** take the wheel at the adapter's hook; when you refuse the default, scroll through `WorkflowInput.Scroller`; remember `DeltaY` positive is away from the user while `ScrollBy`'s X positive is towards the content on the right. A child that consumes only until its edge is not the bug.

## Ctrl+wheel does not zoom

**Symptom:** the wheel scrolls instead of zooming.

**Cause:** the zoom handler is attached in the wrong routing phase (WinUI has no preview phase; hook the `ScrollContentPresenter` when it exists, otherwise the Canvas, with `handledEventsToo: true`), or a `PreventDefault` on `PointerWheelChanged` suppressed both the scroll and the zoom. A Canvas-only hook loses the wheel over the presenter's blank/negative-offset area.

**Fix:** follow the platform's hook in [new-adapter.md](../practices/new-adapter.md#5-zoom-hook). Hook the `ScrollContentPresenter` first on WinUI and re-evaluate after the template settles. The zoom is routed first; a refusal of the wheel refuses both.

## Pan and zoom fight each other on MAUI

**Symptom:** a pan or pinch is claimed by the platform scroll viewer and by the camera, so the canvas stutters or jumps.

**Cause:** the Windows `ScrollViewer`'s `ManipulationMode` was restored to `System` (or to the translation axes); the platform gesture then competes with the adapter's pointer-driven pan.

**Fix:** leave `ManipulationMode` as the adapter sets it (`None`), so the programmatic `ChangeView` is the sole scroll driver. See [gui/maui.md](../practices/gui/maui.md#zoom).

## A key chord does not reach the tree

**Symptom:** Ctrl+Z works over one component and not another, or only after clicking the canvas.

**Cause:** the subscription is on a component's helper instead of the tree's, or the surface never took focus, or a `TextBoxBase` handled the key first.

**Fix:** subscribe the tree helper — the route always ends there. Let the surface take focus on press outside a text editor. For a locally owned chord, set `StopPropagation` in a nearer subscriber.

## Hover stays on a link after the pointer leaves it

**Symptom:** a link stays highlighted while the pointer is over a popup.

**Cause:** hover bookkeeping ran while the popup was open.

**Fix:** set `WorkflowInput.IsSuspended` while the menu is up and clear it on close. The route still delivers events; only `PointerTarget` pauses.

## The connection preview does not follow the pointer

**Symptom:** the rubber band draws, but the candidate slot never lights up or the stage stays `Started`.

**Cause:** the adapter is not feeding the candidate, or an async check never refreshes its verdict.

**Fix:** on every pointer move while `VirtualLink.IsVisible`, call `StandardSetPreviewReceiver(SlotHitTestEx.HitTest(tree, x, y))`. When an asynchronous verdict lands, call `StandardRefreshConnectionPreview()`; the same candidate is not re-validated every frame.

## A `PreviewValidating` rejection cancels the drag

**Symptom:** the drag ends when a host rejects a candidate.

**Cause:** the host treated `e.Reject` as a release-time veto and also cancelled the gesture.

**Fix:** `Reject` reddens the candidate for this preview only; the drag continues and the release-time `Connecting` / `ValidateConnection` decision is unchanged. Cancel nothing in the handler.

## Links draw but cannot be hovered or deleted on MAUI

**Symptom:** the overlay paints, but no pointer interaction reaches a link.

**Cause:** the link view's `InteractionSource` is unset. The overlay itself is input-transparent; it hooks the element named there.

**Fix:** keep `x:Name="Root"` and bind `InteractionSource="{x:Reference Root}"` (or the tree view) on the link view. See [gui/maui.md](../practices/gui/maui.md#item-templates--veloxdevmauitemplates).

## Dragging a palette tool cancels when the pointer crosses a node

**Symptom:** a drag from a toolbox arms and shows its preview, then stops or disappears as soon as the pointer passes over a node or a link; the drop works only along paths that cross nothing.

**Cause:** the gesture cancelled on the tree helper's `PointerExited`. The route synthesizes `PointerExited` (with `Target` set to the component left) whenever the pointer changes target, in addition to the surface adapter reporting the pointer leaving the host.

**Fix:** cancel the session only when `e.Target is null`; ignore exits with a non-null `Target`. See [toolbox-drop.md](../practices/toolbox-drop.md).

## A toolbox drag never reaches the canvas route

**Symptom:** dragging a tool from the sidebar to the canvas shows no preview and creates nothing, although the row highlights; or the drag only works on adapters whose input is attached to the whole host.

**Cause:** the adapter's pointer listeners cover only the surface subtree (the canvas/scroller). Presses and moves over the sidebar never enter `WorkflowInput.For(tree)`.

**Fix:** forward the host's press, move and release into the same tree route using `IInputEvents`/`WorkflowInput` with canvas-local coordinates (the pointer position the canvas's own frame produces), or expose a small host-pointer route on the adapter and call it from the demo; see [toolbox-drop.md](../practices/toolbox-drop.md).

## A WPF toolbox row never starts the drag

**Symptom:** pressing a row in a WPF tool tree does not arm the drag; moving to the canvas does nothing.

**Cause:** the `TreeViewItem` style set `Focusable="False"`, so mouse-down selection never fired the selection change the drop session listens to.

**Fix:** leave the row focusable and hide the focus chrome with `FocusVisualStyle="{x:Null}"`; bind `TreeViewItem.IsSelected` two-way to the tool item's generated `IsSelected` property. See [toolbox-drop.md](../practices/toolbox-drop.md).

## Dragging the minimap clears a node multi-selection

**Symptom:** Alt-drag selects a group of nodes; dragging the minimap (or touching the HUD) clears the selection, and pressing inside the frame under the minimap can start a group drag instead of navigating.

**Cause:** host surface input that forwards every press from the whole workbench (needed for sidebar/toolbox input) also forwards presses on overlays and scroll bars into the tree's selection handler, where they look like blank-canvas presses.

**Fix:** adapters exclude pointer events whose source is inside the resolved `MinimapOverlay` part (`WorkflowSurfaceBehavior` on WPF/Avalonia/WinUI/WinForms, `WorkflowMinimapOverlay.IsMinimapSource` on MAUI) before routing; a host that forwards overlay presses must do the same before clearing the selection or starting a marquee or group drag. The minimap layer fills the whole surface, so test its real drawn hit area (`HitTestContent` / `MinimapPipeline.HitTest`), not the element's `Bounds`; comparing `Bounds` treats every canvas press as a minimap press and kills panning and marquee selection too. See [node-selection.md](../practices/node-selection.md#wiring-the-view).

## Picker / ComboBox never opens inside a MAUI node card

**Symptom:** clicking a `Picker` (WinUI `ComboBox`) inside a node card flashes or does nothing; the dropdown never stays open.

**Cause:** the MAUI surface's platform pan handler captures the pointer on every press over the surface, and the link overlay's press handler moves focus to the surface root; neither skips presses whose original source is an interactive control.

**Fix:** skip interactive controls (`ButtonBase`, `TextBox`, `ComboBox`/Picker, `ToggleSwitch`, `RangeBase`, date/time pickers) before capturing the pointer for panning and before focusing the surface root on press. See [new-adapter.md](../practices/new-adapter.md#writing-the-adapter).

## A marquee cancels when the pointer crosses a node or link

**Symptom:** an Alt-drag marquee stops or clears as soon as the pointer passes over a node card or link, and elements under the marquee still highlight or receive clicks.

**Cause:** the pointer route still targets the component under the pointer while the gesture is active, and an adapter exit reported for a child boundary looks like the pointer leaving the surface.

**Fix:** claim the route with `WorkflowInput.CapturePointer(owner, scope)` on the Alt press (including the press itself while it lands in the viewport), add a host hit-test blocker while `IsMarqueeActive`, release the capture on release/cancel/exit, and make adapter pointer-exit checks ignore transitions that remain inside the host bounds. See [node-selection.md](../practices/node-selection.md#host-view-model-and-gestures).

## The group menu does not open over negative canvas coordinates on MAUI

**Symptom:** right-clicking blank canvas inside the selection frame does nothing when the pointer's canvas-local X or Y is zero or negative (the frame lies at or before the canvas origin).

**Cause:** two canvas-local traps compound. The translated canvas's layout bounds start at zero, so `RightTapped` attached to the canvas never receives pointer events over its negative-coordinate overflow (nodes still hit-test because they are children; blank canvas falls through to the surface border). A flyout anchored to the canvas also receives a non-positive local point as `FlyoutShowOptions.Position`.

**Fix:** attach `RightTapped` to the surface-border platform view that covers the whole viewport (with `handledEventsToo: true`), not to the canvas. Keep `e.GetPosition(canvas)` for node and frame hit testing, but anchor the flyout to the root view and pass `e.GetPosition(root)` as `FlyoutShowOptions.Position`. Root coordinates inside the window stay non-negative; other demos attach to the root or anchor to the pointer / screen and do not share this failure. See `Examples/Workflow/MAUI/Demo/Controls/Workflow/WorkflowView.xaml.cs` (`OnRightTapHostHandlerChanged`, `OnNativeCanvasRightTapped`).

## A link menu acts on the wrong link

**Symptom:** the menu opens for one link, but its command runs against another or none.

**Cause:** the menu's data context was not set to the pressed link (WinUI's `MenuFlyout` has no `DataContext` and needs per-item assignment), or the link left the tree while the menu was open.

**Fix:** bind each entry to the pressed link; close the menu when `GetHelper().LinkRemoved` names that link. On WinUI, feed each `MenuFlyoutItem.DataContext` individually.

## A pooled link keeps animating its previous link

**Symptom:** a recycled link shows the old flow, hover or curve.

**Cause:** the view was rebound without unsubscribing from the tree's flow clock or the old component's input events.

**Fix:** unsubscribe on detach / rebind, retract the published curve with `PublishCurve(null)`, and reset the view's own state (highlight, flow scalars) when the `DataContext` changes.

## The flow band stutters while the canvas moves

**Symptom:** the travelling highlight jumps or freezes during pan or zoom.

**Cause:** a second writer is re-seating the band's position while the flow cycle owns it.

**Fix:** let the flow cycle own the offsets; re-aim the gradient and re-colour the shoulders when the endpoints change, without writing the phase. See [the animation skill's flow reference](../../../veloxdev-create-animation/references/practices/flow.md).
