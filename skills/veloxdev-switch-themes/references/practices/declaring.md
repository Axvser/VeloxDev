# Declaring a theme and its properties

## A theme is a marker

```csharp
public class Sepia : ITheme { }
```

That is the whole class — `Dark` and `Light` ship with Core, and a custom theme is written the same way. **The values live in the attributes that name the theme**, not on the theme object.

## `[ThemeConfig]`

The attribute goes on the **class**, once per property, and names the property as a string:

```csharp
public partial class MainWindow : Window   // interaction
{
    public MainWindow() { InitializeComponent(); LoadTheme(); }
}

[ThemeConfig<BrushConverter, Light, Dark>(nameof(Background), ["#ffffff"], ["#1e1e1e"])]
[ThemeConfig<BrushConverter, Light, Dark>(nameof(Foreground), ["#1e1e1e"], ["#ffffff"])]
public partial class MainWindow            // theme
{
    private void LoadTheme() { … }
}
```

⚙ **The type parameters are one converter followed by the themes.** The constructor arguments are the property name followed by **one argument array per theme, in the same order**. Position is the pairing; a theme listed second takes the second array.

⚙ **Two to six themes.** The attribute family declares arities up to seven themes; the generator discovers only the two-to-six range. A class whose only rows are seven-theme rows generates nothing, silently — keep the rows at six or fewer themes.

⚙ **The converter needs a public parameterless constructor.** It does not have to come from the adapter: the attribute constrains it to `class, IThemeValueConverter`, so an adapter converter or your own public one both work. [converters-and-platforms.md](converters-and-platforms.md#the-converter-sets) covers how the generator instantiates it.

⚙ **The property is matched by name at build time.** A name that does not resolve is dropped without a diagnostic. It is a **public, read/write instance property** on the class or a base class: the generated registration uses `typeof(YourClass).GetProperty(nameof(P))`, and the write is `PropertyInfo.SetValue`. A get-only property is never updated; a non-public one leaves a `null` `PropertyInfo` and `InitializeTheme()` throws on it.

⚙ **Put the theme declarations in their own `partial` class block.**

## Turning it on

```csharp
private void LoadTheme()
{
    InitializeTheme();   // required, and after the view's tree exists

    // Required for an animated switch.
    ThemeManager.SetPlatformInterpolator(new Interpolator());

    // Where an animated switch takes its starting value from.
    ThemeManager.StartModel = StartModel.Cache;
}
```

⚙ **`InitializeTheme()` is generated and is called once.** It registers the declared values for the type, registers the object, and applies the current theme's values to its properties. Do not call `ThemeManager.Register` by hand; `ThemeManager.Unregister(this)` stops tracking an instance before it is collected. The generated class also exposes `UpdatePropertyToCurrentTheme(string propertyName)` and `UpdateAllPropertiesToCurrentTheme()`, which re-apply the current theme's values (runtime override first, then declared).

⚙ **Call it after the view's tree exists:** after `InitializeComponent()` where the framework has one (WPF, Avalonia, WinForms, WinUI, MAUI), and from `OnInitialized` / `OnInitializedAsync` in Razor. It writes the current theme's values onto the properties; a later build of the view applies its own defaults and overwrites values written before the tree exists.

⚙ **The class is `partial`.** A non-partial class gets no generated code — and no error.

## Which converter

See [converters-and-platforms.md](converters-and-platforms.md) for the converters each adapter ships and for writing your own `IThemeValueConverter`.

⚙ **WPF's adapter `BrushConverter` shares its name with `System.Windows.Media.BrushConverter`.** With both `VeloxDev.DynamicTheme` and `System.Windows.Media` imported, a bare `BrushConverter` in `[ThemeConfig<…>]` is ambiguous. Qualify it as `VeloxDev.DynamicTheme.BrushConverter` or alias it: `using BrushConverter = VeloxDev.DynamicTheme.BrushConverter;`.
