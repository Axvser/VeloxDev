# VeloxDev item templates

Each package in this directory is a `dotnet new` item-template pack for one
VeloxDev GUI adapter. A pack generates the seven workflow view roles — tree,
node, slot, link, selector, decorator and minimap — in your namespace and with
your colors.

| Package | Prefix | Example |
| --- | --- | --- |
| `VeloxDev.WPF.Templates` | `wpf` | `dotnet new wpf-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.Avalonia.Templates` | `ava` | `dotnet new ava-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.WinUI.Templates` | `winui` | `dotnet new winui-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.MAUI.Templates` | `maui` | `dotnet new maui-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.Razor.Templates` | `razor` | `dotnet new razor-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.WinForms.Templates` | `winforms` | `dotnet new winforms-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.Jalium.Templates` | `jalium` | `dotnet new jalium-v-node -n NodeView -ns MyApp.Views` |
| `VeloxDev.TypeScript.Templates` | `ts` | `dotnet new ts-v-node -n NodeView` |

Install the pack that matches your adapter package, then generate all seven
roles into one namespace. The node view is elastic: it wraps a fixed design box
and scales with the canvas.

See the repository's `veloxdev-create-workflow` skill for the full command set
and the per-role options.
