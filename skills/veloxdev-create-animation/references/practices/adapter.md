# Building an adapter

> The umbrella map of Core's adapter interfaces and shared pipelines is [veloxdev-create-adapter](../../../veloxdev-create-adapter/SKILL.md); this page carries the transition half in full.

A GUI gets support by implementing a handful of small classes against Core's interfaces. Nothing in Core knows about any UI framework.

Put them in a namespace of your choosing and mirror the seven official adapters (`Src/Adapters/VeloxDev.<GUI>/TransitionSystem/`), which are the reference implementations.

An adapter needs three namespaces: `VeloxDev.TransitionSystem` for the types users name, `VeloxDev.TransitionSystem.Abstractions` for the bases it derives from (`InterpolatorCore`, `StateCore`, `TransitionInterpreterCore`, `TransitionHostBase`), and `VeloxDev.Threading` for `NonPriority`, `ThreadRef` and `IThreadDispatcher<TPriorityCore>`.

## 1. `UIThreadInspector` — the platform thread seam

Derive from `TransitionHostBase<TPriorityCore>` and answer **three** members. Everything else — inline-versus-queue, the await-only-when-accepted rule and the blocking read — lives in the base and in `VeloxDev.Threading` / `VeloxDev.Lifetime`.

| Member | The question it answers |
| --- | --- |
| `public override ThreadRef ThreadFor(object target)` | which thread owns this target, or `ThreadRef.None` |
| `protected override bool IsCurrentThread(ThreadRef thread)` | whether the calling thread is that one |
| `protected override bool PostCore(object target, ThreadRef thread, Action action, TPriorityCore priority)` | the platform's one queue entry point |

`IsCurrentFor(object target, ThreadRef thread)` is a `protected virtual` fourth member, not abstract: override it when the target can answer more precisely than the opaque handle — WinForms does (`!control.InvokeRequired`), and the same answer is then handed to `PostCore`.

⚙ **Override `InternalPriority` when your priority type is not `NonPriority`.** It is the priority the blocking `Run<T>` read posts at. WPF's default is `Inactive` and Avalonia's is `Default`; WPF, Avalonia and Jalium return `Send`, WinUI returns `Normal`, and MAUI, WinForms and Razor leave the default.

**Route by the target, not by a captured global.** If the target is a UI object it already knows its thread, so a background-thread start marshals straight there with no capture and no wrong-thread hop:

```csharp
// WPF — Src/Adapters/VeloxDev.WPF/TransitionSystem/UIThreadInspector.cs
public override ThreadRef ThreadFor(object target)
{
    try
    {
        var dispatcher = target is DispatcherObject dispatcherObject
            ? dispatcherObject.Dispatcher
            : System.Windows.Application.Current?.Dispatcher ?? Dispatcher.FromThread(Thread.CurrentThread);
        return ThreadRef.From(dispatcher);
    }
    catch (Exception) { return ThreadRef.None; }
}
```

WinUI does the same on `DependencyObject.DispatcherQueue`, falling back to a lazily captured global. Jalium chains four levels — the target, `Application.Current`, the calling thread, then `Dispatcher.MainDispatcher` — so even a plain object falls back to the app's main dispatcher. WinForms cannot name a `Control`'s thread, so it overrides `IsCurrentFor` to ask the Control instead (`!control.InvokeRequired`).

**`PostCore` reports acceptance.** It returns `false` when the action could not be queued at all; `PostAsync` waits on a completion source only after the queue reported acceptance. Check what your host says when the queue is gone (`HasShutdownStarted`, a refused `TryEnqueue`, a detached handle) and return `false`.

**Razor is the documented exception.** `SynchronizationContext.Post` returns `void`: it cannot say whether the circuit's queue is alive, and it throws only when the post itself fails. Razor's `PostCore` therefore returns `false` when `Post` throws (an `OutOfMemoryException` is rethrown) or the `ThreadRef` carries no `SynchronizationContext`, and `true` when `Post` returns. A queue that silently drops the work still returns `true`. Its mitigations are the stale-frame guards in `SamplerSet.Apply`, which drop a late frame, and the run's cancellation token / the host's `Dispose` as the only reliable "still running" signal.

⚙ `IThreadDispatcher.Run<T>` reports the same failure the same way — `default` when the work could not be queued.

**Liveness is a state the host keeps, and it differs per host.** WPF, Avalonia and Jalium carry none (the base's `Lifetime` stays alive). The others each invent something: WinUI reports into `Lifetime` on every enqueue, while MAUI, WinForms and Razor override `IsAlive` from their own signal.

⚙ WinUI reports both directions: `Lifetime.SetAlive(queue.TryEnqueue(...))`.

⚙ WinForms subscribes once, on first capture: `Application.ApplicationExit += OnApplicationExit;`, where `OnApplicationExit` sets `_isAppAlive = false`.

⚙ MAUI counts windows: `Application.Current?.Windows?.Count > 0`.

⚙ Razor has no signal to observe, so it exposes a manual `NotifyShutdown()` for the host to call.

⚙ **Explicit capture is the fallback.** WinUI, WinForms and Razor expose `UIThreadInspector.CaptureUIThread()` for the first start from a background thread of a target that cannot name its own thread. WPF and MAUI resolve from the target or `Application.Current`; Avalonia answers `Dispatcher.UIThread` unconditionally; Jalium falls back from the target through `Application.Current` and the calling thread to `Dispatcher.MainDispatcher`.

**`IsCurrentThread` is the one predicate the base cannot supply** — it holds an opaque handle and cannot compare it to the calling thread. Default it from the target, which is correct for any GUI: a view is created on the UI thread, so the thread a target is on and the application's UI thread are the same one. MAUI inverts its own flag (`!dispatcher.IsDispatchRequired`), so an unknown state is treated as *not* the UI thread and the work is dispatched; WinForms and Razor compare the captured `SynchronizationContext` by reference.

**Run-time exception behaviour is uniform, and Core owns it.** A throw from a callback, a sampler or a host during the run ends the animation and is reported through the effect's `Error` event; nothing propagates to the animation's caller. `SamplerSet` reports and stops the run on the write path. Pre-run validation is the exception: `Execute` calls `CoreValidate` synchronously on the calling thread, so a reference-typed path with no sampler throws `TransitionPathUnsampleableException` to the caller before any frames are scheduled.

⚙ **Re-check cancellation after marshaling.** Core does this in `SamplerSet`; a custom frame path does the same. The write lands on the UI thread whenever the message is pumped, and the animation may have been cancelled in between; checking only before queueing lets a stale frame overwrite a reset.

**Which one to copy:** WPF if your host has a dispatcher; WinForms if it does not. The blocking read is not yours to write — `ThreadDispatcherBase.Run<T>` posts and waits on a `TaskCompletionSource` for every host, so overriding `ThreadFor` and (where needed) `IsCurrentFor` is enough.

### The frame pacer

`TransitionInterpreterCore.CreateFramePacer(object target, IThreadAffinity affinity)` returns a `FramePacerCore` the loop waits through, or null to fall back to the thread-pool timer. Derive it from `affinity.ThreadFor(target)` so the loop and the property writes stay on the same thread; a pacer that disagrees turns every frame into a dispatch.

Every shipped adapter that has a pacer returns a `DispatchedFramePacer` (Core, `VeloxDev.TransitionSystem`). It waits on the shared high-resolution timer and posts the continuation to the platform dispatcher through `protected abstract bool TryPost(Action action)`; an adapter supplies only `TryPost`. A refused post runs the continuation on the waiting thread — the same fallback as a null pacer, where each write marshals itself. A stale post from a superseded arm is dropped by comparing against the current deadline.

Per host: WPF checks `HasShutdownStarted`/`HasShutdownFinished` then calls `InvokeAsync(action, DispatcherPriority.Render)`; Avalonia calls `dispatcher.Post(action, DispatcherPriority.Render)` and catches; Jalium checks `HasShutdownStarted` then calls `BeginInvoke(DispatcherPriority.Render, action)`; WinUI stores the action for a cached `DispatcherQueueHandler` and calls `queue.TryEnqueue(DispatcherQueuePriority.Normal, handler)`; MAUI returns `dispatcher.Dispatch(action)`. WinForms returns its `PostedFramePacer` only when `affinity.IsCurrent(target)` and null otherwise, and posts with `Control.BeginInvoke` on the target's window or a live form. Razor has no pacer — `CreateFramePacer` stays null; Blazor has no timer on the renderer's thread.

⚙ `FramePacerCore.Dispose` stops the wait and releases the pending continuation; `DispatchedFramePacer.Dispose` also disposes the shared wait. The base is what a custom `FramePacerCore` subclasses with `Arm` / `Disarm` and `Fire()`; none of the shipped adapters owns a timer of its own.

## 2. Samplers

One `ISampler` per platform type, registered as a **stateless singleton**. Three members, each called at a different cadence:

⚙ `InterpolatorCore.Prepare<TPriorityCore>(object target, IFrameState state, ITransitionEffectCore effect, ITransitionHost<TPriorityCore> host)` is the settlement point: it reads each declared path on the owning thread, binds `PathIndex.Frozen` arguments once, resolves the sampler (custom → registry → `ISampleable`) and stores both normalized endpoints. Override it only to change that chain — and call the base if you do.

⚙ The per-segment / per-frame cadence, the shared-endpoint rule and the nested-path rule are in [control-and-samplers.md](control-and-samplers.md).

⚙ **The scratch (`ref object? working`) is per segment**, like the endpoints it was built from. Derive its type from the endpoint and re-derive it if the type changes:

```csharp
// Src/Adapters/VeloxDev.WPF/TransitionSystem/Samplers/TransformSampler.cs
if (working is not Transform wt || wt.GetType() != startT.GetType()) { /* build a fresh scratch */ }
```

### Colours

⚙ **R/G/B share one bounded progress; alpha is its own range.** Independent channels let red saturate while green climbs, shifting the hue. Use `new BoundedProgress(t, 0, 255)` for RGB (`new BoundedProgress(t, 0, 1)` where channels are floats, as in MAUI) and let alpha ride raw `t`.

⚙ **Saturate.** A bare byte cast turns 300 into 44.

⚙ **Preserve overshoot.** `Back` and `Elastic` leave `[0,1]`.

⚙ WinUI is the only adapter that blends **premultiplied** (un-premultiply by the interpolated alpha at the end), and it takes the progress from the *visible* colours; each premultiplied channel carries alpha inside it.

### Sizes and lengths

⚙ **Width and height share one zero-floored progress**, so an overshoot cannot skew the shape. Position stays unbounded.

⚙ Core's `IntSampler` rounds to the nearest integer; `LongSampler` truncates (a `decimal` intermediate cast to `long`). Core's `Point`, `Size` and `Rectangle` samplers round with `Math.Round`; WinForms' `Padding` sampler truncates. Sizes clamp at zero; positions stay unbounded.

⚙ Some framework types validate in their constructor and *throw* rather than truncate — `GridLength` is one — so clamp before you build the value.

⚙ **Corner radii clamp each corner independently**; WinUI does this.

### Values that are discrete

Some values have no meaningful midpoint — a unit kind, an inset flag, a shadow's brush. Switch at a threshold instead of interpolating (`t >= 0.5 ? end : start`, or `t >= 1` when the value is only valid at an endpoint). When two endpoints are not comparable at all, choose the branch that reaches the target: WinUI's `GridLengthSampler` switches to the end value; Avalonia's holds the start value.

### Reference-type products (brushes, transforms, effects)

The endpoints are factories, and what you do in between depends on whether the two are comparable:

⚙ **Same concrete type and same shape** (equal gradient stop counts, for instance) → interpolate field by field into the scratch. Gradient stop **offsets share one bounded progress** so the stops keep their spacing instead of crossing.

⚙ **Different concrete types** → choose a strategy. A real cross-fade renders each endpoint to a bitmap and blends by opacity, with the blend factor clamped; a cross-fade cannot express an overshoot. The cheap path picks one representative colour and puts it in a scratch solid.

⚙ **Pick the representative stop per host.** WinUI and Jalium take the **last** stop; Avalonia and MAUI take the **first**.

⚙ **Jalium's blending dead ends.** Jalium has no compositing brush, and its source documents the two routes that do not work: `RenderTargetBitmap`'s drawing context accepts only solid colours (gradients draw nothing, and `PushOpacity`/`DrawImage` are stubs, leaving the bitmap empty), and `DrawingBrush` renders nothing at all — measured at 0 of 9800 pixels. Either route makes overshoot frames *absent*, and an invisible frame cannot be told apart from an animation that never ran.

⚙ **Transforms**: keep the last transform of each type inside a group, take the union of types across both endpoints, pair by type, interpolate, recombine; on a type mismatch fall back to element-wise matrix lerp. Directional angles need their own helper (wrap the delta into ±360). **Gate the clone fast path on the exact known types** — Avalonia, Jalium and WinUI do (`IsKnownTransform`); their `CloneTransform` has no case for a custom subclass. WPF instead falls back to `Freezable.Clone()`, and its `MutateInPlace` has no case for the subclass, so the scratch is written back unmutated; exclude unknown subclasses in your own adapter. **Wrap a single transform in a `TransformGroup` only when there really are several** — a group changes the runtime type and breaks nested paths.

## 3. The public type closure

Each adapter closes Core's generic base with its own state, effect, interpreter, host and priority type. WPF's closure is the reference; the other six have the same shape with their platform types.

```csharp
// Src/Adapters/VeloxDev.WPF/TransitionSystem/
public class Transition : TransitionCore { }   // the static control plane

public class State : StateCore { }

public class TransitionEffect : TransitionEffectCore<DispatcherPriority>
{
    public override DispatcherPriority Priority { get; set; } = DispatcherPriority.Render;
}

public class TransitionInterpreter()
    : TransitionInterpreterCore<TransitionEffect, DispatcherPriority>
{
    protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
        => affinity.ThreadFor(target).TryGet<Dispatcher>(out var dispatcher)
            ? new DispatcherFramePacer(dispatcher)
            : null;

    private sealed class DispatcherFramePacer(Dispatcher dispatcher) : DispatchedFramePacer
    {
        protected override bool TryPost(Action action)
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
            dispatcher.InvokeAsync(action, DispatcherPriority.Render);
            return true;
        }
    }
}

public class TransitionScheduler
    : TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, DispatcherPriority> { }

public class Transition<T>
    : TransitionCore<T, State, TransitionEffect, Interpolator,
        UIThreadInspector, TransitionInterpreter, DispatcherPriority>
    where T : class
{
    public static Transition<T> Create() => TransitionCore.Create<Transition<T>>();
    // typed Property(...) overloads declared by this adapter
}
```

⚙ The same priority type is the seventh argument here and the type `CreateScheduler` tests the effect against. Each adapter also ships a `TransitionEffects` type with `Empty` (duration 0), `Theme` (0.46 s) and `Hover` (0.32 s).

## 4. Registration

Core pre-registers everything framework-free — the primitives, `System.Drawing` structs, and `System.Numerics` types on targets that have them (the `netstandard2.0` target omits the `System.Numerics` registrations) — so register only what your framework owns:

```csharp
public class Interpolator : InterpolatorCore
{
    static Interpolator()
    {
        RegisterInterpolator(typeof(Brush), new BrushSampler());
        // …whatever this framework owns
    }

    // The platform's priority type — see [Priority](#5-priority).
    public override TransitionSchedulerCore? CreateScheduler(object target, ITransitionEffectCore effect)
        => effect is ITransitionEffect<MyPriority>
            ? (TransitionSchedulerCore)TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, MyPriority>.FindOrCreate(target)
            : null;
}
```

⚙ **`CreateScheduler` is the theme-switch seam.** It returns a scheduler for the platform's effect type and `null` otherwise, built with `FindOrCreate`. The host must also call `ThemeManager.SetPlatformInterpolator(new Interpolator())` once at startup (the WPF demo does it in `Examples/Theme/WPF/Demo/App.xaml.cs`). Without either, a theme switch is instant with nothing logged.

⚙ **Go through `FindOrCreate`.** Only that call files the scheduler under the target, and that registration is what a later `Transition.Pause` / `Seek` / `Exit(target)` reads. A scheduler constructed directly animates correctly and can never be controlled.

⚙ Returning null is a legitimate answer — it is how a platform says "this effect is not mine". The effect test mirrors the cast the scheduler itself performs before running, so leaving it out leaves a scheduler that silently draws nothing.

⚙ **Register the type your users declare; the lookup walks upward.** A property declared as `LinearGradientBrush` finds the sampler registered for `Brush`, and one declared as `SolidColorBrush` finds the one registered for `IBrush`. The walk is exact type, then base classes nearest-first, then interfaces (ordered by name when several match). A registration for a concrete type is redundant when its base or interface is already registered.

⚙ **The walk only goes up, so a concrete registration leaves base-declared properties unserved.** A property declared as `Effect` never reaches a sampler registered for `DropShadowEffect`; the declaration is rejected at `Execute` with `TransitionPathUnsampleableException`, and `Prepare` reports `Unsampled` when driven directly. Register the type your users will *declare*; if that is the abstract base, the sampler handles the whole family. WPF is the worked example: its `UIElement.Effect` DP is declared `Effect`, so it registers `typeof(Effect)` and its `DropShadowEffectSampler` serves the family — pairing two `DropShadowEffect`s field by field, and switching at `t >= 0.5` for a pair it cannot compare.

⚙ **The key's type is the type your sampler gets handed — check that line against the cast in the sampler's body.** Two types sharing a *simple name* in different assemblies are two different keys and coexist happily; what breaks is a sampler that unboxes the *other* assembly's type — the first frame throws `InvalidCastException` and the run is cancelled rather than degraded. The acceptance suite's key check resolves each entry's declared type against the live registry.

⚙ **A more general registration must handle the whole family.** Registering `Brush` means your sampler will be handed gradients, not only solids; `Size` does not cover `SizeF` (it has its own registration), but a custom subclass of a registered type will reach you. Handle the subclasses. For a family member you genuinely cannot interpolate, hand back one of the endpoints you were given.

## 5. Priority

Use the framework's dispatcher-priority type when it has one, and `NonPriority` when it does not.

| Adapter | `TPriorityCore` |
| --- | --- |
| WPF, Avalonia, Jalium | `DispatcherPriority` |
| WinUI | `DispatcherQueuePriority` |
| MAUI, WinForms, Blazor | `NonPriority` |

⚙ The priority type is used in **two** places, and the table above covers both: the `TPriorityCore` argument of the core base `TransitionCore<T, TStateCore, TEffectCore, TInterpolatorCore, THost, TTransitionInterpreterCore, TPriorityCore>` (the seventh in that base's list, which each adapter closes over in `Transition<T>`), and the type `CreateScheduler` tests the effect against.

⚙ `NonPriority` costs nothing per frame: the sampling loop stays on the priority-free path.

⚙ Pick a sensible default for `TransitionEffect.Priority`. The adapters with a priority type default to `DispatcherPriority.Render`; WinUI defaults to `DispatcherQueuePriority.High`.

## Verifying an adapter

⚙ Copy the shape of `Examples/Transition/<GUI>/Demo`: a window listing one case per sampler, a case that starts a real transition on a real control, and a payload the automation can read.

⚙ If the project also runs the acceptance suite, an adapter is registered in two places — `Drivers/DemoCatalog.cs` (one line) and `Suites/PlatformSuites.cs` (one class that opens and closes the demo). In a VeloxDev source checkout, `Src/Test/Functional/AutoTest/AGENTS.md` is the operating guide.

⚙ The acceptance suite verifies **every published sampler** (`Src/Test/Functional/AutoTest/Samplers/`): most against a closed form; the framework-object samplers that cannot be constructed in a process without the XAML/MAUI runtime are exercised in a real running app by the AT suite. A coverage test fails if a published sampler has no entry in either list. Adding a sampler means adding its row there.

⚙ Each row also carries the **declared type of the property it animates**, and that type is the registration key. The suite resolves it against the live registry (it runs your adapter's `Interpolator` static constructor to get one) and fails when the key lands on a different sampler or on none at all.

When an adapter drops frames, hangs, or snaps a theme switch, read [references/pitfalls/adapter.md](../pitfalls/adapter.md).
