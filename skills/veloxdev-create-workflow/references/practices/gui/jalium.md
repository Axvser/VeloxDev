# Jalium

⚙ **Reference implementation:** `Examples/Workflow/Jalium Trimmed/Demo/Views/Workflow/` — a single `.cs` for each of tree, node, slot, link, `GridDecorator`, `MinimapOverlay` and `TemplateSelector`. `InfoOverlay.cs` beside them is the demo's debug HUD, not part of any pack; the demo has no `.jalxaml` at all.

## Host bootstrap

⚙ **The pack supplies view classes, not an app.** A Jalium host builds an `AppBuilder` and sets the window:

```csharp
var builder = AppBuilder.CreateBuilder(new AppBuilderSettings { Args = args, DisableDefaults = true });
builder.ConfigureApplication(app => app.MainWindow = new MainWindow());
using var host = builder.Build();
return host.Run();
```

`MainWindow : Window` sets `Content` to the tree view (`new MainView()` in the demo). The in-repo demo adds `Jalium.UI.Desktop` for the Windows app host, windowing and `Jalium.UI.Build` trim props; a cross-platform host takes `Jalium.UI.Controls` instead.

## This pack is code-first

Jalium's binding engine does not resolve prefixed attached-property paths (`(behaviors:X.Y)`) and does not resolve `RelativeSource AncestorType` against a custom `clr-namespace` type. Rather than encode those limits into markup, this pack builds every view in C#: the generated file is the view class, with no `.jalxaml` sibling.

⚙ **The view class is the markup.** A view's constructor builds its element tree, sets the attached behaviors, and registers the named parts the behaviors resolve. Customize the constructor; there is no `InitializeComponent()` to edit and no XAML parse step to fail silently.

⚙ **Register every named part.** Assigning `Name` alone does not enter the namescope; `WorkflowSurfaceBehavior`, `WorkflowSlotLayoutBehavior` and the minimap resolve parts through `FindName`, so each `PART_*` must be registered:

```csharp
var scope = new NameScope();
NameScope.SetNameScope(this, scope);
RegisterName("PART_ScrollViewer", scrollViewer);
RegisterName("PART_Canvas", canvas);
```

## Writing the surface

There is no `WorkflowTreeView` control to derive from. The tree view builds the surface and enables `WorkflowSurfaceBehavior` on itself; the behavior resolves the parts by name.

```csharp
var surface = new GridDecorator();
surface.Children.Add(new ScrollViewer { /* ... */ Content = canvas });
// ...
WorkflowSurfaceBehavior.SetIsEnabled(this, true);
WorkflowSurfaceBehavior.SetZoomEnabled(this, true);
WorkflowSurfaceBehavior.SetScrollViewerName(this, "PART_ScrollViewer");
WorkflowSurfaceBehavior.SetCanvasName(this, "PART_Canvas");
WorkflowSurfaceBehavior.SetGridDecoratorName(this, "PART_GridDecorator");
WorkflowSurfaceBehavior.SetPointerPressSourceName(this, "PART_SurfaceBorder");
WorkflowSurfaceBehavior.SetMinimapOverlayName(this, "PART_MinimapOverlay");
WorkflowSurfaceBehavior.SetLinkMenuKey(this, "LinkContextMenu");
```

| Attached property | Meaning |
| --- | --- |
| `IsEnabled` | master switch; nothing else is read until it is `True` |
| `ScrollViewerName` | the viewer whose offsets are the viewport |
| `CanvasName` | the `Panel` the view pool fills — this is where the pool's `ItemsSource` / `TemplateSelector` attach |
| `GridDecoratorName` | the element answering Core's `IWorkflowGridDecorator`; its `RulerBand` also feeds the virtualize inset |
| `PointerPressSourceName` | the element a *blank* left-press must land on to start a pan |
| `MinimapOverlayName` | the element answering `IWorkflowMinimapOverlay` |
| `ZoomEnabled` | hooks the Ctrl+wheel gesture on the named scroll viewer |
| `LinkMenuKey` | resource key of the link context menu |
| `CanvasTransform` | set **by** the behavior — the world transform the pooled views follow |

The tree is the host's `DataContext`, and `WorkflowSurfaceBehavior` itself is a `static class` — nothing derives from it.

⚙ **The pool gets its source and selector in code.** Bind `VisibleItems` and hand over a `DataTemplateSelector`; the behavior additionally looks the selector up under the fixed resource key `WorkflowTemplateSelector`, so put it there too:

```csharp
var nodeTemplate = new DataTemplate();
nodeTemplate.SetVisualTree(() => new NodeView());
var linkTemplate = new DataTemplate();
linkTemplate.SetVisualTree(() => new LinkView());
var selector = new TemplateSelector { NodeTemplate = nodeTemplate, LinkTemplate = linkTemplate };

ViewPool.SetTemplateSelector(canvas, selector);
Resources[WorkflowSurfaceBehavior.TemplateSelectorKey] = selector;
ViewPool.SetItemsSource(canvas, tree.GetHelper().VisibleItems);
```

## The canvas transform

`WorkflowSurfaceBehavior.CanvasTransform` publishes the world-to-view `TranslateTransform` **on the host**. The tree re-exposes the same `DependencyProperty` under a plain CLR name so its views can read it without a binding:

```csharp
public static readonly DependencyProperty CanvasTransformProperty = WorkflowSurfaceBehavior.CanvasTransformProperty;
public Transform? CanvasTransform => GetValue(CanvasTransformProperty) as Transform;
```

⚙ **The surface pushes the transform; the views do not bind it.** The tree overrides `OnPropertyChanged`, and whenever `CanvasTransformProperty` changes it assigns `RenderTransform` to every child of the pool canvas. A pooled node or link view also copies the ancestor's `CanvasTransform` when its `DataContext` changes, so a view added after a pan starts at the current transform.

```csharp
foreach (var child in canvas.Children)
{
    if (child is FrameworkElement view) view.RenderTransform = transform;
}
```

⚙ The translation sits on the host so that a slot's anchor uses the same **`ScrollSpace`** contract as WPF and Avalonia: the translation is inside the measured subtree, so the measurement subtracts it. WinUI, MAUI, Razor and WinForms measure **canvas-local** instead.

## Node cards, ports and the grid

`NodeView` builds a `<Viewbox Stretch="Uniform">` over a `Grid` pinned to the **design size** `260 × 180` — put your content inside at design coordinates and write nothing for zoom. Its title-bar `Grid` carries `WorkflowNodeDragBehavior` (`IsEnabled` + `CoordinateHostName="PART_Canvas"`; the host type defaults to `Canvas`), which turns a left-drag into `MoveCommand`. Keep it on the bar so dragging a port moves the port.

⚙ **Ports are built and registered, then measured back into the model.** The card creates `PART_InputSlot` and an `ItemsControl` named `PART_OutputSlots`, registers both, and declares them to `WorkflowSlotLayoutBehavior` as `SlotNames` / `SlotEnumeratorNames` with `CoordinateHostName="PART_Canvas"`. The behavior finds each control, reads its slot from its `DataContext`, measures its visual centre and writes `slot.Anchor` through Core's `WorkflowSurfaceMath.SlotAnchorFromVisualCenter`.

⚙ **Output ports are a code-built item template.** Set `ItemsSource` to the enumerator's `Items` and give the `ItemsControl` a `DataTemplate` built with `SetVisualTree`; each row view reads its `IConditionalSlot` and hands `Slot` to its `SlotView.DataContext`.

⚙ **Nothing enumerates `node.Slots`, so a slot the card shows must be named.** Rename a `PART_` and register it under the new name. The enumerator branch reads containers through `ItemContainerGenerator` because the slot inside an `ItemsControl` item template is out of the host's name scope.

⚙ **The whole grid renderer lives in the template.** `GridDecorator.cs` is `sealed class GridDecorator : Grid, IWorkflowGridDecorator` — the world-coordinate maths, the ruler tick layout and label formatting, and two self-drawn, hit-test-transparent layers: a bottom one filling the surface and drawing the grid, and a top one named `PART_RulerOverlay` drawing the viewport-fixed ruler bands. `WorkflowSurfaceBehavior` hosts the ruler layer in a wrapper Grid inside `ScrollViewer.Content`, pins it to the viewport and translates it by the scroll offset, and sets `ScrollViewer.IsOverlayScrollBarEnabled = true` so the scroll bars stay above the ruler when they collapse to slim. The adapter ships no such class.

## Zoom and pan

⚙ The gesture is `PreviewMouseWheel` on the named scroll viewer, gated on `Keyboard.Modifiers == Control` (`OnZoomPreviewMouseWheel` in `WorkflowSurfaceBehavior`). **`ZoomEnabled="True"` is the whole switch — the host window writes no zoom code.** Without Ctrl the wheel scrolls normally and is forwarded to Core as pointer input.

⚙ Zoom-in is `Scale *= 1 / 1.1`: `Scale` is a collapse factor, so zooming in **decreases** it. The behavior pins the world point under the viewport centre, commits the new scale and offsets, and re-virtualizes itself (`NotifyZoomCommitted`) — that call belongs to the behavior.

⚙ Panning begins when a left-press reaches the `PointerPressSourceName` element in the preview phase; a press that lands on a card or a port is excluded, so dragging a node moves the node, not the camera.

⚙ **A plain wheel is routed and then applied by the behavior.** The wheel handler routes `PointerWheelChanged`, and only when nobody set `PreventDefault` does the behavior call its registered `IWorkflowSurfaceScroller` (`WorkflowInput.Scroller`). Ctrl+wheel is the zoom gesture.

## Links

`LinkView` is a self-drawing `UserControl`. It draws a cubic Bézier between the two slots' anchors, reads those **straight from the model** (a bound endpoint is a frame stale on a pooled view), and **moves its own layout box onto the curve before drawing**, through `WorkflowLinkBounds.Apply` (`BoxPad = 6`).

⚙ **Keep the self-bounding behaviour.** Jalium's renderer decides whether to draw a child by its *layout box* (`Visual.ShouldRenderChild`), so a link that draws outside its box is dropped — see [links vanish at deep zoom](../../pitfalls/geometry-and-viewport.md#links-vanish-at-deep-zoom). The box is a render hint, not a hit target: hit testing goes through the curve the view publishes with `link.PublishCurve(...)` from `OnRender`. Change the shape in both, and skip both for a `NaN` endpoint (a placeholder slot's default anchor) or an empty curve.

⚙ **Copy the anchors into the endpoint properties on the way into `Refresh`.** `StartLeft` / `StartTop` / `EndLeft` / `EndTop` remain public extension points, but nothing binds them; `Refresh` reads `Sender.Anchor` and `Receiver.Anchor` first, then builds the curve. A guard skips the property callbacks that would otherwise re-enter `Refresh`.

## The link context menu

⚙ The menu is **a resource plus a key**, not an override. Put a `ContextMenu` under the key `LinkContextMenu` and point `WorkflowSurfaceBehavior.LinkMenuKey` at it; the behavior opens it on a right-press on a link and sets the menu's `DataContext` to that link. There is no `OnBuildLinkMenu` to override and no Delete item added for you — the template ships the resource empty and the demo adds one entry. Resolve an entry's command when the menu opens (`menu.Opened`) if you avoid bindings.

## Item templates — `VeloxDev.Jalium.Templates`

**Generates one `.cs` view class per item.** The tree, node, slot and link classes build their own element trees; selector, decorator and minimap are plain classes. Siblings resolve by default class name through one namespace, so all seven go into one namespace.

| Item | Short name | You edit |
| --- | --- |---|
| tree | `jalium-v-tree` | the surface construction: parts, behavior attributes, node/link `DataTemplate`s, the pool wiring, the link menu |
| node | `jalium-v-node` | the card inside the design-size `Viewbox`; keep the `PART_*` registrations in step with the slot-layout attributes |
| slot | `jalium-v-slot` | the ellipse glyph; fill/stroke use the slot colour symbols |
| link | `jalium-v-link` | the curve, its `MinimumPull`, the stroke |
| decorator | `jalium-v-decorator` | the whole grid: palette, spacing, major-line count, the drawing |
| minimap | `jalium-v-minimap` | the four palette colours and the `DrawMinimap` override |
| selector | `jalium-v-selector` | which `DataTemplate` each item kind gets |

⚙ **A trimmed host preserves the reflected members.** Slot membership is read through Core interfaces, but the node view still reads the display name from the node ViewModel by reflection, and pooled views read the tree's `CanvasTransform` by reflection. A `PublishTrimmed` host must keep those public members; the demo lists them in `ILLink.Descriptors.xml`.

⚙ **`jalium-v-tree` has no `linkColor` symbol** (only `jalium-v-link` declares it), so `-lc` is rejected on the tree and the tree's `LinkView` entry takes the link item's own default. Change the link colour on `jalium-v-link`.

⚙ **`slotColor`, `slotBorderColor` and `slotBackground` are live; `slotPath` is not.** `slotColor` is the glyph fill, `slotBorderColor` the glyph outline and `slotBackground` the control's backdrop. `slotPath` is declared for CLI parity only — the template does not consume it. The colours are static template colours.

⚙ Colours are substituted into `ColorConverter.ConvertFromString("Template…")` calls, not into literals — which is why the mirror comparison normalises colour spelling before diffing.

⚙ Verification is one script for all seven platforms: `Src/Test/Harness/verify-workflow-item-templates-all.ps1 -Platform Jalium -Strict`. It packs, installs, generates all seven, compiles them together against the adapter, compares each against its `Examples/Workflow/Jalium Trimmed/` mirror (normalising the colour spelling first), and **fails any generated file that still contains a `replaces` placeholder token**.
