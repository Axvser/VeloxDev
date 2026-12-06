# Windows Forms — workflow surface

`VeloxDev.WinForms` · targets `netframework4.6.1;net5.0-windows;netcoreapp3.0;net8.0-windows`

⚙ **Reference implementation:** `Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/` — the tree, node, slot
and link views are markup; the tree is a whole visual tree hosted in a `VisualHost`, and one camera matrix
scales the graph. `GridDecorator`, `MinimapOverlay` and `CustomTemplateSelector` are code-only. The Full demo at
`Examples/Workflow/WinForms/Demo/` keeps the same surface subtree inside a visual workbench shell: one
`VisualHost`, the surface view sets its own `DataContext` to the tree, and the title strip, sidebar, inspector,
dialogs and status bar are all Easel XAML too.

⚙ **"Trimmed" means *minimal demo*, not a publish setting:** [the rule in SKILL.md](../../../SKILL.md#checking-your-work).

## Runtime reference is external

The visual XAML runtime is **Easel**, not a WinForms platform XAML. The full runtime guide — controls,
layout, resources/styles, bindings, themes, visuals, 3D, animation contract, diagnostics and pitfalls — is the
companion `easel-build-winforms-xaml-ui` skill (distributed with Easel; in a source checkout at
`SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`).

The workflow-specific markup (behaviors, node/slot/link parts, `ViewPool`, connection previews) is in
[winforms-xaml.md](winforms-xaml.md). This page summarizes the workflow surface.

## Project shape

The consuming project needs Easel's XAML generator and every `.xaml` registered as an `AdditionalFiles` item.
`VeloxDev.WinForms` brings the `WinForms.Easel` runtime; the generator is a separate analyzer package:

```xml
<ItemGroup>
  <AdditionalFiles Include="**/*.xaml" />
</ItemGroup>
<ItemGroup>
  <PackageReference Include="WinForms.Easel.Generator" Version="*" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

The full Easel runtime guide is the companion `easel-build-winforms-xaml-ui` skill; this page and
[winforms-xaml.md](winforms-xaml.md) carry what the workflow surface needs. The workflow markup also needs this namespace:

```xml
xmlns:local="clr-namespace:MyApp.Views"
xmlns:behaviors="clr-namespace:VeloxDev.WorkflowSystem.AttachedBehaviors;assembly=VeloxDev.WinForms"
```

A visual view's code-behind names the base with its full namespace:

```csharp
public sealed partial class TreeView : Easel.Visuals.Controls.UserControl
```

Unprefixed XAML types resolve to Easel (`Easel.Visuals.Controls`, `.Controls.Shapes`, `.Visuals`, then the
shared primitives); `local:` is your namespace. Native WinForms content is always an HWND island: declare it
with `<native:Foo>` or `NativeControlHost.Child` and see the Easel skill's controls reference for layout,
snapshot and `CornerRadius` behavior.

## Writing the surface

The attached properties, the `VisualHost` creation, the `DataContext` rule, the `PART_*` tree markup and the generated view roles are documented once in [winforms-xaml.md](winforms-xaml.md#surface). The visual root and `DataContext` contract is summarised there; do not keep a second copy here.

## Links — one LinkView per link

⚙ `LinkTemplate` builds one `LinkView` per link. The view sets `UnboundedHitTest = true` so Easel's `Bounds`-based damage cull does not drop it in the negative-world quadrants (the box is canvas-sized and starts at 0,0); hit-testing stays off. The template binds `StartLeft` / `StartTop` / `EndLeft` /
`EndTop` to `Sender.Anchor.*` / `Receiver.Anchor.*` and `CanRender` to `IsVisible`; the surface writes
`LineColor` / `LineThickness` / `IsVirtual` and, on the view bound to `WorkflowInput.HoveredLink`,
`HighlightColor` / `HighlightThickness` / `IsHighlighted` when that view declares them; the view draws the cubic and calls `PublishCurve`
in `OnRender`. The Trimmed demo's `LinkView` (`Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/LinkView.xaml.cs`)
declares those hover properties and paints them; the generated template ships the passive view only.

⚙ **Curves are world-space.** `Start/End` are world coordinates and the published curve is the same object Core
hit-tests; the camera transform is applied only while painting. Do not publish screen coordinates.

⚙ **The hit radius is 6 world units; the camera makes its on-screen reach scale with zoom.** It is the painted stroke, not the view's box; a
link view sets `IsHitTestVisible = false` so it never swallows canvas gestures.

## Input

All workflow input goes through Core's route, `WorkflowInput.For(tree)`; subscribe `((IInputEvents)vm.GetHelper()).Input.*` rather than per-control mouse events. The adapter-side routing, target resolution and focus rules are in [winforms-xaml.md](winforms-xaml.md#input-route).

## Adding your own content to a node

Put content inside the node card's visual tree and let the camera matrix scale it; the template's `Viewbox` only fits its fixed design grid into the card box. See [winforms-xaml.md](winforms-xaml.md#node-content-zoom-and-dpi).

## Zoom and pan

⚙ **The visual path zooms one matrix.** Wheel-up is `zoom *= 1.1`, zoom-out is `/ 1.1`, clamped to `0.1..10`;
the world point under the pointer stays fixed. At 68% the entire graph — cards, text, glyphs and links — is
68%. The camera matrix is the only zoom transform; there is no per-card `Collapse`. (The node template's
`Viewbox` fits a fixed design grid into the card box; it does not scale with zoom.)

⚙ **The visual path runs per-monitor DPI.** `VisualHost` lays the tree out in logical DIPs and paints at
`DeviceDpi/96`; the surface converts physical client sizes and decoration offsets through `DpiScale`, so a
260-unit card is 260 DIPs (390 physical at 150%) like WPF. Grid/ruler/minimap/scroll-bar metrics scale by the
same factor.

⚙ **Camera calls take the surface's visual root.** `GetZoom(treeView)`, `SetPan(treeView, …)`,
`SurfaceToWorld` / `WorldToSurface(treeView, …)`, `GetWorldViewport` / `SetWorldViewport`, `ZoomAt`,
`ProcessWheel` and `Refresh` all take a `VisualElement` root; there are no `VisualHost` overloads.

⚙ **The camera reports its world viewport to the tree**, so Core's visible set follows pan/zoom:
`Viewport = (-(pan+content)/zoom, size/zoom)`.

⚙ **The virtualize inset follows the ruler band.** The surface forwards the decorator's `RulerBand` to
`tree.SetVirtualizeInset(left: band, top: band)`; a self-hosted surface that writes `Viewport` itself passes the
reserve explicitly, or it culls nodes still visible under the ruler.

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
