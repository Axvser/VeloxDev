# TransitionSystem — WPF

> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。
> 代码：`Src/Adapters/VeloxDev.WPF/TransitionSystem/`；下文裸文件名相对该目录，引用 Core 或别家写全路径。

---

## 一、这家必须实现什么，为什么是这些

`TPriorityCore` 填 `DispatcherPriority`（`TransitionScheduler.cs`、`TransitionEffect.cs`、`Interpolator.cs`、`Transition.cs`）。这一个决定牵动四处：`Interpolator.CreateScheduler` 测试 `effect is ITransitionEffect<DispatcherPriority>`；`UIThreadInspector` 覆写 `InternalPriority`；解释器用带优先级的 pacer；`TransitionEffect.Priority` 默认 `DispatcherPriority.Render`。

| 类 | 这家的内容 |
|---|---|
| `UIThreadInspector` | `ThreadFor`、`IsCurrentThread`、`InternalPriority`、`PostCore`（`UIThreadInspector.cs`）；不覆写 `IsAlive` |
| `TransitionInterpreter` | `CreateFramePacer`：有呈现源时建 `HostFramePacer(new WpfHostFrameDriver(dispatcher))`，否则建私有的 `DispatcherFramePacer : DispatchedFramePacer`（`TransitionInterpreter.cs`） |
| `WpfHostFrameDriver` | 公开 sealed `ITickFrameDriver`，订阅 `CompositionTarget.Rendering`；缓存 `EventHandler`、`Detach` 幂等（`WpfHostFrameDriver.cs`） |
| `Interpolator` | 静态构造注册采样器（`Interpolator.cs`） + `CreateScheduler` 走 `FindOrCreate` |
| `Transition<T>` | 泛型 `Property<TValue>` + 一批逐类型重载（`Transition.cs`） |
| `TransitionEffect` / `State` / `TransitionScheduler` | `Priority = Render` / 空壳 / 非泛型空壳 |

采样面：`Interpolator.cs` 的静态构造注册 `Brush`、`Transform`、`Thickness`、`Point`、`CornerRadius`、`Size`、`Rect`、`Vector`、`Color`、`Effect`、`Point3D`、`Vector3D`。`Matrix`、`Matrix3D`、`GradientStop` 没有注册 —— 这些类型的属性不可动画。

`Transition<T>` 的手写重载里只有 `Property(Expression<Func<T, Transform?>>, ICollection<Transform>)` 有泛型版表达不了的语义：单个 transform 必须直接赋值而不能包进 `TransformGroup`，否则运行时类型被换掉，`((TranslateTransform)x.RenderTransform).X` 这类嵌套路径断掉（同段 `// 单个 transform 直接赋值…`）。其余手写重载是泛型 `Property<TValue>` 的等价别名。

`System.Windows.Point/Size/Color` 与 Core 注册的 `System.Drawing.Point/Size/Color` 同名不同型，WPF 采样器因此放在 `VeloxDev.Adapters.NativeSamplers` 命名空间（`Samplers/PointSampler.cs` 的 namespace），避免与 `VeloxDev.TransitionSystem.NativeSamplers` 撞名；改 WPF 采样器时不要 `using VeloxDev.TransitionSystem.NativeSamplers;`。

---

## 二、平台硬限制与由此产生的做法

### 2.1 有 dispatcher：存活问它，不自己记

`PostCore` 拿不到 `Dispatcher` 或 `dispatcher.HasShutdownStarted` 时返回 `false`，否则 `InvokeAsync(action, priority)` 并返回 `true`（`UIThreadInspector.cs` 的 `PostCore`）。这不是"记一个存活标志"而是问平台；`IsAlive` 保持基类默认（恒真）。`ThreadFor` 依次取 `target is DispatcherObject` 的 `Dispatcher`、`Application.Current?.Dispatcher`、`Dispatcher.FromThread(Thread.CurrentThread)`；整段 `try/catch` 异常时返回 `ThreadRef.None`（`ThreadFor`），`None` 只让这个目标失去 pacer。`IsCurrentThread` 用 `dispatcher.CheckAccess()`。

### 2.2 pacer：有呈现源走渲染帧，无呈现源投 `Render`

`CreateFramePacer` 先取 `affinity.ThreadFor(target)` 的 `Dispatcher`（不要用 `Application.Current.Dispatcher` 代替）。`WpfHostFrameDriver.IsRenderHostActive(dispatcher)` 在 UI 线程且 `PresentationSource.CurrentSources` 非空时为真，此时构造 `new HostFramePacer(new WpfHostFrameDriver(dispatcher))`，构造抛异常时退回定时 pacer；没有呈现源（含 headless 测试）时返回 `DispatcherFramePacer`：只实现 `TryPost`，`HasShutdownStarted || HasShutdownFinished` 返回 `false`，否则 `dispatcher.InvokeAsync(action, DispatcherPriority.Render)` 后返回 `true`。等待与过期投递过滤在 Core 的 `DispatchedFramePacer` 里，不用 `DispatcherTimer`（受 Windows 约 15.6ms 调度粒度限制）。

`WpfHostFrameDriver` 订阅 `CompositionTarget.Rendering`（`EventHandler`），每次 `Attach` 缓存一个处理器并只订阅一次；`Attach` 要求在其 `Dispatcher` 线程、调度器未关闭且未挂接，否则抛 `InvalidOperationException`；`Detach` 幂等，先清回调再退订，非 UI 线程调用时用 `BeginInvoke` 把退订投回 UI 线程。公开驱动可直接交给 `TickManager.SetFrameDriver(driver)`。`PresentationSource.CurrentSources` 是非泛型 `IEnumerable`（没有 `Count`），检测按项枚举。

### 2.3 声明面

泛型 `Property<TValue>` 覆盖绝大多数声明；只有上面的 `ICollection<Transform>` 与 `DropShadowEffect?` 有专门签名。`DropShadowEffect?` 重载是「编译期已知是阴影」的最短写法，但**不是**动画声明为 `Effect` 的属性所必需的路径 —— 声明成 `Effect` 时由注册的 `typeof(Effect)` 键服务（见 §四·5）。

---

## 三、与其它六家的刻意背离

1. **`TransitionScheduler` 是非泛型空壳（`TransitionScheduler.cs`）** —— 只有 Avalonia 与 WinUI 用 `TransitionScheduler<TTarget>`；泛型那两家代码里没写理由。
2. **与 Avalonia 是仅有的两家会与 Core 撞名的适配器** —— `System.Windows.Point/Size/Color`（Avalonia 为 `Avalonia.Point/Size/Color`）与 Core 的 `System.Drawing` 三兄弟同名，两家都把采样器放在 `VeloxDev.Adapters.NativeSamplers`；其它平台的平台类型与 `System.Drawing` 不同名（理由见 §一）。

---

## 四、坑（带依据）

1. **每个采样器的端点必须返回调用方给的 `start`/`end` 本身，不能返回 scratch。** `Samplers/TransformSampler.cs` 的 `t == 0d` / `t == 1d` 短路是标准形态；scratch 复用前有 `wt.GetType() != startT.GetType()` 类型守卫（`InsertFrame`）。删掉后嵌套路径（`((TranslateTransform)x.RenderTransform).X`）会拿到换过类型的对象而不报错。

2. **`Samplers/BrushSampler.cs` 的交叉淡化路径把 `blend` 夹到 `[0,1]`**（`BlendScratch.Redraw` 里的 `t <= 0d ? 0d : (t >= 1d ? 1d : t)`）—— 它把两个端点各画一次到同一张复用的 `RenderTargetBitmap` 上再叠不透明度（`BlendScratch._target`、`_visual` 与两次 `PushOpacity`），交叉淡化表达不了 overshoot。⇒ 这家上给 `Brush` 配 overshoot 缓动不会过冲。位图/`DrawingVisual`/`ImageBrush` 都按属性复用。

3. **`CornerRadius` 用原始 `t` 逐角插值，没有共享的 `BoundedProgress`**（`Samplers/CornerRadiusSampler.cs` 的 `InsertFrame`）；`Size`/`Rect` 反过来对 W/H 用**同一个** `BoundedProgress(t, 0d, double.PositiveInfinity)`（`Samplers/SizeSampler.cs`、`Samplers/RectSampler.cs`），位置不夹。按各类型语义定，不是统一规则。

4. **注册基类型就是承诺整个家族。** WPF 注册的是 `typeof(Brush)` / `typeof(Transform)` 这种基类型（`Interpolator.cs` 的静态构造），梯度 Brush、`TransformGroup` 都会进来；`TransformSampler` 里 `CloneTransform`/`MutateInPlace` 的穷举 switch 与 `TransformGroup` 分支是为此付的代价。再注册 `typeof(SolidColorBrush)` 之类的具体类型只是让精确命中更早，不改变语义。

5. **声明成 `Effect`（抽象基类）的属性要注册基类型 `typeof(Effect)`。** 查找只向上走（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `TryGetInterpolator`）；只注册 `DropShadowEffect` 时，`Effect` 的基类链上没有键，引用类型路径在 `Execute` 被 `RejectUnsampleablePaths` 拒绝（直接驱动 `Prepare` 时 `Unsampled` 跳过）。注册 `typeof(Effect)` 后必须服务整个家族：
   - 真 demo 的 DP 是 `ShadowProperty` 注册为 `typeof(Effect)`、属性是 `public Effect? Shadow`（`Examples/Transition/WPF/Demo/SamplerSubject.cs`）；纯数据表的 `Target.Shadow` 同样是 `Effect`（`Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs`）。
   - `Samplers/DropShadowEffectSampler.cs` 的兜底分支是 `property.SetValue(target, t >= 0.5d ? end : start)` —— 两端不是同一类具体效果（例如 `BlurEffect`）时交出调用方给的实例，不凭空造替身。
   - `SamplerKeyTests.ASamplerRegisteredForABaseType_HandsBackTheFamilyItWasGiven` 用 `Assert.AreSame` 证明交出的不是替身；`WpfEntries.cs` 的 `EffectEquivalent` 条目由 `SamplerKeyTests.EveryEntry_ValueTypeResolvesToTheSamplerItNames` 核。

6. **WPF 的 `TransformSampler` 没有 `IsKnownTransform` 门禁，但未知子类在快路径上会静默不动。** `CloneTransform` 对名单外类型回退 `(Transform)source.Clone()`（`Samplers/TransformSampler.cs`），`MutateInPlace` 的 `switch` 没有对应分支 —— 同类型的自定义 `Transform` 子类进入快路径后，每帧写回一个未改动的克隆。

7. **测试表没有逃逸口，且同名采样器要按程序集反射取。** WPF 采样器全部能在 `Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs` 的纯数据进程里造出端点，没有条目在 `Src/Test/Functional/AutoTest/Samplers/UnreachableSamplers.cs`；漏一行 `WpfEntries.cs` 就是 `SamplerCoverageTests.EveryShippedSampler_IsAccountedFor` 红。`WpfEntries.cs` 对同名采样器用 `SamplerAssembly.GetType("VeloxDev.Adapters.NativeSamplers." + name)`（`CrossAdapter`），因为七个适配器把同名采样器放在同一命名空间，直接写类型名在同引两家的测试工程里会 CS0433；同时用显式 `using X = System.Windows...` 把 `Brush`/`Point`/`Rect` 等钉在 WPF 一侧。新接一家的同名同命名空间采样器要付这份成本。
