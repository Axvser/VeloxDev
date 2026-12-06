# Flow — the travelling highlight on a link

A settled link can carry a travelling highlight, so its direction is read from motion rather than from a small arrowhead. The animation belongs to the **tree**: every link travels the same three phases, so the motion is owned once and the views only sample it.

## The shared clock

`WorkflowFlowClock` (in `Examples/Workflow/Common/Lib`, compiled into the shared demo library) is one clock per tree:

```csharp
// The platform's link view installs its driver factory once.
WorkflowFlowClock.RegisterDriver(static clock => new FlowDriver(clock));

// A link view subscribes while it is attached and unsubscribes when released.
var clock = WorkflowFlowClock.ForLink(link);
clock?.Subscribe(OnClockTick);      // reference-counted: first subscriber starts, last stops
clock?.Unsubscribe(OnClockTick);
```

`WorkflowFlowClock` and `IWorkflowFlowDriver` are **demo-only types**: they live in `Examples/Workflow/Common/Lib/ViewModels/Workflow/WorkflowFlowClock.cs` and no published package contains them. Reimplement them in your project in this shape, or substitute your own flow owner.

Minimal clock shape:

- `double BandHead` / `double BandIntensity` — the two scalars the transition writes.
- `EventHandler<TransitionEventArgs> LateUpdateHandler` — one cached delegate handed to every phase effect.
- `static void RegisterDriver(Func<WorkflowFlowClock, IWorkflowFlowDriver>)` — the platform installs its `Transition<WorkflowFlowClock>` factory once.
- `static WorkflowFlowClock? ForLink(ILinkComponent)` — resolve the link's tree through its slot and node parents; cache one clock per tree.
- `Subscribe(Action)` / `Unsubscribe(Action)` — reference-counted; the first subscriber starts the driver, the last stops it.

```csharp
public interface IWorkflowFlowDriver
{
    void Start();
    void Stop();
}
```

```csharp
// Where each phase ends inside the band's travel.
private const double BandFormed = 0.30;
private const double BandLeaving = 0.78;

private sealed class FlowDriver : IWorkflowFlowDriver
{
    private readonly WorkflowFlowClock _clock;
    private readonly Transition<WorkflowFlowClock> _flow;

    public FlowDriver(WorkflowFlowClock clock)
    {
        _clock = clock;
        _flow = Transition<WorkflowFlowClock>.Create()
            .Property(c => c.BandHead, BandFormed)
            .Property(c => c.BandIntensity, 1d)
            .Effect(PhaseEffect(clock, TimeSpan.FromMilliseconds(450)))
            .Then()
            .Property(c => c.BandHead, BandLeaving)
            .Effect(PhaseEffect(clock, TimeSpan.FromMilliseconds(700)))
            .Then()
            .Property(c => c.BandHead, 1d)
            .Property(c => c.BandIntensity, 0d)
            .Effect(PhaseEffect(clock, TimeSpan.FromMilliseconds(450)))
            .Repeat(int.MaxValue);
    }

    public void Start() => _flow.Execute(_clock);

    public void Stop() => Transition.Exit(_clock, IncludeMutual: true, IncludeNoMutual: true);

    // Both scalars are written before this fans the frame out to every subscriber.
    private static TransitionEffect PhaseEffect(WorkflowFlowClock clock, TimeSpan duration)
    {
        var effect = new TransitionEffect
        {
            Duration = duration,
            Ease = Eases.Default,
            FPS = 30,
        };
        effect.LateUpdate += clock.LateUpdateHandler;
        return effect;
    }
}
```

⚙ **One shared driver per tree.** The clock is cached in a `ConditionalWeakTable` keyed by the tree; `Subscribe` is reference-counted, so many links on one tree run exactly one timer. A tree with no attached links runs none.

⚙ **`BandHead` and `BandIntensity` are written together, then the subscribers are notified.** The clock fans one frame out only after both scalars are written, so a view never sees half a frame.

⚙ **The clock resolves a link's tree through its slot and node parents.** A link detached from any tree answers `null`; the view skips subscription.

## Per platform

| Platform | Who owns the motion | What the view does |
|---|---|---|
| WPF / Avalonia / WinUI | the tree's `WorkflowFlowClock`, driven by one `Transition<WorkflowFlowClock>` | subscribes when attached and on rebind (`Loaded` / `Unloaded` on WPF and WinUI, `OnAttachedToVisualTree` / `OnDetachedFromVisualTree` on Avalonia), copies `BandHead` / `BandIntensity`, repaints; unsubscribes on detach/rebind |
| WinForms | the tree's `WorkflowFlowClock`, driven by one shared `System.Threading.Timer` (`BeginSampling` / `Sample`) | subscribes on first draw (the visual tree has no `Loaded` event), copies `BandHead` / `BandIntensity`, invalidates the comet's bounds; unsubscribes on detach/rebind |
| Jalium | the surface (`NodeEditorSurface`) — one `Transition<NodeEditorSurface>` | the surface draws every link itself and derives each one's arc-length position and intensity from a single `FlowPhase` |
| Blazor | `flow.js` — one `requestAnimationFrame` loop for every link | the component registers/updates geometry only when it changes; the JS owns per-frame geometry and alpha |

⚙ **The Blazor link has no `Phase` property.** Its per-frame work is in `flow.js` (30fps throttle, `IntersectionObserver` pause for off-screen links). The `Phase` scalar in the Blazor demo belongs to `TemplateSlotView`, where it drives the port ripple. Keep the two separate.

⚙ **The Jalium flow is surface-level.** One transition per surface, not per link; the surface redraws its links from the scalar.

## The shape of the phase

⚙ **Three phases, then `Repeat(int.MaxValue)`:** leave the sender and light up, travel fully lit, arrive and go dark. Both ends are the "no light" state, so the loop seam is invisible.

⚙ **The band comes up from the resting colour over the first 30% of its travel, stays fully lit to 78%, and settles back over the rest.**

⚙ **The line rests dim and the band is the same colour at full strength.** Dim the resting line by alpha (about three fifths) and keep the hue. Pushing the link colour towards white changes one channel of three on a 2px line and is invisible.

⚙ **A virtual link (the rubber band under the pointer) keeps a flat pen.** It is not a settled connection.

## Design rules

⚙ **Animate a scalar the view repaints from, and derive geometry and colour from it in the draw pass.** The scalar is part of the path, so a phase is a handful of writes whose endpoints a reader can check against the constants, and there is no arithmetic in between to get wrong.

⚙ **Give the scalar a change notification that triggers a repaint.** A dependency/styled/bindable property with `AffectsRender`, or a `LateUpdate` that calls `InvalidateVisual` / `StateHasChanged`, is the platform's mechanism.

⚙ **Drive a scalar and derive the drawing from it.** Use an indexed brush path only in a one-off sampler probe, never as the moving light.

⚙ **The flow cycle owns the phase; a link move only re-derives the curve and re-colours the shoulders.** Endpoint changes happen every frame of a zoom or a node drag; the phase keeps its captured endpoints.

⚙ **Subscribe on attach and unsubscribe on detach.** A view rebound to another link unsubscribes from the old clock and subscribes to the new one. The shared clock starts on its first subscriber and stops on its last.

When a graph drops frames, a band does not move, or a recycled link shows the old flow, read [pitfalls/flow.md](../pitfalls/flow.md).

⚙ **The flow is decoration.** The Trimmed demo suites and the MAUI demo leave it out; the full WPF, Avalonia, WinUI, WinForms, Jalium and Blazor demos include it. A minimal editor can omit it entirely.

## Writing your own flow

1. Decide whether the motion is per tree (shared) or per surface. Per tree is the default for a link flow; per surface is right for an immediate-mode canvas that draws every link anyway.
2. Declare the three phases over a scalar on the owner (`BandHead` / `BandIntensity`, or a single `FlowPhase`).
3. Expose the scalar to the link views, or let them subscribe to the owner.
4. Compute geometry and colour from the scalar in the draw pass.
5. Make the loop's start and end states identical.
6. Unsubscribe or stop on detach.
