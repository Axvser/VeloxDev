# Controlling a run and extending the samplers

## Controlling a running animation

All of it is addressed by **target**, and all of it is static on `Transition`:

```csharp
Transition.Pause(target, IncludeMutual: true, IncludeNoMutual: true);
Transition.Resume(target, IncludeMutual: true, IncludeNoMutual: true);
Transition.SetRate(target, 0.25d, IncludeMutual: true, IncludeNoMutual: true);
Transition.Seek(target, TimeSpan.FromMilliseconds(300), IncludeMutual: true, IncludeNoMutual: true);
Transition.Seek(target, 1, TimeSpan.FromMilliseconds(300));   // pass number, then position
Transition.Exit(target, IncludeMutual: true, IncludeNoMutual: true);

var at = Transition.Position(target);
var pass = Transition.Cycle(target);
var paused = Transition.IsPaused(target);
var rate = Transition.Rate(target);
```

⚙ `Exit` **freezes in place** — it does not jump to the end. Writing the declared start back is a separate step, and it is the caller's job.

⚙ `IncludeMutual` / `IncludeNoMutual` select which animations the call reaches: mutual ones (started with the default `Execute`) and concurrent ones (started with `CanMutualTask: false`). Pass both unless you have a reason not to. The defaults are `IncludeMutual: true`, `IncludeNoMutual: false`, so a bare `Transition.Pause(target)` leaves concurrent runs alone.

⚙ The schedulers under a target are also readable directly (`using VeloxDev.TransitionSystem.Abstractions;`): `TransitionSchedulerCore.TryGetMutualScheduler(target, out var mutual)` and `TryGetNoMutualScheduler(target, out var schedulers)`, and `RemoveNoMutualScheduler(target)` stops and removes the concurrent ones. There is no `RemoveMutualScheduler`: the mutual scheduler is cached for the target's lifetime.

⚙ A declaration also exposes the same control plane as instance methods (`Pause`, `Resume`, `SetRate`, `Seek`, `Exit`, `Position`, `Cycle`, `IsPaused`, `Rate`) taking the target.

⚙ Pause keeps the position frozen and costs no timer wake-ups; rate changes take effect without a jump; time only moves forwards; a negative rate is rejected.

⚙ `Seek` re-anchors the run to a pass and a position; seeking past the end of a pass finishes it at the endpoint. `Cycle` / `Position` read the first run on the target. These are per-target, while `Pause` / `Resume` / `SetRate` move a shared timeline when several runs are anchored to it.

## Custom samplers

To interpolate a type the adapter does not cover, implement `ISampler` and attach it to one path — or register it for the whole application.

```csharp
// per path, in the chain:
.Interpolator((MyNode n) => n.Accent, new MyStepSampler())

// or application-wide:
Interpolator.RegisterInterpolator(typeof(MyColor), new MyColorSampler());
```

⚙ `ISampler` is three members — `NormalizeStart`, `NormalizeEnd`, `InsertFrame` — and implementations are **stateless**: the registered instance is shared process-wide, and the start/end values handed to `InsertFrame` are shared with the snapshot and must not be mutated.

```csharp
// Shape only — Core registers a Vector2 sampler on targets that have System.Numerics.
public sealed class MyVectorSampler : ISampler
{
    public object? NormalizeStart(object? start, object? end, object? options) => start;
    public object? NormalizeEnd(object? start, object? end, object? options) => end;

    public void InsertFrame(object target, ITransitionProperty property, ref object? working,
                            object? start, object? end, object? options, double t)
        => property.WriteTyped(ref working, target,
               Vector2.Lerp((Vector2)start!, (Vector2)end!, (float)t));
}
```

⚙ `.Interpolator(...)` is an **extension method**; its generic arguments are inferred from the lambda. Write the lambda's parameter type explicitly (`(MyNode n) => …`); `.Property(...)` is an instance method on `Transition<T>` and needs no explicit type.

⚙ `NormalizeStart` / `NormalizeEnd` run **once per segment**; `InsertFrame` runs **once per frame**. Put anything expensive in the normalizers.

⚙ **When the product feeds a nested path, `t == 0` and `t == 1` hand back the caller's own instance.** A path such as `((TranslateTransform)x.RenderTransform).X` depends on the runtime type the endpoint was declared with; returning a scratch object would replace it. The transform samplers early-return `start` / `end` at exactly those times; Core makes the pass's final frame exact.

⚙ **A struct with no registered sampler is animated as a whole by implementing `ISampleable`.** `GetAnimatableMembers()` returns the members to interpolate, in the order `CreateFrameValue(memberValues)` expects them. Declare them with `TransitionProperty.ReadableMembers<T>(…)` (not `Members<T>`) and return that; `CreateFrameValue` constructs through the struct's own constructor. An all-`double` struct can additionally implement `IDoubleSampleable` (`DoubleMemberCount`, `WriteDoubleFrame`) for the unboxed lane.

```csharp
public readonly struct MyRect : ISampleable
{
    public MyRect(double width, double height) { Width = width; Height = height; }
    public double Width { get; }
    public double Height { get; }

    public IReadOnlyList<ITransitionProperty> GetAnimatableMembers() =>
        TransitionProperty.ReadableMembers<MyRect>(r => r.Width, r => r.Height);

    public object? CreateFrameValue(IReadOnlyList<object?> memberValues) =>
        new MyRect((double)memberValues[0]!, (double)memberValues[1]!);
}
```

⚙ **A registration covers the type you declare.** The lookup walks exact type, base classes, then interfaces, and only upward; register the general type. The worked example is in [adapter.md §4](adapter.md#4-registration).

⚙ **Register a custom sampler before the switch or animation that needs it.** `InterpolatorCore` exposes its registry through `TryGetInterpolator` / `RegisterInterpolator` / `UnregisterInterpolator`; there is no public registry property.

## How a platform adapter enters

A UI framework gets animation support by implementing `UIThreadInspector`, the samplers for its value types, and an `Interpolator` that registers them and implements `CreateScheduler`. Full contract, per class, including the traps that differ between the seven shipped adapters: [adapter.md](adapter.md).

⚙ Start from the shipped adapter whose host most resembles yours (`Src/Adapters/VeloxDev.<GUI>/TransitionSystem/`).

## Pitfalls

When a run stops early, a loop cannot be stopped, or a custom type never animates, read [references/pitfalls/segments.md](../pitfalls/segments.md) and [references/pitfalls/samplers.md](../pitfalls/samplers.md).
