# Channels and the manager

## Channels

A **channel** is the loop itself, named by a string. The attribute's `channel` defaults to `TickManager.DEFAULT_CHANNEL` (`"default"`), and `fps` to `-1`; any `fps < 1` emits no `SetTargetFPS` call and leaves the channel's existing rate alone (a new channel is at 60). An `fps >= 1` makes the generated `InitializeTick()` call `TickManager.SetTargetFPS(fps, channel)` before registering.

⚙ **`fps` is a channel-wide target, not a per-behaviour rate.** Classes sharing a channel that declare different values overwrite each other in registration order.

⚙ Several classes may share one channel, and the channel is paused, re-timed, restarted or stopped as a unit. A class that wants a loop of its own gets a channel of its own — name the channel after the class, e.g. `[Tick(channel: "my-channel")]`.

⚙ **A channel's clock is the one to share when several things must move together.** `TickManager.Bus(channel)` returns the channel's `VeloxDev.Timing.ITimeSourceControl`, or `null` if the channel was never created. Pass it to a transition snapshot's `Execute(target, timeline)` overload and the animation runs on the loop's clock, so one `Pause` stops the frames and the animation together. The bus exposes `IsAdvancing`, `IsPaused`, `Rate`, `Position`, `Ticks`, `TicksPerSecond`, `Epoch`, `Pause()`, `Resume()`, `SetRate(double)`, `Seek(TimeSpan)` and `Wake()` (`Seek` rebases and bumps `Epoch`; `Wake` nudges a parked consumer once).

⚙ **`ExecuteOnMainThread(action, channel)` runs on the channel's pump thread at the start of its next iteration**, not on a UI thread. A GUI host still marshals to the dispatcher itself.

## The manager surface

`TickManager` (static) is the whole public face. Every member takes an optional trailing `channel` defaulting to `DEFAULT_CHANNEL`; `ChannelNames` and `UseAsyncLoop` take none.

| Group | Members |
| --- | --- |
| Run | `Start`, `StopAsync`, `TryStopAsync`, `RestartAsync`, `Pause`, `Resume`, `TogglePause` |
| Membership | generated `InitializeTick` / `CloseTick`; generated-only `RegisterGeneratedBehaviour`, `RegisterGeneratedBehaviourWeak`, `UnregisterGeneratedBehaviour` (`[Experimental("VELOXTICK001")]`); `RemoveChannel` |
| Rate and clock | `SetTargetFPS`, `SetFixedUpdateInterval`, `SetFixedUpdateMaxSteps`, `SetFixedUpdateMode`, `SkipFixedSteps`, `SetFrameBudget`, `SetTimeScale`, `SetUseAsyncLoop`, `ClearUseAsyncLoopOverride`, `UseAsyncLoop` (global property) |
| Host frames | `SetFrameDriver`, `GetFrameDriver` |
| Queries | `IsRunning`, `IsPaused`, `CurrentFPS`, `TargetFPS`, `TotalTime`, `TotalTimeMs`, `TotalFrames`, `ActiveBehaviorCount`, `TimeScale`, `SystemStatus`, `IsUpdateThreadAlive`, `IsFixedUpdateThreadAlive`, `ChannelNames`, `Bus`, `GetStatistics` |
| Marshalling and events | `ExecuteOnMainThread`, `OnChannelStarted` / `OnChannelPaused` / `OnChannelResumed` / `OnChannelStopped`, `OnBehaviorError` |

⚙ **The manager's public registration surface is generated-only.** Hand-written registration is done by generating `ITick.InitializeTick` / `CloseTick` through `[Tick]`; `TickManager.RegisterBehaviour*` and `UnregisterBehaviour` are internal and the generated entries carry `[Experimental("VELOXTICK001")]` so hand-written direct calls fail compilation. `TickManager` queries (`Bus`, `GetStatistics`, `TryStopAsync`, `StopAsync`) never create a missing channel; commands such as `Start`, `Pause`, `Resume`, `RestartAsync`, `SetTargetFPS` and `SetFixedUpdateMode` create it.

⚙ **Lifecycle events.** `OnChannelStarted`, `OnChannelPaused`, `OnChannelResumed` and `OnChannelStopped` are static and process-wide, carry `TickChannelEventArgs` with `ChannelName`, and fire only on a real transition — a redundant `Start`, or `StopAsync` on a non-running channel, raises nothing. The sender is the private channel object, not `TickManager`. A hook's unhandled exception is reported through `OnBehaviorError`, whose `TickBehaviorErrorEventArgs` carries `ChannelName`, `Stage` and `Exception`; `Stage` is `Awake`, `Start`, `Update`, `LateUpdate`, `FixedUpdate`, `FixedBatch`, `Exit`, `FixedMode`, `MainThread`, `ThreadMode`, `FrameDriver`, `OwnerPost` or `Pump`.

## Stop, restart, removal and pause

⚙ **`StopAsync` is `TryStopAsync` without the boolean result.** `TryStopAsync` returns `true` when the channel is absent, not running, or its pump exits within the 1000 ms shutdown budget; `false` when the pump is still running after the budget. In either case the channel is marked stopped, counters and queues are reset, and the configured host frame driver is detached; registered behaviours and configuration (rate target, fixed mode, frame budget) survive. A later `Start` reuses the channel and its behaviours and reattaches the configured driver.

⚙ **Stopping never calls `Exit`.** Pause, stop and restart leave registered behaviours in place. `RemoveChannel(channel)` only succeeds when the channel exists and is stopped; it removes it from the registry, discards unsettled queue work, and synchronously runs `Exit` for every registered behaviour (exceptions are reported through `OnBehaviorError` with `Stage = "Exit"`). A later `Start` creates a fresh channel with default configuration and no behaviours.

⚙ **Pause parks the bus; a zero time scale is not a pause.** `SetTimeScale(0)` freezes the clock while `IsPaused` remains `false`; call `SetTimeScale` with a non-zero value to resume. `Resume()` lifts a pause but does not lift a zero rate.

## Timing and fixed steps

⚙ **`SetTimeScale(float)` is the channel's playback rate, applied verbatim.** It scales `DeltaTime` and `TotalTime` together; negative values throw `ArgumentOutOfRangeException`, and `0` parks the clock.

⚙ **`SetTargetFPS(int)` and `SetFixedUpdateInterval(int)` accept `1..1000` and silently ignore values outside it.** The fixed interval defaults to `16 ms`; the update frame rate defaults to `60`.

⚙ **`SetFixedUpdateMode(mode)` binds the channel-wide mode on the first call** (`TickFixedMode.Step` default, `Batch` for full-drain batches; unknown enum values normalize to `Step`). A later different value reports `OnBehaviorError` with `Stage = "FixedMode"` and keeps the bound mode. Generated `[Tick]` classes call it before registration, so two behaviours declaring different `FixedMode` values on one channel conflict at the second registration.

⚙ **`SetFixedUpdateMaxSteps(n)` caps one Step-mode sampling call (default 8; values below 1 are ignored).** Owed steps beyond the cap are retained, never dropped; while debt remains the pump yields with a cooperative `1 ms` catch-up wait. `SkipFixedSteps(n)` explicitly drops still-owed steps; it ignores non-positive values, never creates a missing channel and is a no-op in Batch mode once a wake has drained the debt.

⚙ **`SetFrameBudget(TimeSpan)` counts long Update frames.** Zero or negative disables counting. A produced Update frame whose wall-clock interval since the previous produced Update exceeds the budget increments `TickChannelStatistics.LongFrameCount`; the configured budget survives stop/restart until changed or the channel is removed.

⚙ **`GetStatistics(channel)` returns an immutable `TickChannelStatistics` snapshot** with `CurrentFPS`, `TargetFPS`, `TotalFrames`, rolling-window frame interval mean/P50/P95/P99/max (`IntervalWindowSize = 256`), `FixedPendingSteps`, `FixedSkippedSteps`, `LongFrameCount` and `FrameBudgetMilliseconds`. It returns `null` for an absent channel and computes percentiles on the calling thread.

⚙ **`UseAsyncLoop` picks threads or tasks for the built-in timer pump only.** On .NET 5+ it defaults to `true` on browser/iOS and `false` elsewhere; on older targets it defaults to `true`. `TickManager.UseAsyncLoop` sets the global fallback; `SetUseAsyncLoop(value, channel)` / `ClearUseAsyncLoopOverride(channel)` set or clear a per-channel override and throw `InvalidOperationException` while the channel is running. A host frame driver replaces the timer pump; `UseAsyncLoop` does not affect a driver.

## Host frame drivers

⚙ **One active frame driver per channel.** `TickManager.SetFrameDriver(driver, channel)` attaches or replaces the host driver; passing `null` detaches it and restores the built-in timer pump when the channel is running. A host driver runs frames from the host's render/vsync callback through `ITickFrameDriver.Attach(Action)` / `Detach()`. While attached, the timer pump does not wake, so the two never drive the channel together.

⚙ **Driver changes are hot-pluggable.** The change applies to a running channel without stopping it and preserves the time bus, fixed-step accumulator, update deadline, behaviours and statistics. The old driver is invalidated before detach, so callbacks it delivers after detach are ignored; overlapping or reentrant callback invocations are dropped. On a stopped channel the configured driver is stored and attached by the next `Start`; stopping detaches it and a later start reattaches the same instance. `GetFrameDriver(channel)` returns the configured driver (or `null` for no channel / built-in timer) without creating a channel.

⚙ **Hooks run on the channel's pump/callback thread or owner context; they never spawn a second Update/FixedUpdate pump.** Update, LateUpdate and the fixed stage run serially in one iteration; a hook exception is isolated and reported through `OnBehaviorError` without stopping the channel.
