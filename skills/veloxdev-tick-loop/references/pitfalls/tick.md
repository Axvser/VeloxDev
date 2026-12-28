# Pitfalls — tick loops

The correct rules are in [lifecycle.md](../practices/lifecycle.md) and [channels-and-manager.md](../practices/channels-and-manager.md).

## The attribute is applied but no hook runs

**Symptom:** `[Tick]` is on the class; nothing ticks.

**Cause:** `InitializeTick()` was not called, the channel was not started, or a same-named attribute from another namespace was used.

**Fix:** call `InitializeTick()` on a constructed instance and `TickManager.Start(channel)`. Use `VeloxDev.TimeLine.TickAttribute`; the generator matches the full name.

## A hook with a body does not compile

**Symptom:** `CS0759` (no defining declaration) or `CS0111` (duplicate member).

**Cause:** the hook name or signature does not match the generated `partial void`, or the method is not `partial`.

**Fix:** match the signatures exactly — `Awake()` / `Start()` / `Exit()` take nothing; `Update` / `LateUpdate` / `FixedUpdate` take `FrameEventArgs`; `FixedBatch` takes `FixedBatchEventArgs`. Write them as `partial void`.

## `InitializeTick()` does not exist

**Symptom:** `CS0103`, or a `CS1061` on a generated member.

**Cause:** the analyzer is missing, or the class is not declared `partial` (the generator skips it silently, with no diagnostic). A `ProjectReference` does not carry analyzers. Without the generator the class never declares `ITick`; every implemented hook then reports `CS0759` and the missing generated members report `CS0103` / `CS1061` — not `CS0535`.

**Fix:** add `partial` to the class, and reference `VeloxDev.Core.Generator` as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`. To inspect the emitted source, build with `-p:EmitCompilerGeneratedFiles=true`; it lands under `obj/<Configuration>/<tfm>/generated/VeloxDev.Core.Generator/VeloxDev.Generators.Tick/`.

## `Awake` runs before the constructor finishes

**Symptom:** a field is null in `Awake`, or state is half-initialized.

**Cause:** `InitializeTick()` was called from the constructor while the channel is running. Registration is queued and the pump can settle `Awake` while construction is still in progress (a behaviour removed before its first frame still runs `Awake` and `Exit`, not `Start`).

**Fix:** call `InitializeTick()` after construction, from `Loaded` / `OnStart` / host initialization.

## A second class on the channel reports `FixedMode`

**Symptom:** `OnBehaviorError` fires with `Stage = "FixedMode"`; the new behaviour runs the channel's old fixed mode.

**Cause:** `FixedMode` is channel-wide and bound by the first call to `TickManager.SetFixedUpdateMode`. Every generated `InitializeTick()` calls it with the class attribute's value. A second class declaring a different `FixedMode` on the same channel is rejected and keeps the first binding.

**Fix:** give all behaviours on one channel the same `FixedMode`, or put the other behaviour on its own channel. Only `Step` or `Batch` is valid; unknown enum values normalize to `Step`.

## `FixedUpdate` is not called in Batch mode

**Symptom:** `FixedUpdate` never runs; only `FixedBatch` receives frames.

**Cause:** the channel is bound to `TickFixedMode.Batch`; the two fixed hooks are mutually exclusive per channel. Generated classes always declare both hooks, but the pump calls only `FixedUpdate` in `Step` mode and only `FixedBatch` in `Batch` mode.

**Fix:** switch the channel to `TickFixedMode.Step` before it binds, or implement the owed-step handling in `FixedBatch`. `FixedBatchEventArgs` gives `FirstStepIndex`, `Steps`, `FixedStepIndex`, `FixedStep`, `DeltaTime`, `TotalTime`, `FixedPendingSteps` and the remaining fixed metadata.

## Fixed-step debt keeps growing instead of being dropped

**Symptom:** `FixedPendingSteps` stays high or `FixedUpdate` runs a long catch-up after a stall.

**Cause:** the sampler retains every owed step. `SetFixedUpdateMaxSteps` only caps one sampling call (default 8) in Step mode; it does not forgive debt. While debt remains, the pump yields for its cooperative catch-up wait.

**Fix:** catch up deliberately, or call `TickManager.SkipFixedSteps(n)` (safe from any thread, including inside a fixed hook). Use `FixedMode = TickFixedMode.Batch` when the consumer wants every owed step delivered in a single callback.

## The loop keeps running but the window stops updating

**Symptom:** hooks continue; the UI freezes on the last frame; nothing is logged.

**Cause:** a hook touched the UI or used a dispatcher from the wrong thread. The default `ThreadMode.Owner` captures `SynchronizationContext.Current` at `InitializeTick()` and runs hooks on that context; if no context was captured it falls back to the pump thread. `Background` always runs off the owner context. An exception is isolated and reported through `OnBehaviorError` (and `Debug`).

**Fix:** subscribe to `TickManager.OnBehaviorError`; publish values from hooks and let the view poll or repaint on its own dispatcher. Keep `Owner` for host-bound state, use `Background` only for work that does not touch the host, and do not block inside a hook while waiting for the owner context.

## `OnChannelStopped` fires after a slow stop

**Symptom:** the host believes every hook has returned; a late hook touches disposed state.

**Cause:** `StopAsync` / `TryStopAsync` waits up to 1000 ms for the pump to exit, then raises `OnChannelStopped` even when the wait timed out (`TryStopAsync` returns `false`). A hook that is still running keeps using its behaviour/pump state; the channel is marked stopped and its counters/queues are reset, but the pump callback may still be unwinding.

**Fix:** treat `OnChannelStopped` as "the stop wait ended". Check the `TryStopAsync` result, make hooks observe cancellation, and avoid touching disposed state after a stop. Stopping does not call `Exit`; use `RemoveChannel` on a stopped channel when teardown hooks are required.

## `CloseTick(); InitializeTick();` does not leave the behaviour idle

**Symptom:** after a paired `CloseTick()` / `InitializeTick()`, `Awake`/`Start` run again and updates continue.

**Cause:** both calls are queued FIFO. If removal is already settled, the new registration is a fresh registration and runs `Awake` and `Start` again. If they are called while a frame is running, settlement runs `Exit` and then `Awake`; the instance ends registered.

**Fix:** use `TickManager.RestartAsync` or stop/start to keep the same registration without lifecycle hooks; use `CloseTick()` alone when the behaviour should stay unregistered. To re-register a behaviour with a different `ThreadMode`, `Weak` or start hooks, let the removal settle first.

## A hook's work does not change the cadence

**Symptom:** `Update` runs more often after a host driver fires faster than `TargetFPS`, or a pause leaves `IsPaused` false.

**Cause:** a channel enforces its own target frame rate, fixed-step catch-up and bus pause rules regardless of how fast a host frame driver calls `Attach`'s callback. `SetTimeScale(0)` freezes the clock without setting `IsPaused`; `Resume()` does not lift a zero rate.

**Fix:** set `TargetFPS` / `SetFixedUpdateInterval` as needed, keep the host driver calling once per rendered frame, and restore a non-zero `SetTimeScale` after a zero-rate freeze.
