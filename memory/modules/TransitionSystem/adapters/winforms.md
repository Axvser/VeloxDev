# TransitionSystem — WinForms

> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md` 与 `references/practices/winforms-xaml.md`。
> 代码：`Src/Adapters/VeloxDev.WinForms/TransitionSystem/`；下文裸文件名相对该目录，引用 Core 或别家时写全路径。
> 适配器跑在 Easel 视觉运行时上（`VeloxDev.WinForms.csproj` 引用 `SubRepos/Easel` 或 `WinForms.Easel`），平台类型是 `Easel.*` 而非 WPF/XAML 类型。

---

## 一、这家必须实现什么，为什么是这些

`TPriorityCore` 填 `NonPriority`（`Transition.cs` 的第七型参、`Interpolator.CreateScheduler` 的 cast、`TransitionScheduler.cs`、`TransitionEffect.cs`）。这家只有少数类有内容：

| 类 | 这家的内容 |
|---|---|
| `UIThreadInspector` | 覆写 `IsAlive`/`ThreadFor`/`IsCurrentFor`/`IsCurrentThread`/`PostCore`（`UIThreadInspector.cs`）—— 七家里只有这家覆写 `IsCurrentFor` |
| `TransitionInterpreter` | `CreateFramePacer`（有条件下返回）+ 私有 `PostedFramePacer : DispatchedFramePacer`（只实现 `TryPost`，`TransitionInterpreter.cs`） |
| `Interpolator` | 静态构造注册六个采样器 + `CreateScheduler`（`Interpolator.cs`） |
| `State` / `TransitionScheduler` / `TransitionEffect` / `TransitionEffects` / 非泛型 `Transition` | 空壳 / 空壳 / 空壳 / `Empty`/`Theme`/`Hover` 预置 / 空壳 |

`TransitionEffect` 不必给 `Priority`：`TransitionEffectCore`（非泛型）的 `NonPriority` 就是 `default!`（`TransitionEffect.cs`）。`Transition<T>` 有一个泛型 `Property<TValue>` + 一批逐类型手写重载（`Transition.cs`）；这些手写重载在 WinForms 上功能上冗余（参数表被泛型版覆盖、方法体相同），逐类型手写只对 Razor 是必须的（`../extension.md` §三·A·3）。`decimal` 重载存在但无采样器，见 `../extension.md` §二·2b。

### 采样面

`Interpolator.cs` 静态构造注册六个类型：`Padding`、`Thickness`（`Easel.Controls.Thickness`）、`Easel.Brush`、`System.Drawing.Drawing2D.Matrix`、`Easel.Transform3D`、`System.Drawing.RectangleF?`（渲染 DP 的 `Clip`）。实现分别在 `Samplers/PaddingSampler.cs`、`ThicknessSampler.cs`、`BrushSampler.cs`、`MatrixSampler.cs`、`Transform3DSampler.cs`、`NullableRectangleFSampler.cs`。

- Core 已注册 `System.Drawing` 的几何/颜色等类型与基元类型（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的静态构造）；**不要在这家再注册 `Point`/`Size`/`Color`**，`RegisterInterpolator` 是进程级 last-writer-wins 的原子 `AddOrUpdate`，重复注册会无声换掉 Core 的实现。WPF/Avalonia 那种「同名不同型的 `Point`」在这家不存在（两端用同一个 `System.Drawing.Point`）。
- `BrushSampler` 的算法在 Easel（`Easel.BrushInterpolation`）：实心→实心用两块自有 `SolidColorBrush` 轮换写回（依赖属性按引用比较，写回同一实例不通知），其余组合调 `BrushInterpolation.Interpolate`，梯度保留形状、无公共结构时返回合成交叉淡化。
- `Transform3DSampler` 委托 `Easel.Transform3DInterpolation.Interpolate`；`MatrixSampler` 每帧新建 `Matrix` 并释放被替换的旧矩阵（不释放归调用方的 start/end）；`NullableRectangleFSampler` 把 `null` 端点按 `RectangleF.Empty` 参与插值，并用 `property.WriteTyped<RectangleF?>` 写回可空类型以命中编译好的 setter。
- `PaddingSampler` 用 `(int)` 截断、忽略 `options`、四条边各自线性外推（`Samplers/PaddingSampler.cs`，验收表判 `SamplerRule.Extrapolate`）；`ThicknessSampler` 四条边各自线性外推（`ThicknessSampler.cs`）。

---

## 二、平台硬限制与由此产生的做法

### 2.1 没有 dispatcher 可问：存活只能自己记

`_isAppAlive` 是静态字段；首次在 UI 线程捕获时订阅一次 `Application.ApplicationExit` 置 false（`UIThreadInspector.cs` 的 `SubscribeExit`/`OnApplicationExit`），`IsAlive => _isAppAlive`。同一 UI 线程在新消息循环里再次被捕获时（同一线程、上下文变了或 `Application.MessageLoop` 已起）会复活。`PostCore` 在 `_isAppAlive == false` 时直接拒收，避免把动作排进一个不会再被泵的队列。没有东西可问，所以必须自己记。

`EnsureCaptured` 判据是 `SynchronizationContext.Current?.GetType().Name == "WindowsFormsSynchronizationContext"`（字符串比较，不引用该类型）并跳过线程池线程（`Thread.CurrentThread.IsThreadPoolThread`）——池线程可能从 ExecutionContext 流回同一个上下文。同一 UI 线程换新上下文（新消息循环）会改绑；另一条仍活着的 UI 线程不改绑；已退出那条允许被替换。`CaptureUIThread()` 是显式入口，必须在 `Application.Run` 之前调。`PostCore` 对捕获到的上下文投递失败时调用 `InvalidateCapture` 清空捕获，允许下一次从 UI 线程重新捕获。

### 2.2 线程判定与投递

- `ThreadFor` 返回捕获到的 `SynchronizationContext`（`ThreadRef.From(Volatile.Read(ref _uiSyncContext))`）；没捕获过就是 `From(null)`。对照 Razor 的 `SynchronizationContext.Current ?? _uiSyncContext`，两家对「调用方不在 UI 线程时给什么」是相反选择。
- `IsCurrentFor` 覆写：先问目标 `Control.InvokeRequired`（经 `ControlDispatcher`），拿不到控件才回落基类 `IsCurrentFor`。`ThreadDispatcherBase.Post`（`Src/Core/VeloxDev.Core/Threading/ThreadDispatcherBase.cs`）在 `IsCurrentFor` 为真时直接 `RunInline`，所以覆写它让 UI 线程上的写完全绕开消息泵。
- `IsCurrentThread` 要求上下文引用相等**且**当前托管线程 id 等于捕获到的 UI 线程 id（`Volatile.Read(ref _uiThreadId)`）。
- `PostCore` 优先目标自己的 `Control`：`ControlDispatcher(target)` 匹配 `Control` 或 `Easel.Visuals.VisualElement { Surface: { } surface }`。目标有自有控件时只在 `IsHandleCreated && !IsDisposed` 时返回它，否则返回 `null`（**不改投**别的窗体：那条 UI 线程已消失）；只有目标不是控件（`own is null`）才走 `LiveOpenForm()`（缓存 `_fallbackControl`，否则枚举 `Application.OpenForms` 找仍活着的窗体；`Application.OpenForms` 的访问在工作线程上可能抛，异常吞成 null）。否则依次尝试 `thread` 里的 `SynchronizationContext`、捕获的 `_uiSyncContext`。
- `Control.BeginInvoke` / `PostToContext` 对 `ObjectDisposedException`、`InvalidOperationException`、`InvalidAsynchronousStateException` 返回 `false`；`PostToContext` 用 `PostState.Invoked` 区分「上下文拒绝投递」与「动作自己抛异常」——后者照常外传。

### 2.3 帧源不能是 `WM_TIMER` ⇒ `DispatchedFramePacer` + `Control.BeginInvoke`

**`WM_TIMER` 在这个平台上不能当帧时钟。** Windows 只在消息队列空无一物时合成它，队列里有持续输入/重绘消息时它会饿死。`CreateFramePacer` 是 `affinity.IsCurrent(target) ? new PostedFramePacer(UIThreadInspector.DispatcherFor(target)) : null`（`TransitionInterpreter.cs` 的 `CreateFramePacer`）——七家里只有这家「有条件地」取 pacer。`PostedFramePacer : DispatchedFramePacer` 只实现 `TryPost`：目标 `Control` 仍有句柄时 `control.BeginInvoke(action)` 返回 `true`；目标不是 `Control`、句柄没建、已释放或 `BeginInvoke` 抛 `InvalidOperationException` 时返回 `false`（基类就地放行续体，退回默认线程池等待语义）。`UIThreadInspector.DispatcherFor(target)` 对非控件目标借 `VisualElement.Surface` 或 `Application.OpenForms` 里仍活着的窗体，否则 pacer 拿到 null。投递出去的消息按 FIFO 送达，不等队列空；续体仍在控件线程上恢复，属性写入直写、`Update`/`LateUpdate` 仍在该线程。

**后果**：从非 UI 线程**首次**发起一段动画 ⇒ `affinity.IsCurrent(target)` 为假 ⇒ 没有 pacer ⇒ 回落 `ArmNextFrame` 默认实现（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `ArmNextFrame`），而 `FrameWait` 不还原 `SynchronizationContext`（`../extension.md` §三·F）⇒ `Update`/`LateUpdate` 漂到线程池线程。所以「第一次触碰发生在 UI 线程」在这家是前提。代价是每帧多一次 `BeginInvoke`（一次小对象分配 + 一条投递消息）；CPU 全忙时帧会排队变慢而不是停止（`SamplerSet.Apply` 执行时读最新时刻）。

等待资源由基类 `DispatchedFramePacer.Dispose` 释放；`PostedFramePacer` 不持有定时器，无需自己的 `Dispose`。

---

## 三、与其它六家的刻意背离

| # | 这里的做法和其他家不一样，因为… | 依据 |
|---|---|---|
| 1 | **`IsCurrentFor` 被覆写（七家里只有这家）**：先问目标 `Control.InvokeRequired`，拿不到控件才回落基类。WinForms 没有 API 能「查一个 `Control` 属于哪个线程」，但 `Control` 自己答得出「调用方在不在我的线程上」——同一个问题的对偶问法；`Post` 在 `IsCurrentFor` 为真时直接 `RunInline`。 | `UIThreadInspector.cs` 的 `IsCurrentFor` |
| 2 | **`PostCore` 优先走目标 `Control.BeginInvoke`（七家里只有这家）**：别家一律从 `thread` 里 `TryGet<...>`。这家先看目标本身是不是一个已建句柄的 `Control`（或 `VisualElement.Surface`），是就直接投——即使从未捕获过 UI 上下文、首次调用来自后台线程，只要 `target` 是 `Control`，写也落对线程（`ControlDispatcher` 的注释）。基类 `PostCore` 的 remarks 允许需要 target 而非 thread 的宿主忽略 `thread`。 | `UIThreadInspector.cs` 的 `PostCore`、`ControlDispatcher` |
| 3 | **pacer 有条件地取得（七家里只有这家）**：别家要么给、要么不给，这家先问 `affinity.IsCurrent(target)`；目标不是控件时借活窗体。 | `TransitionInterpreter.cs` 的 `CreateFramePacer`、`PostedFramePacer.TryPost` |
| 4 | **`TransitionEffect` 连 `Priority` 默认值都不用给**：`TransitionEffect : TransitionEffectCore` 是空壳，因为 `NonPriority` 是空结构体。 | `TransitionEffect.cs` |

---

## 四、坑（带依据）

### 4.1 `decimal` 重载能声明、能编译、动画静默不动

`Transition<T>.Property(Expression<Func<T, decimal>>, decimal, ...)` 存在（`Transition.cs` 的 `decimal` 重载），但本家注册表只有六个采样器、Core 也不注册 `decimal`：`InterpolatorCore.Prepare` 找不到采样器，发一次 `Warn(WarnStage.Unsampled, …)` 后 `continue`（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `Prepare` 里 `sampler == null` 分支）。动画不报错、不画、直接跑完；要动画 `decimal` 必须自己写采样器并注册。六家共有缺口见 `../extension.md` §二·2b。

### 4.2 `SetPlatformInterpolator` 在仓库里没有为 WinForms 调用过 ⇒ `CreateScheduler` 无执行路径

`ThemeManager.SetPlatformInterpolator(new Interpolator())` 只出现在 `Examples/Theme/Avalonia*/Demo` 与 `Examples/Theme/WPF*/Demo`，`Examples/Theme/` 下没有 WinForms 目录；而 `CreateScheduler` 的唯一调用者是 `ThemeManager.RunSwitch` 的 `interpolator.CreateScheduler(...)`。本家 `Interpolator.CreateScheduler` 是给下游用的接口，不是现成能力；要用主题动画，得自己在 `Application.Run` 之前调一次 `ThemeManager.SetPlatformInterpolator(new Interpolator())`。

### 4.3 `PaddingSampler` 用截断，Core 的同族用舍入

`(int)(t * delta)`（`Samplers/PaddingSampler.cs` 的 `InsertFrame`）是截断；Core 的 `SizeSampler`/`PointSampler`/`RectangleSampler` 用 `(int)Math.Round(...)`（`Src/Core/VeloxDev.Core/TransitionSystem/NativeSamplers/SizeSampler.cs` 等）。每帧像素落点最多差 1px，且不累积（每帧从 `start` 重算）。`PaddingSampler` 忽略 `options`，`interpolationOptions` 对 `Padding` 无效；`Padding` 四条边各算各的（四个 int 接受负值），而 Core `SizeSampler` 让宽高共享 `BoundedProgress` 并在 0 处停住 —— 所以验收表把 `Padding` 判成 `SamplerRule.Extrapolate` 而不是饱和（`Src/Test/Functional/AutoTest/Samplers/WinFormsEntries.cs` 的 `Expected` 上方注释）。`ThicknessSampler` 与 `PaddingSampler` 同形；`BrushSampler` 在验收表里按 `Saturate` 校验（`WinFormsEntries.cs` 的 `BrushExpected` 每通道 `Math.Clamp(Math.Round(...), 0, 255)`）。

### 4.4 静态构造的触发时机

`Interpolator` 的静态构造（`Interpolator.cs`）只在 `Interpolator` 类型第一次被触碰时跑。`TransitionCore<...>` 有 `protected TInterpolatorCore interpolator = new();`（`Src/Core/VeloxDev.Core/TransitionSystem/Effects/Transition.cs` 的 `TransitionCore` 的 `interpolator` 字段），在 WinForms 上就是 `new Interpolator()` ⇒ 只要 `new Transition<T>()` 过一次，六条注册就发生，不需要显式注册调用。绕开 `Transition<T>` 直接调 `InterpolatorCore.Prepare` 时这些类型没注册。

### 4.5 失效的 `WindowsFormsSynchronizationContext` 能把进程打死

直接把帧投回一个编组窗口已经没有句柄的 `WindowsFormsSynchronizationContext` 时，`Control.MarshaledInvoke` 抛 `InvalidOperationException`（「在创建窗口句柄之前，不能在控件上调用 Invoke 或 BeginInvoke」）；`AwaitTaskContinuation` 若在线程池上 `Task.ThrowAsync` 再投一次同一死上下文，第二次异常到达 `ThreadPoolWorkQueue.Dispatch` 会终止进程（Windows 事件日志 .NET Runtime 1026 的栈）。当前约束：`PostCore`/`PostToContext` 对三类失效异常返回 false 且只在动作未启动时（`PostState.Invoked`）；`ControlDispatcher` 优先目标活 `Control`/`VisualElement.Surface`，非控件目标退到 `Application.OpenForms` 的活窗体；`EnsureCaptured` 跳过线程池线程、同一 UI 线程换上下文时改绑、退出后允许复活、投递失败时 `InvalidateCapture`；`IsCurrentThread` 额外比托管线程 id；`CreateFramePacer` 对非控件目标用 `DispatcherFor` 借活窗体。pacer 节奏由 `Src/Test/Functional/Headless/VeloxDev.WinForms.Headless.Tests/Tests/TransitionPacerHeadlessTests.cs` 钉住。

### 4.6 新采样器的实现约束

- **`BrushSampler` 的两块纯色缓冲**：依赖属性按引用比较，写回同一 `SolidColorBrush` 实例不会通知元素；所以 `SolidBuffers` 持有两块画刷交替写入（`Next` / `MarkStored`），且只在 `property.SetValue` 返回 true 时认定新块是已存值，写失败时下一次仍写同一块以免原地改到 DP 持有的那块（`Samplers/BrushSampler.cs` 的 `SolidBuffers`）。
- **`MatrixSampler` 每帧新建 `Matrix`**：引用型 DP 同样按引用比较，原地改不会通知；被替换的旧矩阵要 `Dispose`，但不能释放归调用方的 `start`/`end`（`Samplers/MatrixSampler.cs` 的 `InsertFrame`）。
- **`NullableRectangleFSampler` 的可空写入**：路径属性类型是 `RectangleF?`，必须 `property.WriteTyped<RectangleF?>` 才拿到同类型编译 setter；`null` 端点按 Empty 参与插值，写回的是 `RectangleF?` 值（`Samplers/NullableRectangleFSampler.cs`）。

---

## 五、验收覆盖面

`Src/Test/Functional/AutoTest/Samplers/WinFormsEntries.cs` 的 `All` 覆盖六个采样器：`PaddingSampler`、`BrushSampler`、`ThicknessSampler`、`MatrixSampler`、`NullableRectangleFSampler`、`Transform3DSampler`。除 `PaddingSampler` 外同名采样器（`BrushSampler`/`ThicknessSampler`/`MatrixSampler`/`Transform3DSampler` 等，与 Jalium 同名）均从 WinForms 程序集反射取类型；`NullableRectangleFSampler` 也是反射取。没有任何 WinForms 条目在 `UnreachableSamplers.cs`。`SamplerCoverageTests.ExpectedAdapterAssemblies` 里的 `"VeloxDev.WinForms"` 是「这家还在名单上」的依据。

`Examples/Transition/WinForms/Demo/SamplerProbe.cs` 当前只列了 `PaddingSampler` 与两条索引器 `Color` 用例；其余采样器的 demo 行缺失。
