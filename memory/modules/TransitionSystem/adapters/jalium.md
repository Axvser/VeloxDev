# TransitionSystem — Jalium

> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。
> 代码：`Src/Adapters/VeloxDev.Jalium/TransitionSystem/`；下文裸文件名相对该目录，引用 Core 或别家写全路径。

---

## 一、这家必须实现什么，为什么是这些

`TPriorityCore` 填 `DispatcherPriority`（`TransitionScheduler.cs`，非泛型）。牵动与 WPF 同形的几处：`CreateScheduler` 判 `effect is ITransitionEffect<DispatcherPriority>` 后 `FindOrCreate`（`Interpolator.cs`）；`UIThreadInspector` 覆写 `InternalPriority = Send`；解释器建 `DispatcherFramePacer : DispatchedFramePacer`；`TransitionEffect.Priority = Render`（`TransitionEffect.cs`）。`CreateScheduler` 属 DynamicTheme 轴，在本家休眠：唯一调用者是 `Src/Core/VeloxDev.Core/DynamicTheme/ThemeManager.cs` 的 `RunSwitch`，仓库内没有任何 Jalium 调用 `SetPlatformInterpolator`、`Examples/Theme/` 下也没有 Jalium。

| 类 | 这家的内容 |
|---|---|
| `UIThreadInspector` | `ThreadFor` 四级链、`IsCurrentThread`、`InternalPriority`、`PostCore`（`UIThreadInspector.cs`） |
| `TransitionInterpreter` | `CreateFramePacer`：有窗口时建 `HostFramePacer(new JaliumHostFrameDriver(dispatcher))`，否则建私有 `DispatcherFramePacer`（`TransitionInterpreter.cs`） |
| `JaliumHostFrameDriver` | 公开 sealed `ITickFrameDriver`，订阅 `CompositionTarget.Rendering`；缓存 `EventHandler`、`Detach` 幂等（`JaliumHostFrameDriver.cs`） |
| `Interpolator` | 静态构造注册采样器 + `CreateScheduler`（`Interpolator.cs`） |
| `State` / `TransitionEffect` / `TransitionEffects` / `TransitionScheduler` | 与 WPF 同形的薄壳；差异集中在采样器面与 `Property` 重载面 |

采样面（`Interpolator.cs` 的静态构造）：`Point`、`Rect`、`Thickness`、`CornerRadius`、`Size`、`Color`、`Brush`、`SolidColorBrush`、`Transform`、`Jalium.UI.Media.Media3D.Transform3D`。`Jalium.UI.Vector` 与 `Jalium.UI.Media.Media3D.Vector3D` 反射存在（后者在 `Src/Test/Functional/AutoTest/Samplers/JaliumEntries.cs` 顶部有 `using` 别名）但没有注册采样器，也没有对应文件 —— 这些类型的属性不可动画，是缺口而非平台限制。`Jalium.UI.Media.Media3D.Transform3D` 是一个聚合类型（WPF 的 `Point3D` + `Vector3D` 在这里合成一个），`Transform3DSampler.cs` 的 `RotateTransform3D` 轴守卫 + `Matrix3D` 回退为它服务。

`Transition.cs` 有泛型 `Property<TValue>` 与一批手写重载（`Brush`、`Transform` 的 `ICollection`、`Transform3D`、`Point`、`Rect`、`Thickness`、`CornerRadius`、`Size`、`Color`、`int`、`double`、`float`）。手写重载里只有 `Property(Expression<Func<T, Transform?>>, ICollection<Transform>)` 有泛型表达不了的语义：单个 transform 直接赋值、不包 `TransformGroup`（理由见 `wpf.md`）。`decimal` 没有重载（泛型 `Property<TValue>` 仍能写，运行时静默跳过采样，见 `../extension.md` §二·2b）。

---

## 二、平台硬限制与由此产生的做法

### 2.1 `Rect` / `Size` 构造器在负尺寸上抛 `ArgumentException`（IL 级已验）

`Jalium.UI.Rect(double x, double y, double width, double height)` 的 IL 在 `width < 0` **或** `height < 0` 时 `newobj ArgumentException` + `throw`；`Jalium.UI.Size(double width, double height)` 同形。**负的 `x`/`y` 不抛** —— IL 只检查第三、第四个参数。

由此产生的做法（`Samplers/RectSampler.cs`、`Samplers/SizeSampler.cs`）：

- 宽高共享**同一个** `BoundedProgress(t, 0d, double.PositiveInfinity)`（0 处停住，不拦过冲；共用则过冲不会扭斜形状）。
- `Rect` 的位置（`x`/`y`）仍按原始 `t` 外推（`r1.X + (r2.X - r1.X) * t`），因为 `x`/`y` 可为负；`Size` 没有位置。
- 缓动时间越界时如果不夹，整帧会抛 —— 这是过冲里唯一会抛的一格。

**同族里只有这两个有这条限制**（同一轮 IL 检查）：`CornerRadius`、`Thickness`、`Point`、`Color` 的构造器都不抛 ⇒ 它们的采样器逐分量按原始 `t` 线性外推，没有 `BoundedProgress`（`Samplers/CornerRadiusSampler.cs`、`ThicknessSampler.cs`、`PointSampler.cs`）。`Src/Test/Functional/AutoTest/Samplers/JaliumEntries.cs` 里 `Rect`/`Size`/`Brush`/`Color` 判 `Saturate`，`CornerRadius`/`Point` 判 `Extrapolate`，与各文件注释一致。

### 2.2 `Color` 的三通道在 0..255 停住，Alpha 自成一界

`Samplers/ColorSampler.cs` 的 `InsertFrame`：R/G/B 共享一个 `BoundedProgress(t, 0, 255)`（过冲不偏色），再经饱和的 `Channel()` 落到 `byte`；不透明度是独立的 0..1 通道，在两端饱和。构造器本身不抛（IL 已验），夹的是 `byte` 的表示范围。

### 2.3 画刷的位图交叉淡出做不到 —— 渲染层限制

`Samplers/BrushSampler.cs` 的注释记着实测：两条交叉淡出路都不成立 ——

- 渲染进 `RenderTargetBitmap` 再包 `ImageBrush`：绘制上下文是个桩，只认 `SolidColorBrush`（渐变什么都不画，`PushOpacity` 与 `DrawImage` 是占位实现，位图全空）；
- 画成 `DrawingBrush` 交给屏幕渲染器合成：整块不画（实测中间帧 0/9800 像素有内容）。

⇒ 两端不可比（非实心↔非实心）时结果混成代表性纯色；这是能画出东西的路。两条失败实现不在代码里（只剩注释），成因无法从代码复核，只能采信注释与那两个数字。

### 2.4 有 dispatcher：存活问它，ThreadFor 多一级兜底

- `UIThreadInspector.cs` 的 `ThreadFor` 是四级链：`target is DispatcherObject` → `Application.Current?.Dispatcher` → `Dispatcher.FromThread(Thread.CurrentThread)` → `Dispatcher.MainDispatcher`（WPF 只兜到 `FromThread`）。整段 `try/catch`，异常返回 `ThreadRef.None`（只让该目标失去 pacer，不抛）。
- `PostCore` 先看 `dispatcher.HasShutdownStarted` 再 `dispatcher.BeginInvoke(priority, action)`（`UIThreadInspector.cs` 的 `PostCore`），与 WPF 同一份守卫；不接线 `Lifetime`、不覆写 `IsAlive`，所以 `CanSetValue()` 恒真，存活判据是 `HasShutdownStarted`。入队用 `BeginInvoke(priority, action)`（WPF/Avalonia 用 `InvokeAsync(action, priority)`；Jalium 的 `Dispatcher` 两套都有，反射 `Jalium.UI.Managed` 可证，语义相同）。
- `TransitionInterpreter.cs` 的 `DispatcherFramePacer` 只实现 `TryPost`：`HasShutdownStarted` 返回 false，否则 `dispatcher.BeginInvoke(DispatcherPriority.Render, action)` 并返回 true；等待由 Core 的 `DispatchedFramePacer` 负责。

### 2.5 pacer：有窗口走渲染帧，无窗口走 `DispatchedFramePacer`

`CreateFramePacer` 取 `affinity.ThreadFor(target)` 的 `Dispatcher`；`JaliumHostFrameDriver.IsRenderHostActive(dispatcher)` 在 UI 线程且 `Jalium.UI.Application.Current.Windows.Count > 0` 时为真，此时返回 `new HostFramePacer(new JaliumHostFrameDriver(dispatcher))`（挂接失败退回定时 pacer）；没有窗口时（含 headless pacer 测试）返回 `DispatcherFramePacer`。`JaliumHostFrameDriver` 订阅 `Jalium.UI.Media.CompositionTarget.Rendering`（`System.EventHandler`，订阅即激活 Jalium 的帧定时器），每次 `Attach` 缓存一个处理器并只订阅一次；`Attach` 要求在其 `Dispatcher` 线程、调度器未关闭且未挂接，否则抛 `InvalidOperationException`；`Detach` 幂等、先清回调，非 UI 线程时用 `BeginInvoke(DispatcherPriority.Send, ...)` 退订。公开驱动可直接交给 `TickManager.SetFrameDriver(driver)`。

### 2.6 单目标 `net10.0`

`VeloxDev.Jalium.csproj` 的 `TargetFramework` 是 `net10.0`，没有 `-windows` / `-android` 后缀，所以引用跨平台最低包 `Jalium.UI.Controls`（`Jalium.UI.Desktop` 是 Windows 专用），这家同时服务 Windows / Linux / Android 消费者（注释写在 csproj 与那条 `PackageReference` 处）。

---

## 三、与其它六家的刻意背离

1. **注册表是七家里只有这家的「同族双注册」，且注释与查找规则不符。** `typeof(Brush)` 与 `typeof(SolidColorBrush)` 都指向 `BrushSampler`（`Interpolator.cs` 的静态构造）。注释说「Exact-type lookup: register BOTH Brush and SolidColorBrush so brush properties declared as either type animate」—— 这与 Core 查找规则不符：查找是精确 → 基类由近及远 → 接口按名字序（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 的 `TryGetInterpolator`），而 `SolidColorBrush : Brush`（反射可证），只留 `typeof(Brush)` 那行同样命中 `SolidColorBrush`。第二行冗余但无害（两个 key 指向同一实例）。
2. **`Property` 手写重载比别家少**：别的家把 `System.Drawing` / `System.Numerics` 全铺了一遍；这里靠泛型 `Property<TValue>` 覆盖，签名里显式写类型即可，实际只是声明风格差异（§一）。
3. **三维面换成一个聚合类型 `Transform3D`**：WPF 是 `Point3D` + `Vector3D` 两个类型；两家三维动画的声明面不同形，`Transform3DSampler` 为聚合类型的轴/矩阵付代价（§一）。

---

## 四、坑（带依据）

1. **端点短路与 scratch 类型守卫不能删。** `Samplers/TransformSampler.cs` 的 `t == 0d` / `t == 1d` 直接返回调用方给的 `start`/`end` 本身，复用 scratch 前有 `wt.GetType() != startT.GetType()`（`InsertFrame`）。删掉后嵌套路径（`((TranslateTransform)x.RenderTransform).X`）会拿到换过类型的对象，不报错。
2. **`RectSampler` / `SizeSampler` 的 `BoundedProgress(t, 0, +∞)` 是 §二.1 的平台补偿。** 换成 `Clamp01` 之类会同时改掉上界（`+∞` → 1，过冲被夹，而这两个采样器本就该允许过冲）与位置的外推方式。
3. **`BrushSampler` 的第三条路（复用 scratch `SolidColorBrush` 写 `Color`/`Opacity`）是兜底，不要优化回交叉淡出** —— 见 §二.3 的实测数字；`InterpolateColor` 同样用 `BoundedProgress(t, 0, 255)` + 饱和 `Channel()`。
4. **`ColorSampler` 的 `BoundedProgress(t, 0, 255)` 与饱和 `Channel()` 成对出现**，删一个另一个就不够；`BrushSampler` 同款。
5. **`TransformSampler` 有 `IsKnownTransform` 门禁**：只有名单上的变换走快路径，`CloneTransform` 对未知类型抛 `InvalidOperationException`（`Samplers/TransformSampler.cs`）；自定义 `Transform` 子类走矩阵路径（端点两帧仍写回调用方实例）。把类型加进名单必须同时补 `CloneTransform` 与 `MutateInPlace`。
6. **测试表没有逃逸口。** Jalium 采样器全部能在纯数据进程造出端点（`Src/Test/Functional/AutoTest/Samplers/JaliumEntries.cs`），没有一条在 `Src/Test/Functional/AutoTest/Samplers/UnreachableSamplers.cs`；漏一行 `JaliumEntries.cs` 就是 `SamplerCoverageTests.EveryShippedSampler_IsAccountedFor` 红。`JaliumEntries.cs` 顶部用一长串 `using X = Jalium.UI...` 别名把类型钉死，因为七个适配器共享 `VeloxDev.Adapters.NativeSamplers` 命名空间与类名，而桌面 SDK 隐式 `using` 的 `System.Drawing`/`System.Windows.Media*` 在 `Point`/`Rect`/`Size`/`Thickness`/`CornerRadius`/`Color`/`Brush`/`Transform` 上大量同名；同时引用 Jalium 与别家的项目都要付这份成本。
7. **`Transform3DSampler` 的 `RotateTransform3D` 分支有轴守卫 + `Matrix3D` 回退**（`Samplers/Transform3DSampler.cs`）。聚合类型的轴/角度形状与 WPF 不同，改三维插值时不要照搬 WPF 的 `LerpAngle` 形状。
