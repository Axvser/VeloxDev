# Converters and platform seams

## The converter sets

Each adapter ships its own converters in namespace `VeloxDev.DynamicTheme`; there is no shared set. Naming a converter your adapter does not ship is a compile error, not a runtime miss.

| Adapter | Converters |
|---|---|
| WPF, Avalonia, WinUI, MAUI | `BrushConverter`, `DoubleConverter`, `PointConverter`, `ThicknessConverter`, `CornerRadiusConverter`, `ColorConverter`, `ObjectConverter` |
| WinForms | `DoubleConverter`, `IntConverter`, `FloatConverter`, `PointConverter`, `PointFConverter`, `SizeConverter`, `SizeFConverter`, `RectangleConverter`, `RectangleFConverter`, `PaddingConverter`, `ColorConverter`, `FontConverter`, `ObjectConverter` |
| Razor | `DoubleConverter`, `StringConverter`, `IntConverter`, `BoolConverter` |
| Jalium | none — write an `IThemeValueConverter` |

⚙ **WinForms has no `BrushConverter`.** Its `ObjectConverter` builds a `SolidBrush` from a color string when the target type is a `Brush`.

⚙ **Common value shapes (WPF, Avalonia, WinUI, MAUI).** `DoubleConverter` takes a number or numeric string (`[60]`, `["60"]`); `PointConverter` takes `"x,y"` or two numbers; `ThicknessConverter` takes 1 or 4 numbers (2 on WPF, Avalonia and MAUI) or a comma-separated string; `ColorConverter` takes a color string or 3–4 components (also an ARGB `int` on WPF, Avalonia and MAUI); `BrushConverter` takes a brush, a resource-key string or a color string (`"#ffffff"`). WinForms `ObjectConverter` converts one string into `Brush`, `Color`, `Font`, primitives or an enum.

⚙ **`IThemeValueConverter` is the seam for a value type your theme needs.** It receives the target type, the property name and the attribute arguments, and returns the value. The generator instantiates it with `Activator.CreateInstance`, so it needs a public parameterless constructor. [Writing a converter](#writing-a-converter) gives the exact signature and a minimal implementation.

## Writing a converter

```csharp
public interface IThemeValueConverter
{
    object? Convert(Type targetType, string propertyName, object?[] parameters);
}
```

Return a value of `targetType`, or `null` when the arguments do not convert. A minimal Jalium converter from a `"#aarrggbb"` string to the `Color` the Jalium adapter samples:

```csharp
using System;
using VeloxDev.DynamicTheme;

public sealed class HexColorConverter : IThemeValueConverter
{
    public object? Convert(Type targetType, string propertyName, object?[] parameters)
        => parameters is [string hex]
           && uint.TryParse(hex.TrimStart('#'), System.Globalization.NumberStyles.HexNumber, null, out var argb)
            ? Jalium.UI.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb)
            : null;
}
```

The converter is generic over nothing: `[ThemeConfig<HexColorConverter, Light, Dark>(…)]` names it in the first type-argument position.

## Writing a sampler

A property whose type has no sampler is held for the whole switch and written at the end. Implement `ISampler` for the type:

```csharp
using VeloxDev.TransitionSystem;

public sealed class MyValue
{
    public double X { get; set; }
}

public sealed class MyValueSampler : ISampler
{
    public object? NormalizeStart(object? start, object? end, object? options) => start;
    public object? NormalizeEnd(object? start, object? end, object? options) => end;

    public void InsertFrame(object target, ITransitionProperty property, ref object? working,
                            object? start, object? end, object? options, double t)
    {
        var a = (MyValue)start!;
        var b = (MyValue)end!;
        property.SetValue(target, new MyValue { X = a.X + (b.X - a.X) * t });
    }
}
```

Register it before the switch runs:

```csharp
using VeloxDev.TransitionSystem.Abstractions;

InterpolatorCore.RegisterInterpolator(typeof(MyValue), new MyValueSampler());
```

⚙ **`ISampler` has three methods.** `NormalizeStart` / `NormalizeEnd` produce the values written at t <= 0 / t >= 1; `InsertFrame` writes the middle frames through `ITransitionProperty.SetValue(object target, object? value)` (or `property.WriteTyped` for a typed value). Never mutate `start` or `end` — they are shared with the snapshot; `ref working` is per-animation scratch state that a sampler may create lazily and reuse every frame for zero per-frame allocation.

⚙ **Register a custom sampler before the switch that needs it.** `InterpolatorCore` exposes its registry only through `TryGetInterpolator(Type, out ISampler?)`, `RegisterInterpolator(Type, ISampler)` (replaces any existing entry and returns `true`) and `UnregisterInterpolator(Type, out ISampler?)`; there is no public registry property. Lookup checks the exact type, then base classes nearest-first, then interfaces.

⚙ **A theme value whose type has no sampler is held, then written at the end.** It does not fail the switch; its neighbours animate normally.

## The platform seam

`InterpolatorCore.CreateScheduler(object target, ITransitionEffectCore effect)` is the seam an adapter implements so a switch can run on that platform's scheduler. Returning null means "not animatable here", and the switch is applied at once.

⚙ **The priority type is the framework's.** `DispatcherPriority` for WPF, Avalonia and Jalium; `DispatcherQueuePriority` for WinUI; `NonPriority` for MAUI, WinForms and Razor. The type is used in two places — the scheduler's type argument and the type `CreateScheduler` tests the effect against — and they must agree.

## Platform notes

⚙ **On Jalium, choose a return type the platform's interpolator registers a sampler for** — `double` comes from Core, `Color` and `Brush` are registered by the Jalium adapter's `Interpolator` — so the switch interpolates instead of jumping; the converter itself is still yours.

⚙ **Converters that reach application resources need them to exist** by the time `InitializeTheme()` runs. WPF's converter falls back to `Application.Current.Resources` / `TryFindResource`; Avalonia's to `Application.Current.TryFindResource`. Both are populated at start-up, before the window exists. That is a separate requirement from the `InitializeComponent()` ordering.

⚙ **Non-solid brushes are the expensive case** in an animated switch: WPF's cross-fade path reuses its bitmap, drawing visuals and brush, but redraws a 100×100 bitmap every frame. A solid-brush switch reuses one scratch brush with no per-frame allocation; prefer a solid brush for a value that changes often.
