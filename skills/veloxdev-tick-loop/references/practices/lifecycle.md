# The lifecycle and the hooks

## `[Tick]`

```csharp
[Tick("physics", TargetFPS = 60, Order = 5, ThreadMode = TickThreadMode.Owner, FixedMode = TickFixedMode.Step)]
public partial class PhysicsComponent { … }
```

⚙ **`[Tick]` is the real attribute.** The generator matches the full name `VeloxDev.TimeLine.TickAttribute`; an attribute of your own with the same short name is ignored without a word. It applies to classes only, is not inherited, and allows one instance per class.

⚙ **Attribute members.** `Channel` is constructor-only and get-only (`channel:` or positional); a named `Channel = ...` is `CS0617`. `TargetFPS` comes from the constructor `fps` argument or the named `TargetFPS`; a named value wins. `Weak` (default `false`), `Order` (default `0`), `ThreadMode` (default `TickThreadMode.Owner`) and `FixedMode` (default `TickFixedMode.Step`) are named properties. The generator reads the attribute once at compile time; `TickManager` never reflects it.

⚙ **The class is `partial`, and each hook matches the generated declaration exactly.** The generator emits the defining `partial void` declarations and explicit `ITick` / `ITickOrder` / `ITickLifecycle` members; write hooks as `partial void` with the exact name and parameters.

## The hooks

| Hook | When it runs |
| --- | --- |
| `Awake()` | Once per applied registration, during registration settlement in the pump's operation drain. |
| `Start()` | Once per applied registration, in a batch in dispatch order before the behaviour's first frame stages. A behaviour removed before its first frame does not run `Start`. |
| `Update(FrameEventArgs e)` | Once per produced update frame, before `LateUpdate`. |
| `LateUpdate(FrameEventArgs e)` | Once per produced update frame, after every behaviour's `Update`; shares that frame's arguments and `Handled` flag. |
| `FixedUpdate(FrameEventArgs e)` | In `TickFixedMode.Step` only: once per delivered fixed step. |
| `FixedBatch(FixedBatchEventArgs e)` | In `TickFixedMode.Batch` only: once per pump wake with every fixed step owed by that wake. |
| `Exit()` | Once during removal settlement, before the behaviour leaves dispatch (optional `ITickLifecycle` hook). |

⚙ **One pump drives all stages in order.** A wake settles queued operations, runs pending `Start`s, then the fixed stage, then `Update` + `LateUpdate` if an update frame is due. Update and fixed hooks never overlap; `DeltaTime` is measured and uncompensated for update frames.

⚙ **`e.Handled = true` stops the rest of the current stage.** In `Update` it skips the remaining `Update` behaviours and the whole `LateUpdate` sweep for that frame (the flag is not reset between the two); in a fixed step it stops the remaining behaviours for that step; in a batch it stops the remaining behaviours for that batch only. The behaviour that set it is not skipped.

⚙ **Argument objects are pooled and reused; never retain `e` beyond the hook call.**

⚙ **Dispatch order is `Order` ascending, then registration sequence.** `[Tick(Order = N)]` emits `ITickOrder.Order`; a hand-written `ITick` that does not implement `ITickOrder` runs at order 0. The same order applies to update, late-update and fixed stages.

⚙ **Thread mode.** Default `Owner` captures `SynchronizationContext.Current` when `InitializeTick()` runs and dispatches hooks on that context; if no context was captured it runs on the pump thread without an error. `Background` always runs off the owner context. A channel with mixed `Owner`/`Background` behaviours still preserves dispatch order and runs each hook serially; a later conflicting owner context is reported through `OnBehaviorError` (`Stage = "ThreadMode"`) and falls back to the background path.

## Fixed-step delivery

⚙ **The mode is channel-wide and bound on first use.** `TickFixedMode.Step` (default) calls `FixedUpdate` once per owed step. `TickFixedMode.Batch` calls `FixedBatch(FixedBatchEventArgs)` once per wake with all owed steps. `TickManager.SetFixedUpdateMode` binds the first value; a later different value reports `OnBehaviorError` with `Stage = "FixedMode"` and keeps the bound mode. Generated `InitializeTick()` always calls it before registering, and generated classes always implement both hooks, so switching mode does not move hook code between methods.

⚙ **Fixed interval defaults to 16 ms.** `SetFixedUpdateInterval(ms)` and `SetTargetFPS(fps)` accept `1..1000` and ignore values outside that range. Fixed-step delivery is independent of the update frame rate; with time scale 1, `FixedUpdate` / `FixedBatch` advance about `(1000/h)·N` steps over `N` seconds for step `h`.

⚙ **Step mode caps one sampling call, not the debt.** `SetFixedUpdateMaxSteps` (default `8`, values below 1 ignored) limits how many steps one `Advance` delivers. Steps beyond the bound stay owed; they are never silently forgiven. While debt remains, the pump arms a cooperative catch-up yield (`1 ms`) between wakes so update frames and the owner context still run. Call `TickManager.SkipFixedSteps(n)` to drop owed steps explicitly; the skipped count is reported as `FixedSkippedSteps`.

⚙ **Batch mode drains all owed steps in one wake.** `FixedBatchEventArgs` carries `FirstStepIndex` (1-based), `Steps`, `FixedStepIndex` (the last step), `FixedStep`, `DeltaTime` (batch span = `Steps × FixedStep`), `TotalTime`, `FixedEarnedSteps`, `FixedPendingSteps` (`0` because the wake delivered all owed steps), `FixedAccumulatorFraction`, `FixedEpoch` and `FixedSkippedSteps`. `SetFixedUpdateMaxSteps` is ignored in Batch mode.

⚙ **Interpolation metadata.** `FrameEventArgs.FixedInterpolationAlpha` is `0` on a fixed step and while fixed steps are owed; otherwise it is the fixed accumulator fraction in `[0,1)` for update frames and equals `FixedAccumulatorFraction` on a batch frame. `FixedUpdate` / `FixedBatch` carry the same fixed-step metadata fields on `FrameEventArgs`.

⚙ **`SkipFixedSteps` on an existing channel only.** It never creates a missing channel, ignores non-positive values, and is safe to call from any thread including inside a fixed hook. In Step mode it applies to remaining debt between steps; in Batch mode a wake normally has nothing left to skip.

## Registration and removal

⚙ **`InitializeTick()` registers; `CloseTick()` unregisters.** Both are generated and enqueue FIFO operations settled by the pump before its next frame sample. Duplicate registration of the same instance is idempotent: no second `Awake`/`Start` and no duplicate dispatch. A generated `[Tick(Weak = true)]` class uses the weak registration entry; the channel keeps only a weak reference and dead entries are swept on the next wrapper rebuild without calling `Exit`.

⚙ **Removal runs `Exit` once.** Unregister settlement runs `Exit` and then removes the behaviour. Re-registering after removal settlement runs `Awake`/`Start` again; an unregister followed by a register while removal is still pending settles in FIFO order (`Exit`, then `Awake`) and ends registered with a fresh `Start`.

⚙ **Stopping is not removal.** `StopAsync` / `TryStopAsync` / `RestartAsync` / `Pause` do not call `Exit`; registered behaviours survive and resume when the channel starts again. `RemoveChannel` only succeeds on a stopped channel and synchronously runs `Exit` for registered behaviours before releasing them. See [channels and the manager](channels-and-manager.md) for stop, restart and removal semantics.
