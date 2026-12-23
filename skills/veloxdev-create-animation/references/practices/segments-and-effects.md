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

Defaults: `Duration` 0, `IsAutoReverse` false, `LoopTime` 0, `FPS` 60, `Ease` `Eases.Default`.

⚙ The `Eases` families are `Sine`, `Quad`, `Cubic`, `Quart`, `Quint`, `Expo`, `Circ`, `Back`, `Elastic` and `Bounce`, each as `In` / `Out` / `InOut`, plus `Eases.Default` for a straight line.

⚙ **Easing is not clamped.** `Back` and `Elastic` leave `[0,1]` and overshoot the end value. What an overshoot *means* is per-sampler: numeric samplers extrapolate past the endpoint, while the remaining ones pin to it.

⚙ Adapters also ship ready-made effects: `TransitionEffects.Empty` (duration 0, "land here now"), `TransitionEffects.Theme` (0.46 s, the theme-switch effect the demos pass to `ThemeManager.Transition`) and `TransitionEffects.Hover` (0.32 s).

⚙ **The lifecycle args carry timeline position.** The seven lifecycle events (`Awaked`, `Start`, `Update`, `LateUpdate`, `Canceled`, `Completed`, `Finally`) are `EventHandler<TransitionEventArgs>`. `TransitionEventArgs` has `Loop` (`int`, the pass of the running segment, `0` on its first) and `Cycle` (`long`, the pass index of the run, spanning the chain's segments), plus `Handled` / `DeltaTime` / `TotalTime` inherited from `TimeLineEventArgs` (`VeloxDev.TimeLine`); setting `Handled = true` ends the run.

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

⚙ **`Repeat(n)` configures the segment it is written after.** Its loop wraps the chain *from the first segment through that one*, for `n` **additional** iterations: `Repeat(0)` — the default — runs the segment once, `Repeat(2)` runs a chain three times, and `int.MaxValue` runs it forever. A count on an earlier segment wraps only the prefix through it, so counts on several segments nest; put the whole-chain count — and any forever count — on the last segment. `Transition.Exit` stops a forever loop between iterations. The three-phase chain in [flow.md](flow.md) is a worked example with `Repeat(int.MaxValue)` on its last segment.

⚙ **Every iteration after a segment's first replays the endpoints that first iteration captured**, the same rule a single segment's `LoopTime` follows. Make the end of a loop land in the same state as its start, so the seam is invisible.

⚙ **A looping pass takes time.** Give every looping segment a non-zero `Duration`; a "land here now" effect belongs in a non-looping chain.

## Frame hooks

⚙ **When the platform needs a frame hook, attach it with the setter overload.** A renderer that keeps retained drawing — WPF, or Blazor's component tree — needs a notice to repaint, so such a view ends each segment with:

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

⚙ A declaration whose endpoints come from the caller is built per caller, not cached: a view whose phase endpoints come from its own colours builds it once per view and rebuilds it when that colour changes. Only constant-endpoint declarations are `static readonly`.

When a loop stops early, a forever loop cannot be stopped, or a frame hook fires late, read [pitfalls/segments.md](../pitfalls/segments.md).
