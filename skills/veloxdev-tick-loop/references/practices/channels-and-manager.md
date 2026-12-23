# Channels and the manager

## Channels

A **channel** is the loop itself, named by a string. The attribute's `channel` defaults to `TickManager.DEFAULT_CHANNEL` (`"default"`), and `fps` to `-1`; any `fps < 1` emits no `SetTargetFPS` call and leaves the channel's existing rate alone (a new channel is at 60). An `fps >= 1` makes the generated `InitializeTickable()` call `TickManager.SetTargetFPS(fps, channel)` before registering.

⚙ **`fps` is a channel-wide target, not a per-behaviour rate.** Classes sharing a channel that declare different values overwrite each other in registration order.

⚙ Several classes may share one channel, and the channel is paused, re-timed, restarted or stopped as a unit. A class that wants a loop of its own gets a channel of its own — name the channel after the class, e.g. `[Tickable(channel: "my-channel")]`.

⚙ **A channel's clock is the one to share when several things must move together.** `TickManager.Bus(channel)` returns the channel's `VeloxDev.Timing.ITimeSourceControl`, or `null` if the channel was never created. Pass it to a transition snapshot's `Execute(target, timeline)` overload and the animation runs on the loop's clock, so one `Pause` stops the frames and the animation together. The bus exposes `IsAdvancing`, `IsPaused`, `Rate`, `Position`, `Ticks`, `TicksPerSecond`, `Epoch`, `Pause()`, `Resume()`, `SetRate(double)`, `Seek(TimeSpan)` and `Wake()` (`Seek` rebases and bumps `Epoch`; `Wake` nudges a parked consumer once).

⚙ `TickManager.ExecuteOnMainThread(action, channel)` runs the delegate on the **update pump's** thread at the start of its next iteration (up to 64 queued actions per iteration) — not on a UI thread. A GUI host still marshals to the dispatcher itself.

## The manager surface

`TickManager` (static) is the whole public face. Every member takes an optional trailing `channel` defaulting to `DEFAULT_CHANNEL`; `ChannelNames` and `UseAsyncLoop` take none.

| Group | Members |
|---|---|
| Run | `Start`, `StopAsync`, `RestartAsync`, `Pause`, `Resume`, `TogglePause` |
| Membership | `RegisterBehaviour`, `RegisterBehaviourWeak`, `UnregisterBehaviour` |
| Rate and clock | `SetTargetFPS`, `SetFixedUpdateInterval`, `SetTimeScale`, `SetUseAsyncLoop`, `ClearUseAsyncLoopOverride`, `UseAsyncLoop` (global property) |
| Queries | `IsRunning`, `IsPaused`, `CurrentFPS`, `TargetFPS`, `TotalTime`, `TotalTimeMs`, `TotalFrames`, `ActiveBehaviorCount`, `TimeScale`, `SystemStatus`, `IsUpdateThreadAlive`, `IsFixedUpdateThreadAlive`, `ChannelNames`, `Bus` |
| Marshalling and events | `ExecuteOnMainThread`, `OnChannelStarted` / `OnChannelPaused` / `OnChannelResumed` / `OnChannelStopped`, `OnBehaviorError` |

The four lifecycle events are static and process-wide, carry `TickChannelEventArgs` with a single `ChannelName`, and fire only on a real transition — a redundant `Start`, or `StopAsync` on a non-running channel, raises nothing. Filter by `ChannelName`; the sender is the private channel object, not `TickManager`. A hook's unhandled exception is reported through the separate static `OnBehaviorError` event, whose `TickBehaviorErrorEventArgs` carries `ChannelName`, `Stage` and `Exception`; `Stage` is `Awake`, `Start`, `Update`, `LateUpdate`, `FixedUpdate` or `MainThread`.

## Timing

⚙ **`SetTimeScale(float)` is the channel's playback rate, applied verbatim.** It moves `DeltaTime` and `TotalTime` together, a negative value throws `ArgumentOutOfRangeException`, and `0f` parks the clock. A `0` rate is not a pause: set a non-zero rate to start the channel again.

⚙ **`SetTargetFPS(int)` and `SetFixedUpdateInterval(int)` accept `1..1000`** and silently ignore anything outside it.

⚙ **`UseAsyncLoop` picks threads or tasks.** On .NET 5+ it defaults to `OperatingSystem.IsBrowser() || OperatingSystem.IsIOS()`, otherwise `true`. `TickManager.UseAsyncLoop = false` sets the fallback for channels without an override; `SetUseAsyncLoop(value, channel)` sets a per-channel override and `ClearUseAsyncLoopOverride(channel)` clears it. Both per-channel methods throw `InvalidOperationException` while the channel is running and take effect at the next `Start`.

⚙ **`Start` is idempotent.** `CurrentFPS` is measured off the wall clock and republished about once per second. A paused channel parks its pumps, but both liveness queries still return `true`.

⚙ **`StopAsync` drains the add, weak-add, remove, config and main-thread queues and resets statistics, but leaves applied behaviours alone:** a behaviour whose registration was already drained ticks again after the next `Start`; a registration or unregistration still queued at the stop is discarded. In the default thread mode it joins the update and fixed-update pumps serially at 1000 ms each — up to about 2 s; the async mode races `Task.WhenAll` against a single `Task.Delay(1000)`. It clears queues and statistics regardless, so `OnChannelStopped` means it stopped waiting — not that every hook has returned.

## What a hook can do

⚙ **A hook's exception does not stop the loop.** Subscribe to `OnBehaviorError` to observe it; the event carries the channel, the stage and the exception.

⚙ **A hook runs on a channel pump — a thread or an async task, depending on `UseAsyncLoop` — not on the UI thread.** `Update` / `LateUpdate` run on one pump and `FixedUpdate` on another, so synchronise any field both pumps touch. Publish a value from the hook and let the view poll it for display.
