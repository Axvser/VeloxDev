---
name: veloxdev-tick-loop
description: Give any VeloxDev class a frame loop — mark it with [Tick], call InitializeTick(), start the channel with TickManager.Start, and implement the Awake / Start / Update / LateUpdate / FixedUpdate / FixedBatch / Exit hooks. Use when adding a frame loop or Unity-style update hooks to a plain class.
---

## Responsibility

Put a Unity-style lifecycle on a plain class — `Awake` / `Start` / `Update` / `LateUpdate` / `FixedUpdate` / `FixedBatch` / `Exit` — driven by one pump per named channel (a thread/task or a host render frame driver), with no UI framework and no `DispatcherTimer`.

Your class declares the attribute and calls one generated method; the Roslyn analyzer **`VeloxDev.Core.Generator`** writes the `ITick`, `ITickOrder` and `ITickLifecycle` implementations and the hook forwarders, and you write the hooks as `partial void`.

Package: **`VeloxDev.Core`**, namespace `VeloxDev.TimeLine`. The class is `partial`. Nothing here touches a GUI: the same API works without a UI framework on every platform. The generator ships as `VeloxDev.Core.Generator` and comes with Core through NuGet. A `ProjectReference` to a checkout does not carry analyzers, so a project using `[Tick]` references it explicitly in that case — as a package, or as a `ProjectReference` with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`.

```powershell
dotnet add package VeloxDev.Core
```

⚙ **Set `LangVersion` to C# 12 or later.** The generator package's language guard reports `VELOX_LANGVERSION001` below C# 12. Use the .NET 8+ SDK (Roslyn 4.8) and set `<LangVersion>12</LangVersion>` / `latest`; a `netstandard2.0` project defaults to C# 7.3 and must raise it explicitly.

## The declaration

```csharp
// PhysicsComponent.cs
using VeloxDev.TimeLine;

[Tick("physics", TargetFPS = 60)]
public partial class PhysicsComponent
{
    partial void Awake() { }
    partial void Start() { }
    partial void Update(FrameEventArgs e) { /* integrate */ }
    partial void LateUpdate(FrameEventArgs e) { }
    partial void FixedUpdate(FrameEventArgs e) { /* step */ }
    partial void FixedBatch(FixedBatchEventArgs e) { /* batch mode */ }
    partial void Exit() { }
}
```

```csharp
// Program.cs — top-level statements precede any type declaration in the same file
using VeloxDev.TimeLine;

var physics = new PhysicsComponent();
physics.InitializeTick();   // generated: fixed mode + optional FPS + register
TickManager.Start("physics");
```

⚙ **`[Tick]` configures the behaviour and the generator owns registration.** Constructor/named arguments: `channel` (default `TickManager.DEFAULT_CHANNEL` = `"default"`), `fps` / `TargetFPS`, `Weak`, `Order`, `ThreadMode` (default `TickThreadMode.Owner`), `FixedMode` (default `TickFixedMode.Step`). `Channel` is get-only; the generated class implements `ITick`, `ITickOrder` and `ITickLifecycle` explicitly, and exposes only `InitializeTick()` / `CloseTick()`.

⚙ **`InitializeTick()` must be called on a constructed instance, after its constructor.** It binds the channel fixed mode, applies `TargetFPS` when `fps >= 1`, captures `SynchronizationContext.Current` for `Owner` mode and queues registration. `Awake` runs on the pump when registration settles; a call from the constructor can run `Awake` before construction finishes.

⚙ **The attribute and the call together start the loop.** `InitializeTick()` only queues registration; `TickManager.Start(channel)` starts the pump (or attaches the configured host frame driver). Registration is drained on the pump before its next frame stages, so `Awake` → `Start` always run before the first `Update` / `FixedUpdate`.

⚙ **The channel is the runtime unit.** Several behaviours may share one channel; each channel has one active pump or host frame driver and one time bus. Use `[Tick(channel: "my-channel")]` for an independent loop, and `TickManager.Bus(channel)` to share that channel's clock with an animation.

⚙ **Hooks run on the channel pump, not on the UI thread.** Default `ThreadMode.Owner` captures the registration `SynchronizationContext` and dispatches hooks on that context (falling back to the pump thread when none was captured); `Background` runs off the context. Hooks of one channel run serially in dispatch order. A hook exception is caught and reported through `TickManager.OnBehaviorError`; it does not stop the loop.

⚙ **Fixed steps have two channel-wide modes.** `Step` calls `FixedUpdate` once per step, caps one sampling call at `SetFixedUpdateMaxSteps` (default 8) and retains owed steps until delivered or explicitly skipped; `Batch` calls `FixedBatch(FixedBatchEventArgs)` once per wake with every owed step. `SkipFixedSteps` explicitly drops owed steps; `FixedPendingSteps` / `FixedSkippedSteps` expose the debt.

## Where to read next

| You are about to… | Read |
| --- | --- |
| Write the hooks and understand their order | [references/practices/lifecycle.md](references/practices/lifecycle.md) |
| Name a channel, share a clock, swap in a host frame driver, or query statistics | [references/practices/channels-and-manager.md](references/practices/channels-and-manager.md) |
| Understand fixed-step modes, debt and `FixedBatch` metadata | [references/practices/lifecycle.md](references/practices/lifecycle.md#fixed-step-delivery) |
| Diagnose a hook or lifecycle failure | [references/pitfalls/tick.md](references/pitfalls/tick.md) |

## Pitfalls

| Symptom | Read |
| --- | --- |
| The attribute is applied but no hook runs | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| A hook with a body does not compile | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| `InitializeTick()` does not exist | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| `Awake` runs before the constructor finishes | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| A second class on the channel reports `FixedMode` | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| The loop keeps running but the window stops updating | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| `FixedUpdate` is not called in Batch mode | [references/pitfalls/tick.md](references/pitfalls/tick.md) |
| `OnChannelStopped` fires after a slow stop | [references/pitfalls/tick.md](references/pitfalls/tick.md) |

## Reference

⚙ Source-checkout references: optional, and absent when only `skills/` is present.

⚙ `Examples/Tick/WPF/Demo` — the working sample. The window itself is the tick behaviour (`[Tick(DemoChannel.Name)]` on `MainWindow`, in `MainWindow.Hooks.cs`; `DemoChannel.Name` is `TickManager.DEFAULT_CHANNEL`), registered in `Loaded`. Its hooks integrate a ball through `Update` and `FixedUpdate` so the two delivery paths can be compared on the single pump, and the window half only polls, formats and draws. Close calls `CloseTick()` and then a deliberately **un-awaited** `StopAsync`.

⚙ `Src/Core/VeloxDev.Core/TimeLine/` — `TickAttribute.cs`, `TickManager.cs`, `FrameEventArgs.cs`, `FixedBatchEventArgs.cs`, `TickChannelEventArgs.cs`, `TickBehaviorErrorEventArgs.cs`, `TickChannelStatistics.cs`, `TickFixedMode.cs`, `TickThreadMode.cs`.

⚙ `Src/Core/VeloxDev.Core/Interfaces/Tick/` — `ITick.cs` (`InitializeTick`, `CloseTick`, `Invoke*`), `ITickOrder.cs` (`Order`), `ITickLifecycle.cs` (`InvokeExit`), `ITickFrameDriver.cs` (`Attach` / `Detach`).

⚙ `Src/Generators/VeloxDev.Core.Generator/Writers/TickWriter.cs` — the emitted shape and the file name `{Class}_{NamespaceSegment}_Tick.g.cs` (namespace dots become underscores, the global namespace becomes `Global`).

⚙ The one consumer inside the library is `TreeHelper<T>` (`[Tick(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]`), which runs the workflow canvas's virtualization on its own channel. It starts `nameof(TreeHelper)` if that channel is not already running, registers only when virtualization is enabled, and calls `CloseTick()` on uninstall.
