# Windows Forms — workflow surface

⚙ **Reference implementation:** `Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/` — the tree, node, slot
and link views are markup; the tree is a whole visual tree hosted in a `VisualHost`, and zoom is the shared
`Layout.Scale` collapse applied through the templates' `Viewbox`. `GridDecorator`, `MinimapOverlay` and `CustomTemplateSelector` are code-only. The Full demo at
`Examples/Workflow/WinForms/Demo/` keeps the same surface subtree inside a visual workbench shell: one
`VisualHost`, the surface view sets its own `DataContext` to the tree, and the title strip, sidebar, inspector,
dialogs and status bar are all Easel XAML too.

## Runtime reference is external

The visual XAML runtime is **Easel**, not a WinForms platform XAML. The full runtime guide — controls,
layout, resources/styles, bindings, themes, visuals, 3D, animation contract, diagnostics and pitfalls — is the
companion `easel-build-winforms-xaml-ui` skill (distributed with Easel; in a source checkout at
`SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`).

The workflow-specific markup (behaviors, node/slot/link parts, `ViewPool`, connection previews) is in
[winforms-xaml.md](winforms-xaml.md). This page summarizes the workflow surface.

## Writing the surface

Project setup (the Easel generator, `AdditionalFiles`, the markup namespace and base class) and the surface contract are in [winforms-xaml.md — Required project shape](winforms-xaml.md#required-project-shape) and [winforms-xaml.md — Surface](winforms-xaml.md#surface).

## Links — one LinkView per link

⚙ `LinkTemplate` builds one `LinkView` per link; the view sets `UnboundedHitTest = true` so Easel's `Bounds`-based damage cull does not drop it in the negative-world quadrants (the box is canvas-sized and starts at 0,0), while hit-testing stays off. The Trimmed demo's `LinkView` also declares and paints the hover properties; the generated template ships the passive view only. The link markup contract — endpoint bindings, `LineColor` / `LineThickness`, `PublishCurve`, canvas-local curves and the 6-unit hit radius — is in [winforms-xaml.md](winforms-xaml.md#node-slot-and-link).

⚙ **`-lc` changes the generated `LinkView`, not the tree's inline `LinkTemplate`.** The tree hardcodes `LineColor="#DDFFFFFF"`; see [winforms-xaml.md](winforms-xaml.md#node-slot-and-link). The Full demo writes the colours at the adapter layer instead, through `WorkflowSurfaceBehavior.VisualLinkColor` / `VisualLinkThickness` / `VisualLinkHoverColor` / `VisualLinkGlow`.

## Input

All workflow input goes through Core's route, `WorkflowInput.For(tree)`; subscribe `((IInputEvents)vm.GetHelper()).Input.*` rather than per-control mouse events. The adapter-side routing, target resolution and focus rules are in [winforms-xaml.md](winforms-xaml.md#input-route). The input family (`IInputEvents`, the pointer/key arguments) lives in `VeloxDev.WorkflowSystem.Input`; `WorkflowInput` stays in `VeloxDev.WorkflowSystem`.

## Adding your own content to a node

Put content inside the node card's visual tree; the template's `Viewbox` scales the fixed design grid to the node's collapsed size (`1 / Scale` of the world size). See [winforms-xaml.md](winforms-xaml.md#node-content-zoom-and-dpi).

## Zoom and pan

⚙ **Zoom is the shared collapse factor.** Ctrl+wheel writes `Layout.Scale` (zoom-in is `Scale /= 1.1`,
zoom-out `×= 1.1`, clamped `0.1..10`) through the same five-step commit chain as the other adapters, keeping
the world point under the viewport centre fixed. Node and link views bind the collapsed `Anchor` / `Size`, and
each node template's `Viewbox` scales its design grid by `1 / Scale`; `PART_Canvas.Transform` carries only the
translation `ActualOffset + ruler band`, no scale matrix.

⚙ **`Anchor` / `Size` follow the shared two-frame model.** Their getters return collapsed values; setters and
`SetAnchorCommand` / `SetSizeCommand` store world values; `GetWorldAnchor()` / `GetWorldSize()` read the stored
values. `SurfaceToWorld` / `WorldToSurface` convert a host point through `canvas.PointFromSurface` /
`PointToSurface` and the live `Scale`.

⚙ **Scroll offsets live on `PART_ScrollViewer`.** `PART_Canvas` is sized to `Layout.ActualSize`; the surface
uses native scrolling with the viewer's own wheel handling off (`IsScrollInputEnabled=false`,
`IsExternalScroll=false`) and routes wheel and pan through `SurfaceScrollerCore`. Dragging or scrolling past an
edge grows the canvas through `ClampScrollOffset`, and `EnsureNegativeCover` keeps negative world content
reachable. After changing the canvas size or `Scale`, the surface runs Easel's lazy layout before reading the
scroll limits.

⚙ **The visual path runs per-monitor DPI.** `VisualHost` lays the tree out in logical DIPs and paints at
`DeviceDpi/96`; the surface converts physical client sizes and decoration offsets through `DpiScale`, so a
260-unit card is 260 DIPs (390 physical at 150%) like WPF. Grid/ruler/minimap/scroll-bar metrics scale by the
same factor.

⚙ **Surface API calls take the surface's visual root.** `GetZoom(treeView)`, `SurfaceToWorld` /
`WorldToSurface(treeView, …)`, `GetWorldViewport` / `SetWorldViewport`, `ProcessWheel` and `Refresh` all take a
`VisualElement` root; there are no `VisualHost` overloads.

⚙ **The surface reports a collapsed viewport to the tree** through `SurfaceMetricsPush.PushViewport`:
`Viewport = scroll − ActualOffset` (canvas-local), and `ViewportOffset` persists the same value.

⚙ **The virtualize inset follows the ruler band.** `SurfaceMetricsPush.PushGrid` forwards the decorator's
`RulerBand` to `tree.SetVirtualizeInset(left: band, top: band)`; a self-hosted surface that writes `Viewport`
itself passes the reserve explicitly, or it culls nodes still visible under the ruler.

## The link context menu

The template declares `VisualContextMenu x:Key="LinkContextMenu"` and points its root at it with `LinkMenuKey`; `SetLinkMenuBuilder` is only for dynamic or code-only menus. The resource example and the builder form are in [winforms-xaml.md](winforms-xaml.md#link-context-menu).

## Item templates — `VeloxDev.WinForms.Templates`

**Generates** `.xaml` + `.xaml.cs` for node, slot, link and tree, and a `.cs` for selector, decorator and
minimap.

| Item | Shape | You supply |
| --- | --- | --- |
| tree | visual `UserControl` with visual `GridDecorator > ScrollViewer > Canvas`; hosted in a generic `VisualHost` | the palette, the visual selector resource, the link colours/width, and the link menu's `VisualMenuItem`s |
| node | visual `UserControl` root: `Viewbox > Grid 260×180`, chrome `Border`, title, `PART_InputSlot`, `PART_OutputSlots` ItemsControl | the card shell, title and port-row template |
| slot | visual `UserControl` with an `Ellipse`; its fill and stroke use the slot colour symbols | glyph and colours |
| link | visual `UserControl` with endpoint DPs and `OnRender`; publishes its curve | curve drawing and colors |
| selector | code-only `VisualTemplateSelector` | item type → view mapping |
| decorator | code-only `GridDecorator` | grid/ruler metrics |
| minimap | code-only visual overlay | the minimap frame |

The XAML runtime rules (generator setup, root rules, resources, bindings, styles, themes, 3D, animation
contract) are in the Easel skill; the workflow markup contract (behaviors, parts, `ViewPool`, preview) is in
[winforms-xaml.md](winforms-xaml.md).
