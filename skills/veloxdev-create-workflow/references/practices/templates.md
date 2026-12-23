# Scaffolding your views with the item templates

Each adapter ships a `dotnet new` item-template pack that generates the seven view roles with the behaviours already wired, in your namespace and with your colours. This is the normal way to get a working canvas on screen — write the ViewModels yourself (see [model.md](model.md)) and let the templates produce the view layer. The generated file shape follows the platform: most packs emit markup plus a thin code-behind, while Jalium emits one C# view class per item ([its gui page](gui/jalium.md)).

⚙ **Generate the whole seven-role suite** — [the SKILL's default section](../../SKILL.md#default-the-whole-item-template-suite-elastic-nodes) gives the reason and the elastic node container; run every command in **Generating a suite** below, then add your content to the generated node view.

⚙ **Install the pack that matches your adapter package.** A pack is built against the adapter it ships with; install the latest published version of both.

⚙ **The generated node view's port set is the template's default surface, not the node model's contract.** A node type whose ViewModel exposes other slots keeps the same name-based correspondence for each slot it wants measured — see [view-layer.md](view-layer.md#ports-the-model--view-correspondence).

## The seven items

| Kind | Default class name | What it is |
|---|---|---|
| node | `NodeView` | one node's visual |
| slot | `SlotView` | one port's visual |
| link | `LinkView` | one connection's visual — on MAUI the default surface draws links in one layer; on WinForms the visual path instantiates one per link |
| tree | `TreeView` | the surface: scroll viewer, canvas, items host, decorators |
| selector | `TemplateSelector` (`CustomTemplateSelector` on WinForms) | picks the node / slot / link template; WinForms derives from `Easel.Visuals.VisualTemplateSelector` and returns visual UserControl instances |
| decorator | `GridDecorator` | the grid and the floating ruler layer (marked `PART_RulerOverlay` on the attached-property packs; Razor uses the adapter-hosted ruler DOM) |
| minimap | `MinimapOverlay` | thumbnail plus a draggable viewport indicator; override `DrawMinimap` to add your own drawing |

⚙ **The minimap fills the surface; the context places it.** `MinimapDrawContext.AvailableRight/Top/Bottom` describe the content viewport's free top-right corner (clear of the ruler band and both scrollbars) and `MinimapMargin` is the gap; the default drawing uses `GetMinimapRect`. Do not add a top-right `Margin`/alignment to the minimap element — it must stretch.

Short names are `{prefix}-v-{kind}` on every pack — the decorator is `-v-decorator`, not `-v-grid`:

| Package | Prefix | Example |
|---|---|---|
| `VeloxDev.WPF.Templates` | `wpf` | `wpf-v-node` |
| `VeloxDev.Avalonia.Templates` | `ava` | `ava-v-tree` |
| `VeloxDev.WinUI.Templates` | `winui` | `winui-v-link` |
| `VeloxDev.MAUI.Templates` | `maui` | `maui-v-slot` |
| `VeloxDev.WinForms.Templates` | `winforms` | `winforms-v-decorator` |
| `VeloxDev.Razor.Templates` | `razor` | `razor-v-minimap` |
| `VeloxDev.Jalium.Templates` | `jalium` | `jalium-v-selector` |

## Generating a suite

```powershell
dotnet new install VeloxDev.WPF.Templates
dotnet add package VeloxDev.WPF

dotnet new wpf-v-tree      -n WorkflowView     -ns MyApp.Views -o Views
dotnet new wpf-v-node      -n NodeView         -ns MyApp.Views -o Views
dotnet new wpf-v-slot      -n SlotView         -ns MyApp.Views -o Views
dotnet new wpf-v-link      -n LinkView         -ns MyApp.Views -o Views
dotnet new wpf-v-selector  -n TemplateSelector -ns MyApp.Views -o Views
dotnet new wpf-v-decorator -n GridDecorator    -ns MyApp.Views -o Views
dotnet new wpf-v-minimap   -n MinimapOverlay   -ns MyApp.Views -o Views

dotnet build
```

⚙ **Generate the whole suite.** The tree resolves its selector, decorator and minimap siblings through the generated type names; leaving one out means editing the tree by hand. `preferNameDirectory` is `false` on every item, so `-o Views` puts the files directly in `Views/` with no per-name subfolder.

⚙ **`-n` is load-bearing.** The tree view references its siblings by the default class names, so renaming one means editing the tree by hand. Generate with the defaults unless you are prepared to do that. On WinForms the selector's default name is **`CustomTemplateSelector`** — its base is `Easel.Visuals.VisualTemplateSelector` — and the tree template already references `local:CustomTemplateSelector`.

⚙ **All seven items go into one namespace.** That is how the tree resolves its siblings. Splitting them across two namespaces gives you a tree that cannot find its node view.

⚙ **On WinForms the tree type-references `GridDecorator`, `CustomTemplateSelector`, `MinimapOverlay`, and the node/slot/link views inside its `DataTemplate`s.** A missing sibling breaks the tree build, so generate the whole suite unless you pass `--include-minimap false`; the minimap is the one sibling the tree can omit.

## Optional surface pieces

```powershell
dotnet new wpf-v-node -n NodeView -ns MyApp.Views -o Views --design-width 300 --design-height 200
dotnet new wpf-v-tree -n WorkflowView -ns MyApp.Views -o Views `
  --include-minimap false --include-link-menu false --include-slot-template true
```

⚙ `--include-minimap false` removes the minimap element and its `MinimapOverlayName` wiring; `--include-link-menu false` removes the empty menu resource and `LinkMenuKey`. Both default to `true`, so the default suite is unchanged.

⚙ `--include-slot-template true` adds a `SlotTemplate` resource and the selector's `SlotTemplate` property. It defaults to `false`; WinForms already ships a `SlotTemplate` and has no option.

⚙ The design-size options only change the generated card's fixed design box and the scale divisor. MAUI scales by width only, so it exposes `designWidth` alone.

## The style contract

Beyond `namespace`, the parameters affect colours, geometry and which optional surface pieces are generated, and **the symbols in the table carry the same names and CLI aliases on every pack** — so a command line moves between GUIs unchanged, except where a per-GUI reference notes an addition or omission. Each item's aliases live in `.template.config/dotnetcli.host.json` (`symbolInfo.shortName`); `template.json` declares the symbol and its default. Both files are required to reproduce the CLI surface — an alias in `template.json` alone does nothing.

| Item | Option (short → symbol) | Meaning |
|---|---|---|
| node | `-bg` `nodeBackground` | card fill |
| | `-fg` `nodeForeground` | card text and glyph colour |
| | `-bb` `nodeBorderBrush` | card border |
| | `-bt` `nodeBorderThickness` | card border width |
| | `-cr` `nodeCornerRadius` | card corner radius |
| | `-dw` `designWidth` | design width at scale 1 (default 260) |
| | `-dh` `designHeight` | design height at scale 1 (default 180; MAUI scales by width and has no such option) |
| slot | `-bg` `slotBackground` | slot hit-test / backing fill |
| | `-sc` `slotColor` | slot glyph fill |
| | `-bc` `slotBorderColor` | slot border colour (where the slot draws a border) |
| | `-sp` `slotPath` | accepted for cross-GUI CLI parity; every pack draws an ellipse glyph instead |
| link | `-lc` `linkColor` | settled link stroke |
| | `-lt` `linkThickness` | settled link stroke width |
| tree | `-bg` `surfaceBackground` | surface fill |
| | `-bb` `surfaceBorderBrush` | surface border |
| | `-bt` `surfaceBorderThickness` | surface border width |
| | `-cr` `surfaceCornerRadius` | surface corner radius |
| | `-im` `includeMinimap` | include the minimap overlay (default true) |
| | `-il` `includeLinkMenu` | include the empty link-menu resource (default true) |
| | `-st` `includeSlotTemplate` | include a `SlotTemplate` in the tree resources and selector (default false; WinForms always ships one) |
| decorator | `-bg` `gridBackground` | grid background |
| | `-mic` `minorGridColor` | minor grid line |
| | `-mac` `majorGridColor` | major grid line |
| | `-ac` `axisColor` | axis line |
| | `-gs` `gridSpacing` | spacing between grid lines |
| | `-mle` `majorLineEvery` | how many minor lines make a major line |
| | `-rb` `rulerBackground` | ruler band fill |
| | `-rtc` `rulerTickColor` | ruler tick |
| | `-rlc` `rulerLabelColor` | ruler label |
| | `-rdc` `rulerDividerColor` | ruler divider |
| minimap | `-bg` `minimapBackground` | thumbnail background |
| | `-bdr` `minimapBorder` | thumbnail border |
| | `-nf` `nodeFill` | node mark fill |
| | `-vs` `viewportStroke` | viewport indicator stroke |

⚙ **A colour symbol is a contract even where the framework has no consumer.** Where a framework draws no border or no separate glyph surface, the pack still declares the symbol for CLI parity and says so in its own `template.json`. The command line stays uniform; the generated file documents the inert value. When a colour refuses to appear, edit the generated file directly rather than the command line.

## The template's defaults

The generated files are defaults, not fixtures. The node view's `InputSlot` / `OutputSlots` pair is the template's two default implementations; the link menu resource is empty; the selector maps the three template kinds. Edit the generated files for your node types, your menu entries and your template selection.

⚙ **The host shell is yours.** These are *item* templates — start from a normal GUI project and add the package. `App`, `Program`, `MainWindow` / `MainPage` / `MainForm`, `MauiProgram` and the app manifest are supplied by your GUI project.

⚙ **The ViewModels are yours.** Write the tree, node, slot and link ViewModels, your node types and their helpers from [model.md](model.md). In a source checkout — or on GitHub if you installed from NuGet — the Trimmed demo's `ViewModels/Workflow/` folder is a working set to compare against.

⚙ **The wiring is yours.** Add the `VeloxDev.<GUI>` package, set the tree's `DataContext` (or `Tree` parameter) to your `ITreeComponent`, and make sure your node view's `DataContext` is your node ViewModel.

⚙ **The surface binds `Helper.VisibleItems`, so the tree helper must virtualize.** Declare the tree with a helper constructed with a `cellSize` — `ContainerTreeHelper<MyTree>(200)` to keep the container seams, or `TreeHelper<MyTree>(200)` for plain OOP with DI seams off:

```csharp
using VeloxDev.WorkflowSystem;

[WorkflowBuilder.Tree<MyTreeHelper>]
public partial class MyTree
{
    public MyTree() => InitializeWorkflow();
}

public class MyTreeHelper() : ContainerTreeHelper<MyTree>(200) { }
```

The non-generic `[WorkflowBuilder.Tree]` uses the parameterless helper, leaving `VisibleItems` empty and the canvas blank. See [the tree](model.md#the-tree).

⚙ **The link menu is declared and empty.** The tree item declares the menu and wires the right-press to it — `LinkMenuKey` plus an **empty** resource on the markup platforms (WPF/Avalonia/WinUI/MAUI), in the C# tree on Jalium, and in the WinForms tree resource; a `<LinkMenu>` fragment on Razor — and every entry is yours. Add the entries there rather than writing right-press code; each entry is bound to the pressed link, so `Command="{Binding DeleteCommand}"` (or the GUI's equivalent) is the whole entry. WinForms entries are `VisualMenuItem CommandPath="DeleteCommand"`; `SetLinkMenuBuilder` is only for dynamic/code-only menus. See [view-layer.md](view-layer.md#the-link-context-menu).

⚙ **The debug HUD is not part of the packs.** The demos carry an `InfoOverlay` read-only diagnostics panel; it is a debugging aid supplied by the host.

## Checking the generated suite

⚙ **The build is the check.** `dotnet new` substitutes strings without understanding them; generate, then `dotnet build`.

⚙ **A pack may ship a placeholder `x:DataType` that fails the build until you repoint it.** Avalonia's tree view is the documented case: it points at a `TreeViewModel` in `MyApp.Views`, and that compile failure is intentional — a clear error beats a canvas that silently renders nothing. Point `xmlns:vm` at your ViewModels namespace and rename the type. See [gui/avalonia.md](gui/avalonia.md).

⚙ **Reinstall the pack when its short name is already registered.** `dotnet new install` can exit non-zero on a duplicate registration — `dotnet new uninstall VeloxDev.<GUI>.Templates` first.

When a generated suite does not build or its tree cannot find a sibling, read [references/pitfalls/templates.md](../pitfalls/templates.md).
