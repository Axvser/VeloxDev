# TransitionSystem — MAUI

> 代码：`Src/Adapters/VeloxDev.MAUI/TransitionSystem/`（采样器在 `Samplers/`）。
> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。

---

## 一、这家必须实现什么，为什么是这些

| 成员 | 这家的形态 | 为什么 |
|---|---|---|
| `TPriorityCore` | `NonPriority`（`TransitionScheduler.cs`、`TransitionEffect.cs`、`Interpolator.cs`、`Transition.cs`） | MAUI 没有可传的 dispatcher 优先级 |
| `UIThreadInspector` | `TransitionHostBase<NonPriority>`；覆写 `IsAlive`、`ThreadFor`、`IsCurrentThread`、`PostCore`（`UIThreadInspector.cs`） | 线程与存活见 §二.1、§二.3 |
| `TransitionInterpreter` | 覆写 `CreateFramePacer` 建私有 `DispatcherFramePacer : DispatchedFramePacer`（`TransitionInterpreter.cs`） | 把续体投回 `IDispatcher` |
| `Interpolator` | 静态构造注册采样器 + `CreateScheduler` 判 `ITransitionEffect<NonPriority>` 后 `FindOrCreate`（`Interpolator.cs`） | 契约要求 |
| `TransitionEffect` / `State` / `TransitionScheduler` | 空壳（`TransitionEffect.cs`、`State.cs`、`TransitionScheduler.cs`） | `NonPriority` 无优先级要填；`Transition<T>` 的第七型参关联 |

采样面（`Interpolator.cs` 的静态构造）：`Brush`、`Thickness`、`Point`、`PointF`、`CornerRadius`、`Transform`、`Color`、`Size`、`SizeF`、`Rect`、`RectF`、`Shadow`。MAUI 同时自带单精度几何类型（`Microsoft.Maui.Graphics.PointF/SizeF/RectF`）与 `Microsoft.Maui.Controls.Shadow`，所以别家各一份的采样器在这里成对注册；`PointFSampler` / `SizeFSampler` / `RectFSampler` / `ShadowSampler` 只有 MAUI 有。注册表的键是 `Type` 本身（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `Interpolators` 是 `ConcurrentDictionary<Type, ISampler>`），同名而不同程序集的类型是两个键；校验身份按**注册键类型**核对，不要按类名。

---

## 二、平台硬限制与由此产生的做法

### 2.1 存活只能从「窗口还在不在」推

`UIThreadInspector.cs` 的 `IsAlive` 读 `Microsoft.Maui.Controls.Application.Current?.Windows?.Count > 0`，并用 `AliveCacheMilliseconds = 16` 的每帧 memo 缓存结果：`_aliveCheckedAt` 初值是 `-AliveCacheMilliseconds`（不能用 `long.MinValue`，否则 `now - _aliveCheckedAt` 溢出成负数，首次读取走缓存分支返回 `false` 且永不刷新）。基类 `TransitionHostBase.IsAlive` 默认读 `Lifetime.IsAlive`（`ApplicationState` 初值 `true`，只有宿主主动 `SetAlive(false)` 才变）—— 不覆写就没有「应用已退出」信号，MAUI 只能从窗口数推。

### 2.2 帧源用 `DispatchedFramePacer`

`TransitionInterpreter.cs` 的 `DispatcherFramePacer : DispatchedFramePacer` 只实现 `TryPost`：`dispatcher.Dispatch(action)`，返回值即是否被接受。等待在 Core 的共享 `DispatchedFramePacer` 上；队列拒绝时基类就地放行续体。Transition 侧不使用 `IDispatcherTimer`（`WorkflowSystem` 的 `ViewScheduler`/`WorkflowSlotLayoutBehavior` 仍在用它，并自带 `Tick` 的 try）。

`CreateFramePacer` 先 `affinity.ThreadFor(target).TryGet<IDispatcher>`，拿到才建 pacer；`TryPost` 用同一个 dispatcher。`ThreadFor` 的 `DispatcherFor` 先取 `target as BindableObject` 的 `Dispatcher`，拿不到才退到 `ApplicationDispatcher`；两处抛出（实体未挂 handler / 应用 dispatcher 未建立）都被吞成 `null`（`DispatcherFor` 与 `ApplicationDispatcher` 的 `catch`）。于是 `ThreadFor` 可以返回一个不含 `IDispatcher` 的 `ThreadRef`：`CreateFramePacer` 返回 `null`，回落 `ArmNextFrame` 默认实现（循环在第一帧后漂到线程池），`PostCore` 返回 `false`。

### 2.3 线程判定与入队

`IsCurrentThread` 是 `thread.TryGet<IDispatcher>(out var dispatcher) && !dispatcher.IsDispatchRequired`（`UIThreadInspector.cs`）；`PostCore` 拿不到 `IDispatcher` 返回 `false`，否则 `return dispatcher.Dispatch(action)` —— `IDispatcher.Dispatch` 的返回值本身就是「有没有被接受」。

### 2.4 TFM 与移动端帧源

`VeloxDev.MAUI.csproj` 的 `TargetFrameworks = net10.0;net10.0-windows10.0.19041.0`：没有 Android/iOS TFM，也没有接 `Choreographer` / `CADisplayLink` 原生帧源。移动端若走 `Timing` 的 `PreciseTimerScheduler`，Unix 路径用 `Monitor.Wait` + `PreciseSleep`（libc `nanosleep` 失败时回退高分辨率可等待定时器或整毫秒 `Thread.Sleep`），不调用 kernel32。TransitionSystem 下没有 `#if WINDOWS`，仅有的条件编译是 `Transition.cs` 的 `#if !NETSTANDARD2_0`（与两个 TFM 无关），两个 TFM 跑同一份实现。

---

## 三、与其它家的刻意背离

1. **`IsAlive` 用窗口数（带 16ms 缓存）**：Razor 用自报的 `_isAppRunning`（`Src/Adapters/VeloxDev.Razor/TransitionSystem/UIThreadInspector.cs` 的 `IsAlive`）、WinForms 用自报的 `_isAppAlive`（`Src/Adapters/VeloxDev.WinForms/TransitionSystem/UIThreadInspector.cs` 的 `IsAlive`）；WinUI 用 `Lifetime.SetAlive(accepted)` 反写；WPF/Avalonia/Jalium 不报、基类恒活。这里的做法和其他家不一样，因为 MAUI 的 `Application` 是跨平台抽象，能观测到的生命周期信号只有 `Windows` 集合。

2. **多出单精度几何采样器与 `Shadow` 采样器**（§一）。这里的做法和其他家不一样，因为只有 MAUI 同时暴露单精度几何类型与 `Microsoft.Maui.Controls.Shadow`；WPF 的对应物是 `DropShadowEffectSampler`。

3. **引用型 `Shadow` 用 scratch 复用，但 brush 是「中点硬切」**：`Samplers/ShadowSampler.cs` 每帧改写复用的 `Shadow`（`working`）的 `Offset`/`Radius`/`Opacity`，`Radius` 走 `BoundedProgress(t, 0f, double.PositiveInfinity)`、`Opacity` 夹到 `[0,1]`，而 **`Brush` 在 `t >= 0.5` 时整体切换**（`ws.Brush = t >= 0.5 ? brush2 : brush1; // Simple transition handling.`）。这和 `BrushSampler` 的「梯度细节丢失、退到代表色」同一类让步：引用型且带内部结构的属性只保证容器级平滑。

---

## 四、坑（带依据）

### 1. `RectFSampler` 的键与实现必须是同一个 `RectF` 类型

- **注册键**：`Interpolator.cs` 静态构造的 `RegisterInterpolator(typeof(RectF), new RectFSampler());`；该文件只有 `using Microsoft.Maui.Controls.Shapes;` 与 `using VeloxDev.Adapters.NativeSamplers;`（没有 `using System.Drawing`），而 `System.Drawing` 没有 `RectF`（它叫 `RectangleF`），所以这个键只能是 `Microsoft.Maui.Graphics.RectF`。
- **后果**：若 `Samplers/RectFSampler.cs` 因 `using System.Drawing;` 把 `RectF` 解成 `System.Drawing.RectangleF`，声明为 Maui `RectF` 的属性（入口在 `Transition.cs` 的 `Property(Expression<Func<T, RectF>>…)`）第一帧在采样器里抛 `InvalidCastException`；`SamplerSet.ApplyCore` 报一次 `ErrorStage.Sampling` 后 `CancelQuietly()`，**整条 run 被取消**（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/SamplerSet.cs` 的 `ApplyCore`）。
- **不易露头**：`System.Drawing.RectangleF` 的动画面由 Core 注册（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的静态构造里的 `RectangleFSampler`），不走 MAUI 这条键；demo 的验收路径用 `SetInterpolator` 逐条覆盖，注册表被绕过（`Examples/Transition/MAUI/Demo/MainPage.xaml.cs` 的 `SetInterpolator`）。
- **对齐方式**：`Samplers/RectFSampler.cs` 不留 `using System.Drawing;`，`InsertFrame` 解 `Maui RectF`（`(RectF)(start ?? new RectF())`）；`RectFSampler` 与 `RectSampler` 的宽高共用 `BoundedProgress`、位置不受限（`Src/Test/Functional/AutoTest/Samplers/MauiEntries.cs` 的 `RectFSampler` 规则为 `SamplerRule.Saturate`）。
- **反方向不能走**：把键改成 `typeof(System.Drawing.RectangleF)` 会经 `AddOrUpdate` 顶掉 Core 的 `RectangleFSampler`（安装是 last-writer-wins，`../extension.md` §二·1）。只有同一个 `Type` 才会顶，同名不会。
- **测试**：`SamplerCoverageTests` 对采样器类型集合，不查 `(键, 采样器)` 配对；`SamplerKeyTests` 真跑七家 + Core 的注册入口，再用 `EveryEntry_ValueTypeResolvesToTheSamplerItNames` / `EveryEntry_SamplerTheRegistryResolves_AcceptsAValueOfThatKey` 核对真实注册表。`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `RectangleFSampler` 由 `Src/Test/Functional/AutoTest/Samplers/CoreSamplerEntries.cs` 标 `"Core"` 的表项独立承担。
- **连带一起动的**：demo 的 `Examples/Transition/MAUI/Demo/SamplerSubject.cs` 用 `MauiRectF`（`Register(nameof(AreaF), …)` 与 `AreaF`）与 `SamplerProbe.cs` 的 `MauiRectF` 端点工厂；`MauiEntries.cs` 的 `Target.BoundsF` 与 `RectFSampler` 端点（该表按名字反射 `VeloxDev.Adapters.NativeSamplers.{samplerName}`）；live 载荷的类型标签是 `"RectF"`（`SamplerProbe.cs` 的 `MauiRectF rectF => new("RectF", …)`），`MauiConformance.cs` 的 `new("RectFSampler", "RectF", …)` 同步，由 `ConformanceChecks.cs` 的 `live.TypeTag != entry.TypeTag` 逐字比对。

### 2. 新加采样器时，「在哪一侧注册」比类名重要

`PointFSampler` / `SizeFSampler` / `RectFSampler` 都没有 `using System.Drawing`，解的都是 MAUI 的 `PointF`/`SizeF`/`RectF`（各文件 `InsertFrame` 的 `(PointF)`/`(SizeF)`/`(RectF)`）。`Interpolator.cs` 也靠同样的未导入 `System.Drawing` 取 MAUI 一侧；一旦有人加入 `using System.Drawing`，文件里的裸名 `PointF/SizeF` 会静默改指 `System.Drawing`，注册键变成 Core 的类型。`Examples/Transition/MAUI/Demo/SamplerSubject.cs`、`SamplerProbe.cs`、`MainPage.xaml.cs` 的文件头都写着「同名类型一律显式取 MAUI 的那一侧」，排查与新增时照此写别名。

### 3. 采样器无状态；引用型 scratch 只能落在 `working`

`ShadowSampler` 的复用 `Shadow` 与 `BrushSampler` 的 `NormalizedState` 都挂在 `working`（`Samplers/ShadowSampler.cs`、`BrushSampler.cs` 的 `InsertFrame`），符合 `../extension.md` §二·1。注册表是进程级的，把「本次动画」的字段挂在采样器上会串台。`ShadowSampler.cs` 的 `TransparentBrush` 是 `static readonly` 只读共享；本家采样器不应有可变静态字段。

### 4. 没有 `#if WINDOWS`

TransitionSystem 下两个 TFM 跑同一份实现（§二.4）；排查「为什么 Android 上行为不同」时不要找 `#if`，差异只可能来自 `IDispatcherTimer` / `BindableObject.Dispatcher` 的运行时行为（`WorkflowSystem` 侧相反，大量使用 `#if WINDOWS` + `Handler.PlatformView`）。

`decimal` 是六家共有的静默跳过缺口，见 `../extension.md` §二·2b。
