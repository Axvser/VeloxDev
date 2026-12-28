# TransitionSystem — WinUI

> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。
> 代码：`Src/Adapters/VeloxDev.WinUI/TransitionSystem/`（含 `Samplers/`）。

---

## 一、这家必须实现什么，为什么是这些

| 成员 | 这家的形态 | 为什么 |
|---|---|---|
| `TPriorityCore` | `DispatcherQueuePriority`（`TransitionScheduler.cs` 的 `TransitionScheduler<TTarget>`、`TransitionEffect.cs`、`Interpolator.cs`、`Transition.cs`） | WinUI 有队列优先级 |
| `UIThreadInspector` | `ThreadFor` 经 `QueueFor(target)`；`IsCurrentThread` 用 `HasThreadAccess`；`InternalPriority = Normal`；`PostCore` 用 `TryEnqueue` 并把结果写进 `Lifetime`（`UIThreadInspector.cs`） | 没有全局 UI 队列，见 §二.1 |
| `TransitionInterpreter` | `CreateFramePacer`：`Application.Current` 非空时建 `HostFramePacer(new WinUiHostFrameDriver(queue))`，否则建私有 `DispatcherQueueFramePacer : DispatchedFramePacer`（`TransitionInterpreter.cs`） | 把续体投回 `DispatcherQueue` 或渲染帧，见 §二.2 |
| `WinUiHostFrameDriver` | 公开 sealed `ITickFrameDriver`，订阅 `CompositionTarget.Rendering`（`EventHandler<object>`）；缓存处理器与退订处理器、`Detach` 幂等（`WinUiHostFrameDriver.cs`） | — |
| `Interpolator` | 静态构造注册采样器 + `CreateScheduler` 判 `ITransitionEffect<DispatcherQueuePriority>` 后 `FindOrCreate`（`Interpolator.cs`） | 契约要求 |
| `TransitionEffect` | `Priority = DispatcherQueuePriority.High`（`TransitionEffect.cs`） | 队列优先级没有 `Render` 档，见 §二.3 |
| `Transition<T>` / `State` | 泛型 `Property<TValue>` + 显式重载 / 空壳 | 同其余家 |

`UIThreadInspector` 暴露契约外的 `CaptureUIThread()`（`UIThreadInspector.cs`）：非 `DependencyObject` 的目标从后台线程首次启动时用它显式捕获，见 §二.1。

采样面（`Interpolator.cs` 的静态构造）：`Brush`、`Thickness`、`Point`、`CornerRadius`、`Transform`、`Projection`、`Size`、`Rect`、`GridLength`、`Color`。`Brush`、`Projection`、`Transform` 的端点值在纯数据进程里激活不了（§二.4），因此这三条在 `Src/Test/Functional/AutoTest/Samplers/UnreachableSamplers.cs`，其余在 `WinUiEntries.cs`。

---

## 二、平台硬限制与由此产生的做法

### 2.1 没有全局 `Application.Current.DispatcherQueue`，只能捕获

WinUI 没有「应用的 DispatcherQueue」全局句柄（`UIThreadInspector.cs` 全文无 `Application.Current`）；`DispatcherQueue.GetForCurrentThread()` 是入口。`QueueFor(target)` 先用 `target is DependencyObject` 的 `DispatcherQueue`，否则退回 `EnsureQueue()`：先读静态 `_dispatcherQueue`，为 null 时从当前线程 `GetForCurrentThread()` 懒捕获并用 `Interlocked.CompareExchange` 一次定下（`EnsureQueue`）；`CaptureUIThread()` 是显式入口，只在当前线程有队列时写入，否则抛 `InvalidOperationException`。静态 CAS 一次定终身：第一次捕错（例如在自建 `DispatcherQueue` 的后台线程上捕）就永久错。

### 2.2 pacer

`CreateFramePacer` 用 `affinity.ThreadFor(target).TryGet<DispatcherQueue>(out var queue)`，拿到才继续。`WinUiHostFrameDriver.IsRenderHostActive(queue)` 在队列线程访问且 `Application.Current != null` 时为真，此时返回 `new HostFramePacer(new WinUiHostFrameDriver(queue))`，挂接抛异常时退回定时 pacer；其余情况建 `DispatcherQueueFramePacer`（`TransitionInterpreter.cs`）。`DispatcherQueueFramePacer` 只实现 `TryPost`：缓存一个 `DispatcherQueueHandler`、把动作放进字段，再 `queue.TryEnqueue(DispatcherQueuePriority.Normal, handler)`，返回值即入队是否被接受。等待由 Core 的 `DispatchedFramePacer` 负责，不拥有平台定时器。

`WinUiHostFrameDriver` 订阅 `CompositionTarget.Rendering`（`EventHandler<object>`），每次 `Attach` 缓存一个事件处理器与一个退订处理器；`Attach` 要求队列线程且未挂接，否则抛 `InvalidOperationException`；`Detach` 幂等、先清回调，非队列线程时经 `TryEnqueue` 退订，队列拒绝即按已关闭处理。公开驱动可直接交给 `TickManager.SetFrameDriver(driver)`。WinUI 桌面 `Window.Current` 恒返回 null（`Microsoft.WinUI.xml` 的 `P:Microsoft.UI.Xaml.Window.Current` 注明「Desktop apps always return null」），活动宿主检测只能看 `Application.Current`。

### 2.3 `DispatcherQueuePriority` 没有 `Render` 档

`TransitionEffect.Priority` 用 `High`（`TransitionEffect.cs` 的 `// 以 High 优先级排队动画帧写入…`）；`InternalPriority` 用 `Normal`（`UIThreadInspector.InternalPriority`）。`Normal` 恰好等于 `default(DispatcherQueuePriority)`，所以「不覆写 `InternalPriority` 就落进 `Inactive`」在 WinUI 不成立；但 `Prepare` 的阻塞读 `Run<T>` 排的是 `Normal`，可能排在别的 `Normal`/`High` 工作之后，代码里没有理由注释（§四·1）。

### 2.4 WinRT `DependencyObject` 需要进程里有 XAML 运行时

纯数据进程里 `new SolidColorBrush()` 直接 `REGDB_E_CLASSNOTREG`；`UnreachableSamplers.cs` 顶部注释还记着实测到的 `RPC_E_WRONG_THREAD` / `REGDB_E_CLASSNOTREG`。`Brush`、`Projection`、`Transform` 三个采样器的正确性在纯数据套件里验不了，改它们时闭式解测试不会拦。

### 2.5 值类型在构造/写入时抛

`Microsoft.UI.Xaml.CornerRadius` 拒绝负分量（`Samplers/CornerRadiusSampler.cs` 的 `ClampAtZero` 上方注释「越界是抛异常，不是截断」），`GridLength` 同（`Samplers/GridLengthSampler.cs` 注释「连构造函数都会 Validate」）。所以这两个采样器必须钳，不能照 `ThicknessSampler`/`PointSampler` 裸 lerp。

### 2.6 `Projection` 家族只支持 `PlaneProjection`

注册的是抽象基类 `Projection`（`Interpolator.cs` 的静态构造），`Samplers/ProjectionSampler.cs` 的 `Normalize` 把任何非 `PlaneProjection` 的值换成默认 `PlaneProjection`。注册基类承诺整个家族，实际只有 `PlaneProjection` 被支持，其他子类被静默替换成「无旋转无偏移的平面投影」。

---

## 三、与其它六家的刻意背离

1. **只有这家在混合两端不可比的画刷时没有交叉淡出**：`Samplers/BrushSampler.cs` 的异型分支取一个代表色写进 scratch 纯色刷，梯度代表色取**最后一个** stop（`ExtractRepresentativeColor`）。这里的做法和其他家不一样，因为 WinRT 的 `Brush` 没有可用的离屏合成入口；WPF 用 `BlendScratch` 的位图交叉淡化。WinUI 与 Jalium 取最后一个 stop，Avalonia 与 MAUI 取第一个。

2. **只有这家按预乘 alpha 混合颜色**：`Samplers/BrushSampler.cs` 的 `LerpColorPremultiplied` 先乘 alpha、在预乘空间插值、再除回来；进度取自肉眼所见的非预乘颜色（`BoundedProgress(t, 0, 255)`），因为预乘通道各自含 alpha，在那里钳不住色相。其余六家在非预乘空间插值，`ColorSampler.cs` 的独立实现也是非预乘 —— `ColorSampler` 与 `BrushSampler` 对同一件事用两套算法是刻意的。

3. **只有这家把圆角的各分量各自钳制、不共享进度**：`Samplers/CornerRadiusSampler.cs` 的 `InsertFrame` 对四个角各自 `ClampAtZero(Lerp(...))`，注释理由为各圆角互不相干。其余四家的 `CornerRadiusSampler` 完全不钳（`Src/Adapters/VeloxDev.WPF/TransitionSystem/Samplers/CornerRadiusSampler.cs`、Avalonia/MAUI/Jalium 同）。**构造参数顺序**：WinUI 是 `(topLeft, topRight, bottomRight, bottomLeft)`（`CornerRadiusSampler.cs` 的 `new CornerRadius(...)`），MAUI 是 `(topLeft, topRight, bottomLeft, bottomRight)`（`Src/Adapters/VeloxDev.MAUI/TransitionSystem/Samplers/CornerRadiusSampler.cs`），抄过去会把下两个角每帧对调。

4. **`RotationDirection` 只对 `Projection` 生效，对 `RotateTransform` 是空操作**：`Samplers/TransformSampler.cs` 的 `LerpAngle` 是裸 `Lerp`，不读 `options`；方向选择只出现在 `Samplers/ProjectionSampler.cs`（`LerpAngle` 按 `axis` 分派）。WPF/Avalonia/Jalium 都在 `TransformSampler` 的 `LerpAngle` 读方向；从 WPF 搬 `RotateTransform` + `RotationDirection.ClockWise` 过来编译通过、动画照跑、方向不生效。

5. **`GridLength` 单位不同时切到终点值，而不是保持起点**：`Samplers/GridLengthSampler.cs` 的 `InsertFrame` 写 `t >= 1 ? g2 : g1`；Avalonia 的同名采样器保持起点。单位不同没有可插值的中间态，两害相权选「至少能到」。

6. **只有这家把「端点身份」做了一半**：`Samplers/TransformSampler.cs` 的 `InsertFrame` 在 `t == 0` / `t == 1` 原样返回调用方给的实例（注释讲嵌套路径 `((TranslateTransform)x.RenderTransform).X` 依赖声明时的运行时类型），但同目录 `Samplers/ProjectionSampler.cs` 的 `InsertFrame` 无条件把 scratch 写出去（`property.SetValue(target, wp)`），端点也不例外，且没有注释。后果限于投影：动画结束后 `target.Projection` 不是调用方给的实例。

7. **三家（WinUI / Avalonia / Jalium）为「快速路径」设了 `IsKnownTransform` 类型门禁**：`Samplers/TransformSampler.cs` 的门禁把自定义 `Transform` 子类挡在克隆快路径外，因为 `CloneTransform` 对未知类型抛异常；Avalonia 与 Jalium 同形。WPF 的 `CloneTransform` 回退 `(Transform)source.Clone()`、快路径没有门禁，`MutateInPlace` 没有子类分支 —— 未知子类在 WPF 上被写回未改动的克隆（见 `wpf.md` 坑 6）。

---

## 四、坑（带依据）

1. **`InternalPriority = Normal` 没有理由注释**（`UIThreadInspector.cs` 的 `InternalPriority`），别家（WPF/Avalonia/Jalium）是各自最高的 `Send`。它让 `Prepare` 的阻塞读排在有优先级宿主里较低的档位；`Run<T>` 阻塞的是发起动画的那个线程。

2. **`TransformSampler` 门禁与端点**：改 `Samplers/TransformSampler.cs` 时 `IsKnownTransform`、`CloneTransform` 抛异常分支与端点短路是一组（§三.6、§三.7）；把未知类型加进名单必须同时补 `CloneTransform` 与 `MutateInPlace`，否则会在快路径抛 `InvalidOperationException`。

3. **`ProjectionSampler` 端点与家族**（§三.6、§二.6）：`Normalize` 与 `InsertFrame` 都无条件写 scratch；想支持别的 `Projection` 子类，得先注册它自己的确切类型（查找先精确后基类），再在采样器里加分支，否则新子类永远走不到。`PlaneProjection` 的嵌套路径若被依赖，补端点守卫时要考虑 `Projection` 是抽象基类这一点。

4. **`ColorSampler` 与 `BrushSampler` 的混色算法不同**（`Samplers/ColorSampler.cs` 的 `InsertFrame` 与 `Samplers/BrushSampler.cs` 的 `LerpColorPremultiplied`，预乘 vs 非预乘，§三.2）；统一哪一边都会改变另一边的正确性。

5. **`Projection` 与 `GridLength` 的 `Normalize`/钳制**：`Projection` 被替换成默认 `PlaneProjection`、`GridLength` 跨单位切终点是 §二.6/§三.5 的既成选择，不是静默丢帧。
