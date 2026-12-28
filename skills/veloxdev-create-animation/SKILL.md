---
name: veloxdev-create-animation
description: Write VeloxDev interpolation animations — pick the adapter package for the project's GUI, declare transitions in the canonical layout, choose static-reuse or create-and-discard, express indices (constant, live, frozen), interpolate a custom type with ISampler / ISampleable, pause / resume / seek / rate a running animation, build chains and flow animations, and build an adapter for a GUI that has no official one. Use when adding, fixing or porting an animation or transition, or when animating a custom view on any supported GUI.
---

## Responsibility

Write interpolation animations against one VeloxDev adapter package for the project's GUI, using the declaration layout and runtime rules below.

## Package selection

Identify the project's GUI, then reference **one** package.

| GUI | Package |
| --- | --- |
| WPF | `VeloxDev.WPF` |
| Avalonia | `VeloxDev.Avalonia` |
| WinUI 3 / Windows App SDK | `VeloxDev.WinUI` |
| .NET MAUI | `VeloxDev.MAUI` |
| Windows Forms | `VeloxDev.WinForms` |
| Blazor / Razor | `VeloxDev.Razor` |
| Jalium | `VeloxDev.Jalium` |

```powershell
dotnet add package VeloxDev.WPF   # or the adapter for your GUI; brings Core
```

The adapter package brings `VeloxDev.Core` transitively; add `VeloxDev.Core` explicitly for its non-UI parts.

If the project's GUI is not in that table, read [references/practices/adapter.md](references/practices/adapter.md) before writing animation code.

⚙ **WinForms' visual XAML uses Easel's own animation engine, not HWND controls.** The trigger-action, keyframe, composition and interpolation guide is in the companion `easel-build-winforms-xaml-ui` skill's animation reference (distributed with Easel; in a source checkout at `SubRepos/Easel/skills/easel-build-winforms-xaml-ui/references/animation.md`). Easel needs no adapter installation or backend registration. The adapter's `Transition<T>` does not join Easel's animation layer, triggers or binding precedence; XAML-driven animation uses `VisualTransition` and trigger actions. See [references/practices/winforms-xaml.md](references/practices/winforms-xaml.md). The rest of this page applies to plain WinForms code and the other six adapters.

`using VeloxDev.TransitionSystem;` covers the everyday API — `Transition<T>`, `Transition`, `TransitionEffect`, `Eases`, `TransitionEffects`, `PathIndex`, `ISampler`, `ISampleable`, the event args and the path exceptions. The support types live in `VeloxDev.TransitionSystem.Abstractions`: `TransitionProperty` (`ReadableMembers` / `Members`), `InterpolatorCore`, `SamplerSet`, and the scheduler / interpreter / host bases. `using VeloxDev.Timing;` covers `ITimeSourceControl` and `TimerCore`; `using VeloxDev.TimeLine;` covers `TickManager` and `TimeLineEventArgs`. Every adapter exposes the same `VeloxDev.TransitionSystem` surface. Six of the seven also declare the generic `Property<TValue>` overload; **Razor offers typed overloads only** (`int`, `string?`, `double`, `float`, `decimal`, the `System.Drawing` structs and the `System.Numerics` types), so generic `Property` code does not compile there unchanged.

Typed `Property` overloads are per adapter otherwise. Jalium declares the generic `TValue` overload and typed overloads for `Point`, `Rect`, `Thickness`, `CornerRadius`, `Size`, `Color`, `Brush`, `Transform` (an `ICollection<Transform>`), `Transform3D`, `int`, `double` and `float`. **`decimal` has no sampler:** Core registers none; the six adapters that declare a `decimal` overload accept the call and skip the path at run time, and Jalium reaches the same skip through its generic `Property<TValue>`.

## The canonical layout

The declaration below is WPF's shape (with `using System.Windows.Shapes;`, `using System.Windows.Media;` and `using VeloxDev.TransitionSystem;`); Avalonia, WinUI and Jalium compile the same statement: their elements expose `Opacity` and a mutable `RenderTransform`.

```csharp
private static readonly Transition<Rectangle> Shift =
    Transition<Rectangle>.Create()
        .Property(r => r.Opacity, 0d)
        .Property(r => ((TranslateTransform)r.RenderTransform).X, 40d)
        .Effect(new TransitionEffect()
        {
            Duration = TimeSpan.FromMilliseconds(2000),
            Ease = Eases.Sine.InOut,
        });
```

⚙ The target's `RenderTransform` must already be a `TranslateTransform` — the nested path casts it. Create it on the control before the first `Execute`:

```csharp
var box = new Rectangle
{
    Width = 80,
    Height = 40,
    Opacity = 1d,
    RenderTransform = new TranslateTransform(),
};
Shift.Execute(box);
```

⚙ `Transition<T>` — `T` (`where T : class`) is the object the paths read and write. It is not necessarily the control: a small model object holding the control plus any index/value read from elsewhere is the normal target.

⚙ **`RenderTransform` and layout members are the platform's.** MAUI has no transform object: animate `TranslationX` / `TranslationY`, `WidthRequest` / `HeightRequest`, and `Scale` / `Rotation`. Razor/Blazor animates a plain model and maps the scalars to CSS; WinForms animates CLR wrappers, and its XAML surface uses Easel (above). The builder shape is the same; the path members are the ones the platform exposes.

⚙ `Transition<T>.Create()` sits on its own line, indented one level from the field.

⚙ **One `.Property(...)` per line**, indented one more level.

⚙ **The opening brace follows the initializer's shape.** For a multi-member initializer write `new TransitionEffect()` and put `{` on the **next** line, members one per line, closing with `});`. For a one- or two-member initializer written on a single line, keep the brace on that line: `.Effect(new TransitionEffect { Duration = …, Ease = … })`.

⚙ The declaration ends at `Create()...Effect(...)`. `Execute` is the terminal call: a separate statement for a reused declaration, and chained at the end of a one-shot declaration. It is never part of the cached declaration.

## Which form to use

**Same shape and same endpoint every time → the `static readonly` canonical layout above.**

**Endpoint or path computed per call → build at the call site and let it go:**

```csharp
Transition<Border>.Create()
    .Property(b => b.Width, requestedWidth)
    .Effect(new TransitionEffect()
    {
        Duration = TimeSpan.FromMilliseconds(240),
        Ease = Eases.Cubic.Out,
    })
    .Execute(border);
```

⚙ **A declaration is immutable and reusable.** Holding it in a `static readonly` field and calling `Execute` many times — including on different targets at once — is the intended use.

⚙ **A declaration that reads a local is built per caller.** An endpoint local is frozen when the declaration is built; an index local is captured by the closure and read live.

## Where to read next

| You are about to… | Read |
| --- | --- |
| Express an index (constant, live, frozen) | [references/practices/declarations.md](references/practices/declarations.md#indices) |
| Chain segments, repeat, wait, add a frame hook | [references/practices/segments-and-effects.md](references/practices/segments-and-effects.md) |
| Pause, resume, seek, set a rate, stop | [references/practices/control-and-samplers.md](references/practices/control-and-samplers.md#controlling-a-running-animation) |
| Interpolate a custom type | [references/practices/control-and-samplers.md](references/practices/control-and-samplers.md#custom-samplers) |
| Animate a link's travelling highlight / a flow | [references/practices/flow.md](references/practices/flow.md) |
| Animate a WinForms visual XAML element (Easel `VisualTransition`, trigger actions or element `Transitions`) | [references/practices/winforms-xaml.md](references/practices/winforms-xaml.md) · companion `easel-build-winforms-xaml-ui` skill |
| Build an adapter for another GUI | [references/practices/adapter.md](references/practices/adapter.md) |

## Pitfalls

Each entry is a failure the repository has actually hit.

| Symptom | Read |
| --- | --- |
| A cached declaration animates the first caller's value | [references/pitfalls/declarations.md](references/pitfalls/declarations.md) |
| An index write does nothing, or lands on the wrong slot | [references/pitfalls/declarations.md](references/pitfalls/declarations.md) |
| An animation stops early, loops forever, or cannot be stopped | [references/pitfalls/segments.md](references/pitfalls/segments.md) |
| A custom type never animates, or a sampler is never reached | [references/pitfalls/samplers.md](references/pitfalls/samplers.md) |
| A flow freezes, stutters, or runs one timer per link | [references/pitfalls/flow.md](references/pitfalls/flow.md) |
| An adapter hangs, dispatches every frame, or snaps a theme switch | [references/pitfalls/adapter.md](references/pitfalls/adapter.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/Transition/<GUI>/Demo` — one runnable demo per supported GUI, all exercising the same API. (Blazor's is nested one level deeper: `Examples/Transition/Blazor/Demo/Demo`.) `SamplerSubject.cs` is the object the animations write into; `SamplerProbe.cs` is one row per sampler and the two indexed paths. Both are `internal` to the demo project — read them for the shape, do not reference them. Blazor has no `SamplerSubject.cs`; it animates a plain `INotifyPropertyChanged` model (`Demo/Demo/Models/BoxModel.cs`).

⚙ `Src/Test/Functional/AutoTest/AGENTS.md` — how the acceptance suite is run and extended.

⚙ The engine contract is pinned by `Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/TransitionSystem/` and `.../Timing/`; run them with `dotnet test Src/Test/Functional/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj --filter "FullyQualifiedName~TransitionSystem|FullyQualifiedName~Timing"`.
