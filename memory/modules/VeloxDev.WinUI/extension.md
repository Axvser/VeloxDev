# VeloxDev.WinUI — 扩展

> 三条轴在本项目里互不引用：改 WorkflowSystem 的挂载不碰 TransitionSystem 的注册表；改 csproj 同时影响三条轴。
> 契约本身（成员、`FindOrCreate`、角色与 `PART_*`）在 `memory/modules/WorkflowSystem/extension.md` 与 `memory/modules/TransitionSystem/extension.md`；平台差异见 `memory/modules/WorkflowSystem/adapters/winui.md`、`memory/modules/TransitionSystem/adapters/winui.md` 与 `memory/modules/DynamicTheme/architecture.md`。

---

## 一、加一个可动画的 WinUI 类型（采样器）

### 采样器步骤

1. **写类**：`TransitionSystem/Samplers/<名字>Sampler.cs`，命名空间 `VeloxDev.Adapters.NativeSamplers`（见 `Samplers/PointSampler.cs`）。形状照 `PointSampler.cs`：实现 `ISampler` 的 `NormalizeStart` / `NormalizeEnd` / `InsertFrame`；相关 `using` 由 `GlobalUsings.cs` 的 `global using VeloxDev.TransitionSystem.Abstractions;` 提供。
2. **注册**：在 `TransitionSystem/Interpolator.cs` 静态构造函数加 `RegisterInterpolator(typeof(你要动画的类型), new <名字>Sampler());`。这张表是注册点；`RegisterInterpolator` 后写覆盖同名键。
3. **登记到闭式解套件**（产出值是普通值的采样器）：`Src/Test/Functional/AutoTest/Samplers/WinUiEntries.cs` 加一条 `SamplerEntry`，并在同文件私有 `Target` 类上补属性让 `Write` 有真实目标。
4. **登记到验收表**（产出值是 WinRT `DependencyObject` 的采样器）：`Src/Test/Functional/AutoTest/Conformance/WinUiConformance.cs` 的 `All` 加一条，由真实 demo 的驱动验证（`Samplers/UnreachableSamplers.cs` 的 `Entry` 名单配合）。
5. **跑验证线**：`Src/Test/Functional/AutoTest/Samplers/VeloxDev.SamplerTest.csproj`（`SamplerCoverageTests` + `SamplerConformanceTests`）与 `Src/Test/Functional/AutoTest/` 的 `Conformance/WinUiConformance.cs`、`LoadMode/WinUiLoadMode.cs`、`Drivers/WinUIDemoDriver.cs`。

### 联动清单（漏一处的后果）

| 位置 | 漏掉的后果 |
|---|---|
| `Interpolator.cs` 静态构造函数 | **静默**：类型走不到动画路径，`Transition<T>` 不报错，只是值突变 |
| `WinUiEntries.cs` | **响亮**：`SamplerCoverageTests.EveryShippedSampler_IsAccountedFor` 失败；反查按类型名在 `typeof(ProjectionSampler).Assembly`（`WinUiEntries.SamplerAssembly`）里找（`SamplerAssembly.GetType($"VeloxDev.Adapters.NativeSamplers.{samplerName}", throwOnError: true)`） |
| `VeloxDev.SamplerTest.csproj` 指向 `VeloxDev.WinUI` 的 `ProjectReference` | **响亮**：`SamplerCoverageTests.EveryAdapterAssembly_IsLoadedSoItsSamplersAreCounted` 失败，消息指向该 csproj |
| `WinUiConformance.cs` + demo 探针 | **响亮**：`EveryUnreachableSampler_IsCoveredByTheAcceptanceTables` 失败 |

### 采样器捷径

- ❌ **不注册，指望 `Transition<T>` 按类型找**。没有反射兜底；`Interpolator` 静态构造是注册表。
- ❌ **注册基类型却没处理这一族每个子类**。`Interpolator.cs` 静态构造注册 `typeof(Projection)`（不是 `PlaneProjection`），`ProjectionSampler` 的 `Normalize` 对非 `PlaneProjection` 输入返回默认 `PlaneProjection`，`InsertFrame` 无条件写回——`Matrix3x4Projection` 等会被当单位变换吃掉并写回错误类型。其余 `Brush` / `Transform` 也按基类登记，需在采样器内处理子类型差异；具体类型也各有采样器。
- ❌ **把产物是 WinRT `DependencyObject` 的采样器写进闭式解套件**。纯数据进程里 `new SolidColorBrush()` 是 `REGDB_E_CLASSNOTREG`（`Samplers/UnreachableSamplers.cs` remarks）；当前 `BrushSampler` / `ProjectionSampler` / `TransformSampler` 在 `UnreachableSamplers` + 真 demo 验收表，不在 `WinUiEntries`。判断依据：产物能否在无 XAML 运行时的进程里构造。
- ❌ **采样器构造参数约定乱来**。多数采样器无参构造（`SamplerEntry.cs` remarks 默认走无参构造，`Create` 回退到 `Activator.CreateInstance(SamplerType)`）；端点烘进构造的采样器在 `SamplerEntry` 里自行 `new`。

---

## 二、加一个主题值转换器

### 转换器步骤

1. 在 `DynamicTheme/ThemeValueConverters.cs`（或本模块任何文件）写类，**命名空间必须是 `VeloxDev.DynamicTheme`**（该文件的 `namespace`），实现 `IThemeValueConverter`。
2. **没有第二步。** 转换器没有宿主注册调用——消费方在代码里用 `[ThemeConfig<YourConverter, TThemeA, TThemeB>(nameof(Prop), [..], [..])]` 点名（仓内用法样例：`Examples/Theme/Avalonia/Demo/ThemeTile.cs`、`Examples/Theme/WPF/Demo/ThemeTile.cs`），生成器把类型名写进生成代码，运行期由 `System.Activator.CreateInstance` 激活（`Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `convertExpr`）。转换器只需是**有公开无参构造的 `class`**。

### 转换器捷径

- ❌ **调 `ThemeCache.RegisterConverter(...)` 注册**。该 API 不存在；转换器只由生成器按 `[ThemeConfig<>]` 写死类型名，没有运行期注册入口。
- ⚠ **短文名在本命名空间解析到本项目转换器**：`BrushConverter.Convert` 两处 `new ColorConverter()` 指向本文件 `ColorConverter`（解析颜色后包成 `SolidColorBrush`）。WinUI 侧没有实现 `IThemeValueConverter` 的平台自带转换器；WPF 那条「必须全限定平台转换器」的坑在这里不适用（模块内无 `Microsoft.UI.Xaml.Media.BrushConverter` 引用）。
- ⚠ **`ThemeResourceLookup` 的 `Application.Current` 有守卫**：`ThemeValueConverters.cs` 的 `Application.Current?.Resources` 后紧跟 `resources is null` 检查；模块内另一处 `Application.Current` 在 `ViewHosting/ViewFactory.cs`，同样有 `is not null`。找不到资源返回 `false`（不抛），`ObjectConverter` 于是返回 null；无 `Application` 的进程表现为静默 null。查找是递归的：`TryFindInDictionary` 依次查字典自身、`ThemeDictionaries`、`MergedDictionaries`，浅/深色值放在 `ThemeDictionaries` 也能找到。
- ⚠ **本文件的 `catch` 吞异常**：`DoubleConverter` / `PointConverter` / `ThicknessConverter` / `CornerRadiusConverter` / `ColorConverter` / `BrushConverter` / `ObjectConverter` 的失败路径返回 `null`（空 `catch { }` 或 `catch { return null; }`），与 DynamicTheme「异常不逃逸」一致。
- ⚠ **本模块转换器在仓内没有消费方**：`Examples/Theme/` 下是 Avalonia 与 WPF 两套。验证 WinUI 主题切换要自建宿主并按第 2 步写 `[ThemeConfig<>]`。

---

## 三、加一个附着行为 / 改一个角色的挂载

### 附着行为步骤

1. **定宿主类型门槛**：现成四档是 `UserControl`（画布宿主、插槽布局）、`UIElement`（节点拖拽、画布变换值载体）、`Control`（插槽连接）、`Panel`（视图池）。门槛是 `OnIsEnabledChanged` 第一句 `if (d is not X …) return;`（如 `WorkflowNodeDragBehavior` 的 `d is not UIElement`）。选宽会在不相干元素上挂处理器，选窄静默不工作，两者都不报错。
2. **状态**：有状态行为用私有附着 DP `StateProperty`（`WorkflowSurfaceBehavior` / `WorkflowNodeDragBehavior` / `WorkflowSlotLayoutBehavior`），`Detach` 里 `ClearValue(StateProperty)`；无状态或跨元素注册的用 `ConditionalWeakTable`（`ViewPool.Systems`、`WorkflowEvents.Attachments`），由 `Unloaded`/`Detach` 清理。
3. **`OnIsEnabledChanged`**：有 `Attach`/`Detach` 的行为在 `Attach` 首行调 `Detach`（`WorkflowSurfaceBehavior.Attach`），重复置 `True` 不叠加订阅；`WorkflowSlotConnectionBehavior` 直接在处理器里 `-=` 后按新值 `+=`。
4. **选名字解析机制**：见下表。
5. **外部订阅有归属**：表面部件用 `SurfacePartBinding` / `ReleaseParts` / `UnhookWheel` / `UnwireLinkMenu`；插槽布局用 Core `SlotLayoutPipelineCore` + `Detach` 里的 `DetachCoordinateHost`、`ReleaseEnumeratorChanges`、`Pipeline.Stop()`；小地图用 `Loaded`/`Unloaded` 设/清 `pipeline.Tree` 并退 `SizeChanged`；模型事件用 `WorkflowEvents`（不要自己接 sink）。
6. **宿主 XAML 用 `using:`**：`xmlns:behaviors="using:VeloxDev.WorkflowSystem.AttachedBehaviors"`（`Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/TreeView.xaml`）；不要写 `clr-namespace:…;assembly=…`。
7. **模型事件别自己接**：绑 `WorkflowEvents.Node` / `.Slot` / `.Tree`（`WorkflowEvents.cs`）；转发由 Core `WorkflowEventRelay` 做，订阅跟随 `DataContext` 与 `DataContextChanged`。
8. **同步七家**：附着属性名、`PART_*` 约定、七角色职责表是七家共用契约；契约表在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3，面向用户一侧在 `skills/veloxdev-create-workflow/references/practices/view-layer.md`。

### 名字解析：三种范围

| 你要找的东西 | 该用 | 成员 / 机制 |
|---|---|---|
| 目标在**当前模板自己的** `x:Name` 域（插槽） | `FindName` | `WinUiSlotPartLocator.FindNamedSlot` → `owner.FindName(name)`（`WorkflowSlotLayoutBehavior.cs`） |
| `ItemsControl` 枚举出来的插槽 | `FindName` 取 `ItemsControl` → `ContainerFromIndex` → 视觉树下钻 `DataContext is ISlotComponent` | `WinUiSlotPartLocator.FindEnumeratedSlots`；容器/尺寸未就绪时 `ScheduleRetry` |
| 目标在**祖先链**（坐标宿） | 自身 + 祖先逐个比 `.Name` | `ResolveNamedHost`（`WorkflowSlotLayoutBehavior` 与 `WorkflowNodeDragBehavior` 同名方法）；未配名字时按 `CoordinateHostType` 或 `Canvas` 找祖先 |
| 表面部件（`ScrollViewerName` 等） | 宿主 `UserControl.FindName` | `WorkflowSurfaceBehavior.ResolveNamed<T>`；名称缓存于 `SurfaceState.LastPartNames` |

判据：`FindName` 受名称域限制；`.Name` 遍历往上；枚举插槽的名字在 item template 内，宿主名称域不可达。三者的失败都静默（null），模板变更后靠 `Loaded` / `DataContextChanged` / `Refresh` 重新解析。

### 附着行为捷径

- ❌ **给新行为也用 `FindName` 找祖先**（或反之）。编译过，运行时没有缩放/小地图/锚点不更新。
- ❌ **把开关默认值写成 `true`**。各布尔开关（`IsEnabled` + `ZoomEnabled`）默认 `false` 是刻意的（`WorkflowSurfaceBehavior` 的 DP 注册）。
- ❌ **以为名字解析失败会抛**。`FindName` 返回 null 就退化成无该能力；修改模板后在 `Loaded` / `DataContextChanged` 或显式 `Refresh` 时重解析。
- ❌ **在 `Refresh` / `RefreshScrollFeedback` 里加昂贵操作**。滚动中间帧只跑 `RefreshScrollFeedback`（`ApplyLayout(pushParts:false)` + `UpdateVisibleRegion`），落地帧跑 `RefreshCore(resolveParts:false)`；`ResolveNamedControls` 在名字未变时短路，`SurfacePartBinding` 只在实例变化时重订。不要在那里加锁、分配或 `UpdateLayout()`。
- ❌ **把 `WorkflowCanvasTransformBehavior` 当画布变换实现改**。它只有 DP 与空回调；真相是 `ApplyLayout` 写 `state.Canvas.Translation`（合成平移）并同步写同一枚 `TranslateTransform` 到宿主附着属性。注释说子视图绑 `RenderTransform` 与代码不符（`memory/modules/WorkflowSystem/adapters/winui.md` §四·P1）；给模板补 `RenderTransform` 绑定会与 `Canvas.Translation` 叠加成双倍位移。槽位解析在 `WinUiSlotPartLocator.CoordinateSpace` 声明 `CanvasLocal`（Core 走 `SlotAnchorFromCanvasLocal`），改坐标空间要同步 Core 的锚点数学与视图变换。
- ❌ **把 `GridDecoratorName` 指到小地图**。小地图 `RulerBand => 0`，虚拟化 inset 变成 0（标尺带下节点被提前裁掉）；`MinimapOverlayName` 与 `GridDecoratorName` 各自解析。

---

## 四、改平台级的宿主 / 解释器 / 优先级

三处实参：

| 位置 | 内容 |
|---|---|
| `TransitionSystem/Transition.cs` 的 `Transition<T>` 基类列表 | `Transition<T> : TransitionCore<T, State, TransitionEffect, Interpolator, UIThreadInspector, TransitionInterpreter, DispatcherQueuePriority>` |
| `TransitionSystem/TransitionScheduler.cs` 的 `TransitionScheduler<TTarget>` | `TransitionScheduler<TTarget> : TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, DispatcherQueuePriority>`（`TTarget` 未被使用，无构造点） |
| `TransitionSystem/Interpolator.cs` 的 `CreateScheduler` | `effect is ITransitionEffect<DispatcherQueuePriority>` 与 `FindOrCreate` 的类型实参 |

`Transition<T>` 与 `CreateScheduler` 必须是同一组实参；不匹配时 `CreateScheduler` 走 `null` 分支——动画不跑且不抛；`effect is ITransitionEffect<TPriority>` 只认优先级类型，传别家 `TransitionEffect` 会走这条静默路径。

### 平台实参捷径

- ❌ **「修好」`UIThreadInspector.PostCore` 的 `Lifetime.SetAlive(accepted)`**。它是双向的：拒绝说明应用在退出，接纳说明还活着；Core 侧 `ApplicationState.SetAlive` remarks 点名 WinUI。改成只置 false 会让一次瞬时拒绝令整个进程的动画永久停摆且不记录。消费链：`TransitionHostBase.Lifetime/IsAlive` → `SamplerSet.CanSetValue`（每次写属性）。
- ❌ **给 `UIThreadInspector` 加更可靠的静态初始化**。它已有 `QueueFor(target)`（target 自己的队列优先）、`EnsureQueue()`（懒捕获 CompareExchange）、`CaptureUIThread()`（宿主主动交，非 UI 线程抛 `InvalidOperationException`）。WinUI 侧文件内无调用者，`DependencyObject` 目标是常态。
- ❌ **拿 `new TransitionScheduler<T>()` 当调度器**。手建实例不参与 `MutualSchedulers` 归档；按 target 找回 run 的 `Transition.Exit` / `Pause` / `Seek` 走 `CollectSchedulers`，手建实例不会被停/定位。用 `Interpolator.CreateScheduler` 的 `FindOrCreate`。
- ⚠ **`State : StateCore`、`Transition : TransitionCore` 是空壳**（`TransitionSystem/State.cs`、`Transition.cs`）。加状态字段放这里，别改 Core。

---

## 五、改 csproj / 加 TFM 的联动

| 改这里 | 必须同步 |
|---|---|
| `VeloxDev.WinUI.csproj` 的 `TargetFrameworks` | 各 WinUI demo 的 `SetTargetFramework`（`Examples/Workflow/WinUI Trimmed/Demo/Demo.csproj`、`Examples/Transition/WinUI/Demo/Demo.csproj`、`Examples/Workflow/WinUI/Demo/Demo.csproj`）与 `Src/Test/Functional/AutoTest/Drivers/WinUIDemoDriver.cs` 的启动路径（经 `AtConfig.DemoExecutable` 写死 `Examples\Transition\WinUI\Demo\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Demo.exe`） |
| `RuntimeIdentifier`（默认 `win-x64`）/ `RuntimeIdentifiers` | 产物路径带 rid；`WinUIDemoDriver` 的启动路径整条含配置/TFM/RID，改任一段都会指向不存在的 exe |
| `PackageReference Microsoft.WindowsAppSDK` | demo 侧的 WindowsAppSDK 比适配器新，两者同进程并存；升级前核对两侧 csproj 版本 |
| `VeloxDev.Core` 的 Debug/Release 双轨（`ProjectReference` / `PackageReference`） | 两条互斥；Release 用 csproj 中的包版本 |
| 采样器引用（`Src/Test/Functional/AutoTest/Samplers/VeloxDev.SamplerTest.csproj` 里指向 `VeloxDev.WinUI` 的 `ProjectReference`） | 摘掉会让 `EveryAdapterAssembly_IsLoadedSoItsSamplersAreCounted` 失败（消息直接指过来） |
| 新类型出现在模板里 | `Src/Templates/VeloxDev.WinUI.Templates/` 是纯内容包；改模板不产生依赖；面向用户一侧在 `skills/veloxdev-create-workflow/references/practices/gui/winui.md` |

条件编译只有 `TransitionSystem/Transition.cs` 的 `#if !NETSTANDARD2_0`（`System.Numerics` 重载）。当前单 TFM 不带 netstandard，守卫恒为真；加 `netstandard2.0` 会让那组重载消失（Avalonia 的 `netstandard2.0` 让同款守卫有实际作用）。`RectangleF` 重载用 `System.Drawing.RectangleF`，无守卫。

---

## 六、本模块专属的几条禁令

1. **不要为了对齐别家把合成平移换回 `RenderTransform` 绑定**。`Canvas.Translation` 与宿主附着变换都写在 `ApplyLayout`；换绑会让位移叠加，槽位锚点也要同步从 `CanvasLocal` 改回其它 `SlotCoordinateSpace` 并重核 `SlotAnchorFromCanvasLocal` / `SlotAnchorFromVisualCenter` / `SlotAnchorFromNode` 的选择。
2. **不要给 `ViewArranger` 的连线分支写 `Canvas.SetLeft/SetTop`**。`ILinkComponent` 分支保持不写几何；Trimmed offset frame 与完整版自身包围盒都自定位。
3. **不要把 `Refresh` 从 `OnViewChanged` 里摘掉来省性能**。回退是中间帧 `RefreshScrollFeedback` + 落地帧 `RefreshCore(resolveParts:false)`；优化在 `ResolveNamedControls` 短路、`SurfacePartBinding` 差量重挂、`ApplyLayout` 翻译相等跳过和 `UpdateVisibleRegion` 合并里做，不动调用关系。
4. **不要引用 `Docs/` 或把 docs 站点措辞当依据**；依据只用仓库里的 `Src/` 与 `Examples/` 代码。
5. **改这一家先确认参考实现**：工作流最小参考是 `Examples/Workflow/WinUI Trimmed/`（code-behind 只做宿主输入接线）；完整版 `Examples/Workflow/WinUI/` 用自身包围盒定位连线，二者模板几何不同。
