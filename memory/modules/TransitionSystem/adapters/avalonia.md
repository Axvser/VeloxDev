# TransitionSystem — Avalonia

> 代码：`Src/Adapters/VeloxDev.Avalonia/TransitionSystem/`。
> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。
> 平台事实以 Avalonia 11.1.0（`Src/Adapters/VeloxDev.Avalonia/VeloxDev.Avalonia.csproj` 的 `AvaloniaVersion`）运行时反射实测为准；标「实测」的数字是 11.1.0 的结果。

---

## 一、这家必须实现什么，为什么是这些

| 成员 | 这家的形态 | 为什么 |
|---|---|---|
| `TPriorityCore` | `DispatcherPriority`（`TransitionScheduler.cs` 的 `TransitionScheduler<TTarget>`、`TransitionEffect.cs` 的 `TransitionEffect`、`Interpolator.cs`） | Avalonia 有 dispatcher 优先级；**它是 struct 不是 enum**，见 §二.1 |
| `Interpolator` 注册 | `Interpolator.cs` 的静态构造 | 注册**接口** `IBrush` / `ITransform`，能一并接住非 `Brush` 实现（如 `ImageBrush`），走 `TryGetInterpolator` 的接口分支 |
| `CreateScheduler` | 判 `effect is ITransitionEffect<DispatcherPriority>` 后 `FindOrCreate`（`Interpolator.cs`） | 契约要求的写法 |
| `UIThreadInspector` | `ThreadFor` 恒返回 `Dispatcher.UIThread`；`IsCurrentThread` 用 `CheckAccess()`；`InternalPriority = Send`；`PostCore` 乐观 `true`；不覆写 `IsAlive`（`UIThreadInspector.cs`） | Avalonia 没有 `DispatcherObject` / 逐对象 `Dispatcher`，见 §二.2；存活见 §三.1 |
| pacer | `TransitionInterpreter.cs` 的 `CreateFramePacer`：`AvaloniaHostFrameDriver.TryCreate` 解析到 `TopLevel` 时用 `HostFramePacer`，否则私有 `UiThreadFramePacer : DispatchedFramePacer`（`TryPost` 调 `dispatcher.Post(action, DispatcherPriority.Render)`，抛异常返 `false`） | 有 `TopLevel` 走宿主帧，普通对象 / 无窗口退回定时 pacer，见 §二.3 |
| 宿主帧驱动 | `AvaloniaHostFrameDriver`（公开 sealed `ITickFrameDriver`，`AvaloniaHostFrameDriver.cs`）：`TopLevel.RequestAnimationFrame` 单发逐帧续订，缓存 `Action<TimeSpan>`；`TryCreate` 解析 `Visual` 或应用生命周期的 `TopLevel` | 见 §二.3 |
| `TransitionEffect.Priority` | `DispatcherPriority.Render`（`TransitionEffect.cs`） | 与 WPF/Jalium 同值；Avalonia 的 `Render` 与 `Normal` 名实见 §二.1 |
| `Transition<T>` | 泛型 `Property<TValue>` + 显式重载（`Transition.cs`） | 显式重载保留值类型的装箱前形态与 `Expression` 重载解析 |
| `State` | 空壳（`State.cs`） | 同六家 |

采样面（`Interpolator.cs` 的静态构造）：`IBrush`、`ITransform`、`Thickness`、`Point`、`CornerRadius`、`Size`、`PixelPoint`、`PixelSize`、`PixelRect`、`RelativePoint`、`RelativeRect`、`Color`、`BoxShadows`、`GridLength`。`Avalonia.Rect` 与 `Avalonia.Vector` 实测存在（`Visual.Bounds` 是 `Rect`）却没有注册，`Samplers/` 下也没有对应采样器；任何 `Rect` / `Vector` 属性动画会走 `Warn(WarnStage.Unsampled, …)` 静默跳过 —— 视为遗漏而非平台限制。

---

## 二、平台硬限制与由此产生的做法

### 2.1 `DispatcherPriority` 是 **struct**，不是 enum

11.1.0 实测：`IsEnum == false`、`IsValueType == true`、`IsSealed == true`。`Value` 取值：

```
Invalid -7 · Inactive -6 · SystemIdle -5 · ApplicationIdle -4 · ContextIdle -3 · Background -2
Input -1 · Default 0 · Loaded 1 · UiThreadRender 2 · AfterRender 3 · Render 4 · BeforeRender 5 · AsyncRenderTargetResize 6
别名：DataBind == Render(4) · Normal == BeforeRender(5) · Send == AsyncRenderTargetResize(6) == MaxValue
```

- **Core 那条「`default(DispatcherPriority)` 是 `Inactive`」的 remark 对 WPF 成立，对 Avalonia 不成立**：这里 `default` = 0 = `Default`，`Inactive` 是 -6。不覆写 `InternalPriority` 在本家是「排在默认优先级」而不是「等消息泵完全空闲」；本家实际覆写成 `Send`（`UIThreadInspector.InternalPriority`），让 `Prepare` 的阻塞读 `host.Run<object?>` 插到普通消息之前。
- **`Send` 不等于同步执行**：11.1.0 实测 `Dispatcher.InvokeAsync(Action, DispatcherPriority)` 两参数重载只是转调三参数版，无 `Send` 分支。所以 `PostCore` 里 `dispatcher.InvokeAsync(action, priority)` 在 `priority == Send` 时仍是排队、不在调用线程上跑 —— `PostCore` 的不阻塞契约成立。

### 2.2 Avalonia 没有 `DispatcherObject`，也没有逐对象的 `Dispatcher`

11.1.0 实测：`AvaloniaObject` / `Visual` 上没有 `Dispatcher` 属性，`Avalonia.Threading.Dispatcher` 只暴露静态 `UIThread`。因此 `ThreadFor` 只能 `=> ThreadRef.From(Dispatcher.UIThread)`，没有任何 target 侧信息可问；`IsCurrentThread` 只能 `thread.TryGet<Dispatcher>(out var d) && d.CheckAccess()`（`UIThreadInspector.cs`）。推论：这家无法区分「target 属于别的 dispatcher」。

### 2.3 帧源：能解析 `TopLevel` 时接宿主帧驱动，否则走 `DispatchedFramePacer`

`CreateFramePacer` 先 `affinity.ThreadFor(target).TryGet<Dispatcher>(out var dispatcher)`，取不到返回 `null`；再 `AvaloniaHostFrameDriver.TryCreate(target, out var driver)`，成功时返回 `new HostFramePacer(driver)`（构造或挂接抛异常时退回 `UiThreadFramePacer`）；解析不到 `TopLevel`（普通对象、未挂窗口的 `Visual`、无窗口应用、headless pacer 测试）也返回 `UiThreadFramePacer`。`UiThreadFramePacer` 只实现 `TryPost`：`dispatcher.Post(action, DispatcherPriority.Render)`，抛异常返 `false`；等待与过期投递过滤由 Core 的 `DispatchedFramePacer` 负责。

`AvaloniaHostFrameDriver.TryCreate` 解析规则：`target is Visual` 时 `TopLevel.GetTopLevel(visual)`；否则读 `Application.Current?.ApplicationLifetime`：`IClassicDesktopStyleApplicationLifetime.Windows` 的第一个窗口，或 `ISingleViewApplicationLifetime.MainView`（须为 `Visual`）经 `TopLevel.GetTopLevel`；整段 `try/catch`，无结果或任何异常都返回 `false`，不抛。`AvaloniaHostFrameDriver` 构造自 `TopLevel`，只用 11.1 公开 API：`Attach` 要求 `Dispatcher.UIThread.CheckAccess()`（否则抛 `InvalidOperationException`）且未挂接，缓存驱动级 `Action<TimeSpan>` 并经 `TopLevel.RequestAnimationFrame` 请求一帧（同时只有一帧在途）；帧回调调用 `onFrame`，仍在挂接且世代号未变时以同一委托请求下一帧。回调抛异常时在世代号匹配时先摘除再重抛，不会留下持续为坏状态续订的挂接；`Detach` 幂等、清回调并递增世代号，任意线程可调，晚到的一帧直接返回，回调内摘除后重挂也不会被旧回调重复续订。本方的 Attach / 帧回调 / Detach 稳态不分配；Avalonia 的 `MediaContext.ScheduleRender` 在每次 render 内部新建一个共享 `DispatcherOperation`（`_nextRenderOp` 每帧重置），属宿主内部。

`VeloxDev.Avalonia.csproj` 的 `AvaloniaVersion` 保持 11.1.0，不升包；`TopLevel.RequestAnimationFrame(Action<TimeSpan>)` 与 `TopLevel.GetTopLevel(Visual)` 的公开签名在 11.1.0 → 12.1.5 / master 未变。升级 Avalonia 到 12.x 无需改本家代码，且 12.x 的宿主调度不捕获该帧的 `ExecutionContext`。

### 2.4 同时目标 `netstandard2.0` 与 `net6.0`

`VeloxDev.Avalonia.csproj` 的 `TargetFrameworks = netstandard2.0;net6.0;net10.0`。`Transition.cs` 里 `System.Numerics.Vector2/3/4`、`Quaternion` 那几个重载带 `#if !NETSTANDARD2_0` 守卫；`netstandard2.0` 下这些声明不存在（`BoxShadowsSampler` 等采样器不受该宏影响）。

---

## 三、与其它家的刻意背离

1. **`PostCore` 乐观返回 `true`，且完全不报存活。** `UIThreadInspector.cs` 的 `PostCore` 只检查能否拿到 `Dispatcher`，拿到就 `InvokeAsync` 并 `return true`，没有存活判断；`IsAlive` 沿用基类（恒 `true`）。这里的做法和其他家不一样，因为 Avalonia 的 `Dispatcher` 没有可查询的 shutdown 属性：11.1.0 实测只有 `ShutdownStarted` / `ShutdownFinished` 两个事件、没有 `HasShutdownStarted`。基类给的 `Lifetime` 没有接；代价是 `PostAsync` 在 dispatcher 已关闭后仍收到「已接受」，等待者会一直等下去。

2. **`GridLength` 单位不同时保持起始值，WinUI 切到结束值。** `Samplers/GridLengthSampler.cs` 的 `InsertFrame` 在 `g1.GridUnitType != g2.GridUnitType` 时写回 `g1` 并返回；WinUI 的同名采样器是 `t >= 1 ? g2 : g1`。这里的做法和其他家不一样，因为跨单位没有可插值的量，Avalonia 这条分支选择了「不动」；跨单位的 `GridLength` 动画在 Avalonia 上永远停在起点（不抛、不报）。

3. **同类「不收敛」分支还有 `RelativePoint` 与 `RelativeRect`**：`Samplers/RelativePointSampler.cs`、`RelativeRectSampler.cs` 在单位不同时保持起始值，与 §三.2 同一决策。

4. **`Property(Expression<Func<T, ITransform?>>, ICollection<Transform>)` 单列一个重载**（`Transition.cs`）：`Count == 1` 时不包装、直接赋那个变换（同段 `if (newValue is { Count: 1 })` 与「单个 transform 直接赋值以保留运行时类型」注释），只有多个才包成 `TransformGroup`。本家没有 `Point3D/Vector3D/Vector` 重载；`System.Drawing` 与 `System.Numerics` 类型由 Core 注册且重载与 WPF 一致。

5. **钳制与否按构造函数校验策略定**：`CornerRadius` 不做任何钳制（`Samplers/CornerRadiusSampler.cs` 的 `InsertFrame`），因为 `new Avalonia.CornerRadius(-5,-5,-5,-5)`、`new Avalonia.Thickness(-1)`、`new Avalonia.Size(-1,-1)`、`new Avalonia.PixelSize(-1,-1)`、`BoxShadow{ Blur = -1 }` 实测全部构造成功；反过来 `new Avalonia.Controls.GridLength(-1)` 实测抛 `ArgumentException: Invalid value`，所以 `GridLengthSampler.cs` 的 `Math.Max(0, …)` 是必须的，不是保险。

6. **渐变代表色取第一个 stop**（`BrushSampler.cs` 的 `ExtractRepresentativeColor`）：与 MAUI 相同，WinUI 与 Jalium 取最后一个，WPF 走位图交叉淡化。

---

## 四、坑（带依据）

1. **`PixelRectSampler` 的注释在说一件不成立的事。** `Samplers/PixelRectSampler.cs` 写「在 0 处停住（负尺寸无法表示）」，但实测 `new Avalonia.PixelRect(0,0,-1,-1)` 与 `new Avalonia.Size(-1,-1)` 构造成功 —— 负尺寸在 Avalonia 可表示。同文件两处 `Math.Max(0, …)` 是约定而非平台要求；同类注释也在 `PixelSizeSampler.cs` 与 `SizeSampler.cs`。会抛的只有 `GridLength`（§三.5）。

2. **`TransformSampler` 的 `IsKnownTransform` 门禁是防抛门禁。** 只有名单上的 `TranslateTransform` / `RotateTransform` / `ScaleTransform` / `SkewTransform` / `Rotate3DTransform` / `MatrixTransform`（`Samplers/TransformSampler.cs` 的 `IsKnownTransform`）走「就地变更暂存对象」快路径；`CloneTransform` 对名单外类型抛 `InvalidOperationException`，自定义 `Transform` 子类因此走矩阵路径：能动画，产物是 `MatrixTransform` / `TransformGroup`（端点两帧 `InsertFrame` 的 `t == 0d` / `t == 1d` 写回调用方实例，嵌套路径类型保持）。把类型名加进 `IsKnownTransform` 必须同时补 `CloneTransform` 与 `MutateInPlace`，否则会在 `CloneTransform` 抛。

3. **`BoxShadowsSampler` 的奇偶配对与集合边界。** `InsertFrame` 复用挂在 `working` 上的 `Scratch`（`List<BoxShadow>` + 按长度缓存的 `rest` 数组；`BoxShadows` 构造函数按 `rest.Length` 取个数，所以 `Rent(count - 1)` 必须正好 count-1）。某索引只有一侧存在时直接返回那一侧，不插值：增加阴影时新阴影从第一帧就是终值，减少阴影时多的那条保持起始值到最后一帧消失。`IsInset` 在 `t < 0.5 ? s1.IsInset : s2.IsInset` 离散切换。`InterpolateColor` 里 R/G/B 共用 `BoundedProgress(t, 0d, 255d)`、alpha 自成一界。

4. **`netstandard2.0` 的 `#if` 决定声明面。** `Transition.cs` 里 `System.Numerics` 那几个重载在 `#if !NETSTANDARD2_0` 区（§二.4）；调试「某个重载找不到」先确认 TFM。

5. **测试用程序集限定反射取采样器。** `Src/Test/Functional/AutoTest/Samplers/AvaloniaEntries.cs` 用 `SamplerAssembly.GetType("VeloxDev.Adapters.NativeSamplers." + name)`，因为 WPF/WinUI/Jalium 把同名采样器放在 `VeloxDev.Adapters.NativeSamplers`，直接写类型名会 CS0433。Avalonia 没有任何采样器在 `UnreachableSamplers.cs`（该表只有 WinUI 与 MAUI 条目），全部能在纯数据进程里构造。

6. **采样器里只有 `TransformSampler` 有类型名单硬编码，也只有它会抛**（§四.2）。`decimal` 的静默跳过是六家共有的缺口，见 `../extension.md` §二·2b。
