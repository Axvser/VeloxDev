---
name: veloxdev-switch-themes
description: Give a VeloxDev app runtime themes that can animate when they change — declare a theme class, name its themeable properties in [ThemeConfig] on the class, call InitializeTheme(), and switch with SetCurrent, Jump or Transition. Use when adding runtime themes or animated theme switching.
---

## Responsibility

Let a property's value depend on which theme is current, and switch themes at runtime — instantly or animated — without writing per-theme branches in the view.

A themeable property is declared by naming it in an attribute **on the class**, together with the value it takes in each theme. The generator wires registration, applying the current theme at start-up, and the machinery a switch drives.

## Which packages

One adapter reference brings Core with it. All theme types — `ITheme`, `[ThemeConfig]`, `ThemeManager`, `Light`, `Dark` — live in `VeloxDev.DynamicTheme`.

```powershell
dotnet add package VeloxDev.WPF   # or the adapter for your GUI; brings Core
```

| | provides |
|---|---|
| one GUI adapter (`VeloxDev.WPF`, `VeloxDev.Avalonia`, `VeloxDev.WinUI`, `VeloxDev.MAUI`, `VeloxDev.WinForms`, `VeloxDev.Razor`, `VeloxDev.Jalium`) | the **converters** that turn a theme's parameters into that framework's value type (all except Jalium — see [converters-and-platforms.md](references/practices/converters-and-platforms.md)), and — transitively — `VeloxDev.Core` |
| `VeloxDev.Core` | `ITheme`, the theme classes, `[ThemeConfig]`, `ThemeManager` |
| `VeloxDev.Core.Generator` | the analyzer that emits the theme wiring |

The adapter converts theme parameters into framework values (`System.Windows.Media.Brush`, `Avalonia.Media.IBrush`) and supplies the `Interpolator` for animated switching and the scheduler a switch runs on.

⚙ **Generator setup.** A NuGet reference to `VeloxDev.Core` brings `VeloxDev.Core.Generator` into the build; a `ProjectReference` to a checkout does not carry analyzers, so add the generator explicitly in the project that declares `[ThemeConfig]` (as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`). Add Core explicitly when you also want its non-UI parts.

⚙ **C# 12.** The declarations use collection expressions and the generator requires C# 12; set `<LangVersion>12</LangVersion>` or `latest` (requires Roslyn 4.8+, i.e. a .NET 8 SDK or VS 2022 17.8+).

## The shortest working declaration

```csharp
using System.Windows;              // Window
using VeloxDev.DynamicTheme;       // ThemeConfig, Light, Dark, ThemeManager, StartModel
using VeloxDev.TransitionSystem;   // Interpolator, TransitionEffects

[ThemeConfig<BrushConverter, Light, Dark>(nameof(Background), ["#ffffff"], ["#1e1e1e"])]
[ThemeConfig<BrushConverter, Light, Dark>(nameof(Foreground), ["#1e1e1e"], ["#ffffff"])]
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        InitializeTheme();
        ThemeManager.SetPlatformInterpolator(new Interpolator());
        ThemeManager.StartModel = StartModel.Cache;
    }

    // On the UI thread after start-up:
    public void ToggleTheme() => ThemeManager.Transition<Light>(TransitionEffects.Theme);
}
```

⚙ **A theme class is an empty marker** — `Dark` and `Light` ship with Core; a custom theme is written the same way (`public class Sepia : ITheme { }`). See [declaring.md](references/practices/declaring.md#a-theme-is-a-marker).

⚙ **The attribute goes on the class, once per property, and names the property as a string.** The type parameters are one converter followed by the themes; the constructor arguments are the property name followed by one argument array per theme, in the same order.

⚙ **The class is `partial`, and `InitializeTheme()` runs once the view's tree exists** — after `InitializeComponent()` on frameworks that have one; [declaring.md](references/practices/declaring.md#turning-it-on) covers Razor and the other platforms.

## Where to read next

| You are about to… | Read |
|---|---|
| Declare a theme and its properties, pick a converter | [references/practices/declaring.md](references/practices/declaring.md) |
| Switch instantly or with animation, control a switch in flight | [references/practices/switching.md](references/practices/switching.md) |
| React to a theme change | [references/practices/switching.md](references/practices/switching.md#reacting-to-a-change) |
| Edit a theme's values at runtime | [references/practices/switching.md](references/practices/switching.md#editing-a-themes-values-at-runtime) |
| Check which converters a platform ships, add a converter or sampler, or add your own | [references/practices/converters-and-platforms.md](references/practices/converters-and-platforms.md) |

## Pitfalls

| Symptom | Read |
|---|---|
| A themeable property never changes | [references/pitfalls/theme.md](references/pitfalls/theme.md) |
| The switch happens but does not animate | [references/pitfalls/theme.md](references/pitfalls/theme.md) |
| A switch leaves a mixed state, or a property jumps at the end | [references/pitfalls/theme.md](references/pitfalls/theme.md) |
| A runtime value edit looks like a no-op | [references/pitfalls/theme.md](references/pitfalls/theme.md) |
| `Current` changes but a themed property does not (called off the UI thread) | [references/pitfalls/theme.md](references/pitfalls/theme.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/Theme/WPF/Demo` and `Examples/Theme/Avalonia/Demo` — the full theme demos: themeable properties, switching with and without animation, `OnThemeChanging` / `OnThemeChanged`, `SetThemeValue` / `RestoreThemeValue`, and timeline pause, seek, rate and stop. Run either with `dotnet run -- bench` to repeat the same scenario unattended over 1, 50, 200 and 1000 elements. `Examples/Theme/WPF Trimmed/Demo` and `Examples/Theme/Avalonia Trimmed/Demo` are the reduced one-window versions.

⚙ `Src/Core/VeloxDev.Core/Interfaces/DynamicTheme/` — `ITheme`, `IThemeObject`, `IThemeValueConverter`. The implementations are next door in `Src/Core/VeloxDev.Core/DynamicTheme/` — `Dark`, `Light`, `ThemeCache`, `[ThemeConfig]` (`ThemeConfigAttribute.cs`) and `ThemeManager`.

⚙ `Src/Adapters/VeloxDev.<GUI>/DynamicTheme/ThemeValueConverters.cs` — the converters each adapter except Jalium supplies.
