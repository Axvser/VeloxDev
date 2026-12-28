# WinForms XAML — the workflow surface

`VeloxDev.WinForms` renders the workflow tree with **Easel**, its own visual XAML runtime: one `VisualHost`
(HWND), `VisualElement` controls, a Roslyn generator for `.xaml`, and the adapter's attached behaviors binding
that view layer to the workflow model.

**For the runtime itself — controls, layout, styles, resources, bindings, themes, visuals, 3D, animation
contract, diagnostics and pitfalls — read the companion `easel-build-winforms-xaml-ui` skill (distributed with
Easel; in a source checkout at `SubRepos/Easel/skills/easel-build-winforms-xaml-ui/SKILL.md`).**
This page only covers the workflow-specific parts: the surface behavior, node/slot/link templates, `ViewPool`,
connection previews and the template pack.

## Required project shape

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

The workflow markup also needs this namespace:

```xml
xmlns:local="clr-namespace:MyApp.Views"
xmlns:behaviors="clr-namespace:VeloxDev.WorkflowSystem.AttachedBehaviors;assembly=VeloxDev.WinForms"
```

A visual view's code-behind names the base with its full namespace:

```csharp
public sealed partial class TreeView : Easel.Visuals.Controls.UserControl
```

Unprefixed XAML types resolve to Easel (`Easel.Visuals.Controls`, `.Controls.Shapes`, `.Visuals`, then the shared primitives); `local:` is your namespace. Native WinForms content is always an HWND island: declare it with `<native:Foo>` or `NativeControlHost.Child` and see the Easel skill's controls reference for layout, snapshot and `CornerRadius` behavior.

The item-template pack generates the tree, node, slot and link views plus the code-only selector/decorator/
minimap. See [templates.md](../templates.md) for the commands; this page explains how the markup connects to
the model.

## Surface

The whole workflow tree is visual. `WorkflowSurfaceBehavior` is declared on the generated tree's **visual
root**, exactly like the other GUI adapters; Easel injects the hosting `VisualHost` through
`IVisualHostBehavior`, so no host-side wiring is needed:

```xml
<local:TreeView x:Class="MyApp.Views.TreeView"
                behaviors:WorkflowSurfaceBehavior.IsEnabled="True"
                behaviors:WorkflowSurfaceBehavior.CanvasName="PART_Canvas"
                behaviors:WorkflowSurfaceBehavior.ScrollViewerName="PART_ScrollViewer"
                behaviors:WorkflowSurfaceBehavior.GridDecoratorName="PART_GridDecorator"
                behaviors:WorkflowSurfaceBehavior.MinimapOverlayName="PART_MinimapOverlay"
                behaviors:WorkflowSurfaceBehavior.PointerPressSourceName="PART_SurfaceBorder"
                behaviors:WorkflowSurfaceBehavior.ZoomEnabled="True"
                behaviors:WorkflowSurfaceBehavior.LinkMenuKey="LinkContextMenu" />
```

```csharp
var treeView = new TreeView();                       // visual UserControl (generated tree item)
var host = new VisualHost { Dock = DockStyle.Fill, Root = treeView, DataContext = tree };
shell.Controls.Add(host);                             // host DataContext inherits into the tree root
```

To declare the window itself in XAML, derive it from `Easel.Visuals.Window` and assign the same visual root to
`Content`; the Easel skill's Bootstrap has the full `Window` root example.

`DataContext` is the sole source of the tree: set it on the visual root or on the `VisualHost` (a local value
on the root wins). There is no `WorkflowTree` property or setter; assign `element.DataContext = tree`.
Changing `DataContext` after attach rebinds the surface;
`VisualHost` forwards `DataContextChanged` directly to the visual root. There is no host-level setter for the tree; the `WorkflowSurfaceBehavior.Set*` calls configure the attached behavior on a visual element, not the `VisualHost`.

When the root also carries a visual workbench shell, attach the behavior to the surface subtree itself; the
connected controller derives the part scope from that element, and that view sets its own `DataContext` to the
tree. Parts, input and the viewport are resolved inside that subtree. Surface API calls take the surface's visual
root (`GetZoom(treeView)`, `SurfaceToWorld(treeView, …)`, `GetWorldViewport`, `SetWorldViewport`,
`ProcessWheel`, `Refresh`).

⚙ **Writing an attached behavior property installs it.** The `WorkflowSurfaceBehavior` configuration setters go
through `SetRequired`, a dependency-property write; the property-changed callbacks attach or update the surface
controller, and `EnsureAttachedBehaviors` then installs the child behaviors (`WorkflowSlotLayoutBehavior`,
`WorkflowNodeDragBehavior`, `WorkflowSlotConnectionBehavior`, `WorkflowEvents`) by walking the subtree. The child
behaviors expose `Ensure` directly. The scan covers elements written before they enter the tree or recreated by a
pool, so markup order does not decide whether a behavior runs.

`WorkflowSurfaceBehavior` owns zoom and scroll (shared `Layout.Scale` plus the `ScrollViewer` offsets),
routes input into Core's `WorkflowInput`, materializes items through `ViewPool`, and resolves the template
selector. `PART_*` are
visual element names; `x:Name` writes `VisualElement.Name`.

The tree template is the WPF-shaped surface:

```xml
<local:TreeView x:Class="MyApp.Views.TreeView">
  <local:GridDecorator x:Name="PART_GridDecorator"
                       GridSpacing="40" MajorLineEvery="5" RulerThickness="28"
                       DrawSurface="False" ClipToBounds="False">
    <ScrollViewer x:Name="PART_ScrollViewer" IsScrollInputEnabled="False">
      <Canvas x:Name="PART_Canvas" UnboundedHitTest="True" ClipToBounds="False"
              behaviors:ViewPool.ItemsSource="{Binding Helper.VisibleItems}"
              behaviors:ViewPool.TemplateSelector="{StaticResource WorkflowTemplateSelector}" />
    </ScrollViewer>
  </local:GridDecorator>
</local:TreeView>
```

The surface sizes `PART_Canvas` to `Layout.ActualSize` and writes a pure translation (`ActualOffset` + ruler
band) to `PART_Canvas.Transform`; zoom is `Layout.Scale` and the templates bind collapsed `Anchor` / `Size`.
The canvas hit-tests unbounded, so instances may live at any canvas coordinate while the `ScrollViewer`
supplies the clip.

## Selector and resources

```xml
<local:TreeView.Resources>
  <DataTemplate x:Key="NodeTemplate"><local:NodeView /></DataTemplate>
  <DataTemplate x:Key="SlotTemplate"><local:SlotView /></DataTemplate>
  <DataTemplate x:Key="LinkTemplate"><local:LinkView /></DataTemplate>
  <local:CustomTemplateSelector x:Key="WorkflowTemplateSelector"
                                NodeTemplate="{StaticResource NodeTemplate}"
                                SlotTemplate="{StaticResource SlotTemplate}"
                                LinkTemplate="{StaticResource LinkTemplate}" />
</local:TreeView.Resources>
```

A custom selector derives from `VisualTemplateSelector` (not a workflow base) and returns a visual element:

```csharp
public sealed class CustomTemplateSelector : VisualTemplateSelector
{
    public override VisualElement? SelectTemplate(object? item) => item switch
    {
        ILinkComponent => new LinkView(),
        ISlotComponent => new SlotView(),
        INodeComponent => new NodeView(),
        _ => null,
    };
}
```

`WorkflowSurfaceBehavior.VisualTemplateSelectorKey` defaults to `WorkflowTemplateSelector` and resolves it from
the tree root's resources, then the host's.

## Node, slot and link

The generated node is an elastic card: `Viewbox > Grid` at a fixed design size, with a title and the two default
parts. A node that needs extra slots names them and registers them with the same behavior:

```xml
<local:NodeView
    xmlns:behaviors="clr-namespace:VeloxDev.WorkflowSystem.AttachedBehaviors;assembly=VeloxDev.WinForms"
    behaviors:WorkflowSlotLayoutBehavior.IsEnabled="True"
    behaviors:WorkflowSlotLayoutBehavior.SlotNames="PART_InputSlot"
    behaviors:WorkflowSlotLayoutBehavior.SlotEnumeratorNames="PART_OutputSlots"
    behaviors:WorkflowSlotLayoutBehavior.CoordinateHostName="PART_Canvas"
    ClipToBounds="False">
  <Grid>
    <Grid behaviors:WorkflowNodeDragBehavior.IsEnabled="True"
          behaviors:WorkflowNodeDragBehavior.CoordinateHostName="PART_Canvas" />
    <local:SlotView x:Name="PART_InputSlot"
                    behaviors:WorkflowSlotConnectionBehavior.IsEnabled="True" />
    <ItemsControl x:Name="PART_OutputSlots" />
  </Grid>
</local:NodeView>
```

- `SlotNames` / `SlotEnumeratorNames` are comma-separated **visual element names**; the generated template
  uses `PART_InputSlot` / `PART_OutputSlots`.
- A node drags only when some element marks `WorkflowNodeDragBehavior.IsEnabled="True"`; without it the card
  does not drag. Only that element and its descendants start the drag.
- A slot connects only when its view root marks `WorkflowSlotConnectionBehavior.IsEnabled="True"`.
- `WorkflowSlotLayoutBehavior` measures the named parts and writes their anchors. A slot whose anchor is still
  `NaN` is not measured yet; its link draws nothing.
- `ItemsControl`'s default shell is just an `ItemsPresenter`: it paints no surface and hosts no inner scroll
  viewer, so it never clips content at its own bounds. Set `Background`/`BorderBrush`/`BorderThickness` on the
  control to paint a surface; a host that needs scrolling wraps it in a `ScrollViewer`. The node template uses it
  directly.
- The slot view's code-behind is only `InitializeComponent()`. Its glyph fill and outline are the template's
  slot colour symbols.
- The node template also takes `surfaceBackground` (`-sb`, `TemplateSurfaceBackground`): the backdrop behind
  the semi-transparent card.

The link view is one visual per link. The template binds `StartLeft` / `StartTop` / `EndLeft` / `EndTop` to
`Sender.Anchor.*` / `Receiver.Anchor.*` and `CanRender` to `IsVisible`; the surface writes `LineColor` /
`LineThickness` / `IsVirtual` and, on the view bound to `WorkflowInput.HoveredLink`, `HighlightColor` /
`HighlightThickness` / `IsHighlighted` when that view declares them; the view draws the cubic and calls
`PublishCurve` in `OnRender`. Curves
are in collapsed canvas-local coordinates; the hit radius is 6 collapsed units, so its on-screen reach is
constant at any zoom; the link view sets `IsHitTestVisible = false` so it does not swallow canvas gestures.

⚙ **The tree's inline `LinkTemplate` hardcodes `LineColor="#DDFFFFFF"`** — in both the template and the
Trimmed demo. The `linkColor` symbol reaches the generated `LinkView`, but not the tree's inline template, so
`-lc` only changes the generated view's default — change both, or reference `LinkView`'s own default. The Full
demo omits the inline value and lets `WorkflowSurfaceBehavior.VisualLinkColor` (there `#CC6E8BFF`),
`VisualLinkThickness`, `VisualLinkHoverColor` and `VisualLinkGlow` write every pooled `LinkView` at the adapter
layer.

## Connection preview

`WorkflowInput.For(tree)` carries `ConnectionSender`, `PreviewReceiver`, `PreviewState`, `PreviewCheck` and
the tree's `VirtualLink` (`IConnectionPreviewLink`). The adapters feed the candidate slot on every pointer move;
the virtual link publishes its stage so a link view can paint `ValidTarget` / `InvalidTarget`.
`StandardCheckConnection(sender, receiver)` is the pure rule set. `PreviewValidating` may turn an accepted
candidate red for one drag; the release-time decision is unchanged. Structural changes go through
`tree.SubmitCommand` / `tree.GetHelper().Submit` so undo and observers stay in step.

## Input route

All input goes through Core's route: `((IInputEvents)vm.GetHelper()).Input.*` (`IInputEvents` and the argument types live in `VeloxDev.WorkflowSystem.Input`; `WorkflowInput` stays in `VeloxDev.WorkflowSystem`). Do not subscribe per-control
mouse handlers for workflow gestures. `VisualHost` routes pointer/wheel/key to the visual root;
`WorkflowSurfaceBehavior` converts a view point with `canvas.PointFromSurface` to collapsed canvas-local
coordinates and routes to `WorkflowInput`; drag deltas are collapsed units that `StandardMove` scales back to
world. Ctrl+wheel zooms around the viewport centre via the shared commit chain; a plain wheel goes through
`WorkflowInput.Scroller` unless a subscriber sets `PreventDefault`. Keys route with `PointerTarget` as their target; the visual root is
focusable and receives keyboard input after a press.

Target resolution walks the hit visual up to a node/slot view, then falls back to Core's link hit-test.
Enter/leave are synthesized by Core from target changes; the root raises exit when the pointer leaves.

## Node content, zoom and DPI

- Add content inside the node template's fixed design grid; the template `Viewbox` scales that grid to the
  node's collapsed size (`1 / Scale` of the world size).
- Zoom is `Layout.Scale`: Ctrl+wheel is `Scale /= 1.1` in, `× 1.1` out, clamped `0.1..10`, keeping the world
  point under the viewport centre fixed.
- The visual path lays out in logical DIPs and paints at `DeviceDpi/96`; the 260-unit card is 260 DIPs at any
  monitor scale. Grid/ruler/minimap metrics scale with the same DpiScale.
- The surface reports a collapsed viewport (`scroll − ActualOffset`) to the tree so Core's visible set follows
  pan/zoom. With the named `PART_GridDecorator`, `SurfaceMetricsPush.PushGrid` forwards its `RulerBand` to
  `SetVirtualizeInset`; a host that writes `Viewport` itself passes that reserve, or it culls nodes still
  visible under the ruler.

## Link context menu

The standard `workflow-tree-view` template declares `LinkMenuKey="LinkContextMenu"` on its root and keeps the
`VisualContextMenu` resource **empty**, like the other platform templates. The demo adds the Delete entry as a
`VisualMenuItem` whose `CommandPath` resolves against the menu's `DataContext` (the pressed link):

```xml
<VisualContextMenu x:Key="LinkContextMenu">
  <VisualMenuItem Header="Delete" CommandPath="DeleteCommand" />
</VisualContextMenu>
```

`SetLinkMenuBuilder` is only for dynamic or code-only menus:

```csharp
WorkflowSurfaceBehavior.SetLinkMenuBuilder(treeView, static (menu, link) =>
    menu.Items.Add("Delete", null, (_, _) => link.DeleteCommand.Execute(null)));
```

The surface opens the strip on a right-press on a link; the visual menu handles its own input while it is open.
