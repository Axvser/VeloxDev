# Segments and effects

## Effects

```csharp
.Effect(new TransitionEffect()
{
    Duration = TimeSpan.FromSeconds(2),   // how long one segment runs
    IsAutoReverse = true,                 // run back to the start when it reaches the end
    LoopTime = 2,                         // repeat this segment's pass; int.MaxValue = forever
    FPS = 60,                             // a maximum sample rate, not a frame grid
    Ease = Eases.Cubic.Out,               // the easing curve
})
```

⚙ Ten curve families ship under `Eases`, each as `In` / `Out` / `InOut` — `Sine`, `Quad`, `Cubic`, `Quart`, `Quint`, `Expo`, `Circ`, `Back`, `Elastic`, `Bounce` — plus `Eases.Default` for a straight line.

⚙ **Easing is not clamped.** `Back` and `Elastic` are meant to leave `[0,1]` and overshoot the end value. What an overshoot *means* is per-sampler: numeric samplers extrapolate past the endpoint, while the remaining ones pin to it.

⚙ Adapters also ship ready-made effects: `TransitionEffects.Empty` is a zero-duration one for "land here now", `TransitionEffects.Theme` is the effect the theme switch uses, and `TransitionEffects.Hover` is a starting point.

⚙ **The event args carry position, not an outcome triple.** The seven lifecycle events (`Awaked`, `Start`, `Update`, `LateUpdate`, `Canceled`, `Completed`, `Finally`) are `EventHandler<TransitionEventArgs>`. `TransitionEventArgs` has `Loop` (`int`, the pass of the running segment, `0` on its first) and `Cycle` (`long`, the target's pass count), plus `Handled` / `DeltaTime` / `TotalTime` inherited from `TimeLineEventArgs`; setting `Handled = true` ends the run.

⚙ The two diagnostic events are typed: `Warn` is `EventHandler<TransitionEventArgs<WarnStage, string>>` and `Error` is `EventHandler<TransitionEventArgs<ErrorStage, Exception>>`; each argument exposes `Stage` and `Value`. `WarnStage` is `Unreadable` / `Unsampled` / `Dropped`; `ErrorStage` names the failed step — `Sampling`, `Run`, `Marshaling`, `Awake`, `Prepare`, then the lifecycle event when a subscriber threw. Deduplication is per diagnostics instance.

## Segments

```csharp
// A small model is the target; the real control can be a member of it.
sealed class StepTarget
{
    public double Opacity { get; set; }
    public double OffsetX { get; set; }
    public double Scale { get; set; }
}

Transition<StepTarget>.Create()
    .Property(t => t.Opacity, 1d)
    .Effect(new TransitionEffect { Duration = TimeSpan.FromMilliseconds(200) })
    .AwaitThen(TimeSpan.FromMilliseconds(100))   // wait, then start the next segment
    .Property(t => t.OffsetX, 40d)
    .Effect(new TransitionEffect { Duration = TimeSpan.FromMilliseconds(300) })
    .Then()
    .Property(t => t.Scale, 1.2d)
    .Effect(new TransitionEffect { Duration = TimeSpan.FromMilliseconds(150) })
    .Repeat(int.MaxValue)
    .Execute(target);
```

⚙ `.Await(ts)` waits before this segment. `.AwaitThen(ts)` waits **after** the previous segment finishes, then starts the next node. `.Then()` moves on with no wait.

⚙ `.Then()` and `.AwaitThen(ts)` return the **next** node, so every `.Property(...)` and `.Effect(...)` written after one of them belongs to that next segment. `.Await(ts)` attaches the wait to the node you are already on and returns that same node.

⚙ Time spent paused inside a wait is not consumed — a pause of any length leaves the remaining delay unchanged.

⚙ **A chain runs every segment, and `Repeat(n)` loops it.** `Repeat` configures the segment it is written after, and that segment's loop wraps the chain *from its first segment through that one*, n further iterations — a count on the last segment repeats the whole chain, and counts on several segments nest by where they end:

```csharp
// The tree's two phase scalars: how far the band has travelled, and how lit it is.
// The demo's WorkflowFlowClock owns the transition; the link view only subscribes and copies these.
private const double BandFormed = 0.30;
private const double BandLeaving = 0.78;

private static readonly Transition<WorkflowFlowClock> Flow =
    Transition<WorkflowFlowClock>.Create()
        // phase one: leave the sender, lighting up as it goes
        .Property(c => c.BandHead, BandFormed)
        .Property(c => c.BandIntensity, 1d)
        .Effect(new TransitionEffect()
        {
            Duration = TimeSpan.FromMilliseconds(450),
            Ease = Eases.Default,
        })
        .Then()
        // phase two: fully lit, travelling
        .Property(c => c.BandHead, BandLeaving)
        .Effect(new TransitionEffect()
        {
            Duration = TimeSpan.FromMilliseconds(700),
            Ease = Eases.Default,
        })
        .Then()
        // phase three: arrive and go dark. Both ends are the "no light" state, so the loop seam is invisible.
        .Property(c => c.BandHead, 1d)
        .Property(c => c.BandIntensity, 0d)
        .Effect(new TransitionEffect()
        {
            Duration = TimeSpan.FromMilliseconds(450),
            Ease = Eases.Default,
        })
        .Repeat(int.MaxValue);
```

⚙ `WorkflowFlowClock` is a demo type, not a package type; [flow.md](flow.md) gives its minimal shape and the point at which each platform installs the driver.

⚙ **Every iteration after a segment's first replays the endpoints that first iteration captured**, the same rule a single segment's `LoopTime` follows. Make the end of a loop land in the same state as its start, so the seam is invisible.

⚙ A count on the last segment spans the whole chain. A count on an earlier segment wraps only the chain from its first segment through that one, so counts on several segments nest. `Repeat(0)` — the default — runs the segment's loop once; the count is *additional* iterations, so `Repeat(2)` runs the chain three times and `int.MaxValue` runs it forever. `Transition.Exit` stops a forever loop between iterations. Put a forever count on the last segment.

⚙ **A looping pass takes time.** Give every looping segment a non-zero `Duration`; a "land here now" effect belongs in a non-looping chain.

## Frame hooks

⚙ **When the platform needs a frame hook, attach it with the setter overload.** A renderer that keeps retained drawing — WPF, or Blazor's component tree — sees the change when told, so such a view can end each segment with:

```csharp
.Effect(e =>
{
    e.Duration = TimeSpan.FromMilliseconds(200);
    e.Ease = Eases.Sine.InOut;
    e.LateUpdate += (_, _) => InvalidateVisual();          // Blazor: InvokeAsync(StateHasChanged)
})
```

`Update` runs *before* the frame is applied and `LateUpdate` after, and a replay fires them per cycle like any other pass. Attach an instance handler to a declaration built per view.

⚙ **Prefer the platform's own change notification where one exists.** A WPF dependency property registered with `AffectsRender`, or a `PropertyMetadata` callback into `InvalidateVisual`, needs no per-frame handler.

⚙ **A declaration whose endpoints come from the caller is built per caller, not cached.** A declaration that reads only constants can be `static readonly`; a view whose phase endpoints come from its own colours builds the declaration once per view and rebuilds it when that colour changes.

When a loop stops early, a forever loop cannot be stopped, or a frame hook fires late, read [pitfalls/segments.md](../pitfalls/segments.md).
