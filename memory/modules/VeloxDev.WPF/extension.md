# VeloxDev.WPF — 扩展

> 读法：七角色契约、附着属性名、注册位置在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> 三条轴上「这家和别家不一样」的地方在 `memory/modules/WorkflowSystem/adapters/wpf.md`、`memory/modules/TransitionSystem/adapters/wpf.md` 与 `memory/modules/DynamicTheme/architecture.md`。
> 目录与轴的对照、注册表所在、csproj 取值见 [architecture.md](architecture.md)。

---

## 一、扩展点地图

| 我想加 | 官方挂点（具体成员） | 位置 |
|---|---|---|
| 让一个 WPF 类型可动画 | 实现 `ISampler`，再 `RegisterInterpolator(typeof(T), new XSampler())` | `TransitionSystem/Interpolator.cs` 的静态构造函数 |
| 换线程句柄 / 优先级 / 解释器 | 改 `TransitionSchedulerCore<UIThreadInspector, TransitionInterpreter, DispatcherPriority>` 的类型实参 | `TransitionSystem/TransitionScheduler.cs` 的类声明（非泛型） |
| 让 DynamicTheme 在这家真动画 | 覆写 `InterpolatorCore.CreateScheduler` | `TransitionSystem/Interpolator.cs` 的 `CreateScheduler` |
| 主题字符串/画刷怎么解析成值 | 实现 `IThemeValueConverter.Convert(Type targetType, string propertyName, object?[] parameters)` | `DynamicTheme/ThemeValueConverters.cs` |
| 一条过渡时长预设 | `TransitionEffects` 的三个可写静态属性（进程级） | `TransitionSystem/TransitionEffects.cs` 的 `Empty` / `Theme` / `Hover` |
| 一个新的画布操作面 | `DependencyProperty.RegisterAttached("IsEnabled", …)` + 一个私有附着 `State` DP 存每元素状态 | `WorkflowSystem/AttachedBehaviors/` |
| 换七角色里某一个的实现 | 同名文件（七家同分法） | `WorkflowSystem/AttachedBehaviors/` |
| 一条表达式形式的 `Property(…)` 重载 | 写 `Transition<T>` 重载（Core 只提供状态/底层的公共入口） | `TransitionSystem/Transition.cs` 的 `Property(...)` 重载组 |
| 把模型事件交给宿主 sink | 在元素上绑 `WorkflowEvents.Node` / `.Slot` / `.Tree` | `WorkflowSystem/AttachedBehaviors/WorkflowEvents.cs` |
| 小地图换皮 | 继承 `WorkflowMinimapOverlay`（模块内非 sealed 元素类）+ 覆写 `DrawMinimap` | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` |
| 槽位/坐标宿的解析策略 | Core `ISlotPartResolver` / `ISlotMeasurementHost` 的 WPF 实现 | `WorkflowSystem/AttachedBehaviors/WorkflowSlotLayoutBehavior.cs` 的 `WpfSlotPartLocator` / `WpfSlotMeasurementHost` |

**不存在的扩展点：**

- 没有程序集级入口或 `Initialize()`：没有 `ModuleInitializer` / `[assembly:`，静态构造只有 `Interpolator` 的一处；「注册」落在那里或由宿主自己调（§二·1）。
- 没有「注册一个 ViewModel 类型」的地方：适配器不 `new` Tree/Node，只消费宿主模型（`memory/modules/WorkflowSystem/extension.md`）。

---

## 二、官方做法 vs 看着能编译、但错的捷径

| # | 错的捷径 | 为什么错 | 官方做法 | 依据 |
|---|---|---|---|---|
| 1 | 在 `Samplers/` 加 `ISampler` 类就以为生效 | 注册表不登记 = 该采样器永不运行，库不报错 | 同时在 `Interpolator` 静态构造加一行 | `TransitionSystem/Interpolator.cs` 静态构造函数 |
| 2 | 把注册写在采样器文件、`App` 或 `Main` | 没人保证运行在第一次 `new Transition<T>()` 之前；`RegisterInterpolator` 后写覆盖 | 只在静态构造集中登记 | Core `TransitionSystem/Effects/Transition.cs` 的 `interpolator = new()` 字段初始化；`InterpolatorCoreTests.RegisterInterpolator_OverwritesExisting` |
| 3 | 主题转换器做成单例 / `internal` / 带参构造 | 生成器内联 `((IThemeValueConverter)Activator.CreateInstance(typeof(TConverter))!).Convert(...)`；`ThemeConfigAttribute` 的约束是 `where TConverter : class, IThemeValueConverter`（无 `new()`），错的写法编译得过、运行期失败 | 每个转换器 `public class` + 无参构造 | `Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `convertExpr`；`ThemeConfigAttribute.cs` |
| 4 | 在 `VeloxDev.DynamicTheme` 命名空间用短名 `BrushConverter` / `ColorConverter` / `ThicknessConverter` / `CornerRadiusConverter` | 与 WPF 自带类型撞名，短名解析到本项目那个，改错转换器 | WPF 自带转换器全限定：`new System.Windows.Media.BrushConverter()` | `DynamicTheme/ThemeValueConverters.cs` 三处全限定用法 |
| 5 | 新附着行为放别的命名空间 | 宿主 XAML 写 `clr-namespace:VeloxDev.WorkflowSystem.AttachedBehaviors;assembly=VeloxDev.WPF`，换命名空间 XAML 找不到，且不报错 | 命名空间固定为 `VeloxDev.WorkflowSystem.AttachedBehaviors` | 该命名空间在 Core 不存在、七家适配器各声明一次；`Examples/Workflow/WPF Trimmed/Demo/Views/Workflow/TreeView.xaml` 的 `xmlns:behaviors` |
| 6 | 给 `WorkflowCanvasTransformBehavior` 的变更回调补逻辑 | 它是空回调，值由 `WorkflowSurfaceBehavior.ApplyLayout` 写 | 改画布变换去改写值处 | `WorkflowCanvasTransformBehavior.OnTransformChanged` 对 `WorkflowSurfaceBehavior.ApplyLayout` |
| 7 | 让 `AttachedBehaviors/` 直接驱动 `Transition<T>`（或反向） | 三条轴在程序集内互不引用（architecture.md §一）；跨一条会破坏拆分 | 跨轴在宿主侧接线 | architecture.md §一 |
| 8 | 用静态 `Dictionary<element, state>` 存每元素状态 | 会漏 `Detach` 清理，多个同类型元素互相串 | 私有附着 DP `"State"`（三个有状态行为） | `WorkflowSurfaceBehavior` / `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` 的 `StateProperty` |
| 9 | 以为重复置 `IsEnabled="True"` 会叠加订阅 | `Attach` 一律先 `Detach`，并 `ClearValue(StateProperty)` | 直接依赖幂等性 | `WorkflowSurfaceBehavior.OnIsEnabledChanged` / `Attach` / `Detach` |
| 10 | 把 `Refresh(host)` 当「总会重算」 | 第一行被 `IsEnabled` 挡掉，没开时什么也不做、不抛 | 先确认开关，再调 | `WorkflowSurfaceBehavior.Refresh` 首行 `if (!GetIsEnabled(host)) return;` |
| 11 | 改采样器类名只改文件 | `WpfEntries` 按程序集 + 类型名反射取类型（`CrossAdapter` / `GetType($"VeloxDev.Adapters.NativeSamplers.{samplerName}", throwOnError: true)`），编译不报错、测试运行时才炸 | 改名同步 `WpfEntries.cs` 的字符串 | `Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs` 的 `CrossAdapter` |
| 12 | 随手登记一个具体类型或按顺序猜结果 | 登记基类型会接住整族；WPF `UIElement.Effect` DP 声明为 `Effect`，只注册 `DropShadowEffect` 会让它静默 `Unsampled`。`Brush` / `Transform` / `Effect` 要基类登记，子类型差异在采样器内部解决 | 登记基类时把子类型差异写完；`DropShadowEffect` 以外的 `Effect` 对在 `t >= 0.5` 切到终点，不造替身 | `TransitionSystem/Interpolator.cs` 的 `typeof(Brush)` / `typeof(Transform)` / `typeof(Effect)`；`Samplers/DropShadowEffectSampler.cs` |
| 13 | 想合并两条 `NoWarn` 于是只改一行或拆成两行 | 同名 MSBuild 属性按序求值、后写覆盖前写；拆成 `1573` 与 `1591` 时只剩后者 | 写成一条分号分隔列表（`VeloxDev.WPF.csproj` 的 `NoWarn`） | `VeloxDev.WPF.csproj`；正确形见 `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj` 的 `NoWarn` |

---

## 三、步骤清单

### A. 让一个新的 WPF 类型可动画（加一个采样器）

1. **建文件** `TransitionSystem/Samplers/<类型>Sampler.cs`，命名空间 `VeloxDev.Adapters.NativeSamplers`，实现 `ISampler`。端点约定：`NormalizeStart` / `NormalizeEnd` 原样交出调用方给的起点/终点（范式见 `Samplers/TransformSampler.cs`）。
2. **登记**：`TransitionSystem/Interpolator.cs` 静态构造加 `RegisterInterpolator(typeof(X), new XxxSampler());`。
3. **补验证表**：`Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs` 加 ① 私有 `Target` 类上的一条属性，② 一条 `Entry(CrossAdapter("XxxSampler"), SamplerRule.Xxx, start, end, selector, t => …)`，③ 放进 `All`。漏了不会在库里报错，但 `SamplerCoverageTests.EveryShippedSampler_IsAccountedFor` 会红：它反射所有 `VeloxDev.*` 产品程序集里的 `ISampler`，再与 `SamplerRegistry.Entries`（`AdapterSamplerEntries.All` → `WpfEntries.All`）求差。
4. **命名空间固定**：新类型与 Core 或别家适配器撞名时，`VeloxDev.Adapters.NativeSamplers` 是七家共用的位置；同时引用两家的工程用 `WpfEntries.CrossAdapter` 的显式类型限定。
5. **同步记忆**：`memory/modules/TransitionSystem/adapters/wpf.md` 的采样器清单。

> 判断「登记对了没」：`RegisterInterpolator` 不返回结果，`TryGetInterpolator` 才告诉结果；没有「列出全部登记项」的公开 API。

### B. 加一个主题值转换器

1. `DynamicTheme/ThemeValueConverters.cs` 里加 `public class XxxConverter : IThemeValueConverter`，命名空间 `VeloxDev.DynamicTheme`，`public` + 无参构造（§二·3）。
2. `Convert` 三个入参：`targetType` 是目标属性类型，`propertyName` 是属性名（兜底/诊断），`parameters` 是 `ThemeConfig` 里的 `object?[]`。
3. 解析失败返回 `null`（文件里大多 `catch { return null; }`；`ObjectConverter` 的 `Application.Current` 边界见 architecture.md §五·4）。用 WPF 自带转换器时全限定（§二·4）。
4. **宿主侧**：把 `XxxConverter` 填进 `[ThemeConfig<XxxConverter, TTheme1, TTheme2, …>(…)]` 的第一个类型参数——位置参数形状见 `Src/Core/VeloxDev.Core/DynamicTheme/ThemeConfigAttribute.cs`（arity 3..8，`where TConverter : class, IThemeValueConverter`）。
5. 目标主题数的实际上限是 6（1 转换器 + 6 主题）：生成器只订阅 arity 3..7；arity 8 不进管线。见 `memory/modules/DynamicTheme/architecture.md` §七·4。

### C. 加一个附着行为

1. **建文件** `WorkflowSystem/AttachedBehaviors/<Name>Behavior.cs`，`namespace VeloxDev.WorkflowSystem.AttachedBehaviors`，`sealed class : DependencyObject`。
2. **开关**：`DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(X), new PropertyMetadata(false, OnIsEnabledChanged))`；默认 `false`；回调里判宿主类型后 `Attach` / `Detach`。
3. **宿主门槛**照 architecture.md §3.1：要 `FindName` 找部件就 `UserControl`；跨 `DataTemplate` 找部件走 `ItemsControl.ContainerFromIndex` + 视觉树下钻（`WorkflowSlotLayoutBehavior.WpfSlotPartLocator.FindEnumeratedSlots`）；只要 DC 可放宽到 `UIElement`（区分自己或祖先）。
4. **每元素状态**放私有附着 DP `"State"`（私有状态类），`Detach` 里 `ClearValue(StateProperty)`。
5. **订阅**在 `Attach` 首行先 `Detach`，保证重挂幂等。
6. **驱动重算**：改模型几何后调 `WorkflowSurfaceBehavior.Refresh(host)`；它被 `IsEnabled` 挡着（§二·10）。若行为有自己的数据源（如插槽布局），接入 Core 流水线与 `WatchedPropertyNames` 过滤（architecture.md §五·5）。
7. **联动**见 §四·3。

### D. 换 / 加一个视图角色的实现

七角色成员、`PART_*` 约定、`DataTemplate` 根绑定写法在 `memory/modules/WorkflowSystem/extension.md` §3.9 与 `skills/veloxdev-create-workflow/references/practices/view-layer.md`；本家逐文件对应见 architecture.md §六。文件增删走 §四·3。

### E. 改 TFM / 引用方式

1. `VeloxDev.WPF.csproj` 的 `TargetFrameworks` 四元组控制 `#if` 取值：当前无 `netstandard2.0`，`TransitionSystem/Transition.cs` 的 `#if !NETSTANDARD2_0` 那组 `System.Numerics` 重载恒编入；加 `netstandard2.0` 会让它们消失（且与 `UseWPF` 不相容）。
2. `ProjectReference` / `PackageReference` 是互斥双轨（Debug `ProjectReference` / 非 Debug `PackageReference`），改一条要看另一条。

---

## 四、联动清单（加一个 X 时必须同步修改的所有位置）

### 4.1 加一个平台采样器

- [ ] `Src/Adapters/VeloxDev.WPF/TransitionSystem/Samplers/` 下的 `<类型>Sampler.cs`
- [ ] `Src/Adapters/VeloxDev.WPF/TransitionSystem/Interpolator.cs` 静态构造登记（不登记 = 永不运行）
- [ ] `Src/Test/Functional/AutoTest/Samplers/WpfEntries.cs`：`Target` 属性 + 一条 `Entry` + 放进 `All`
- [ ] 与 Core / 别家撞名时，命名空间留在 `VeloxDev.Adapters.NativeSamplers`
- [ ] `memory/modules/TransitionSystem/adapters/wpf.md` 的采样器清单（同时引用两家的探针工程是否要别名）
- [ ] 该类型在别家也该有时，各家的 `Interpolator.cs` 各加一份；各家采样器数量与覆盖不等，见 `memory/modules/TransitionSystem/adapters/` 下对应平台文件

### 4.2 加一个主题值转换器

- [ ] `Src/Adapters/VeloxDev.WPF/DynamicTheme/ThemeValueConverters.cs`
- [ ] 使用方 `[ThemeConfig<…>]` 标注处（宿主工程）
- [ ] 跨平台通吃时，另外几家的同名文件各加一份（各家转换器覆盖不等，Jalium 没有 `ThemeValueConverters.cs`）
- [ ] `memory/modules/DynamicTheme/architecture.md` §六 的入口表

### 4.3 加/换一个工作流视图角色（或加一个附着行为）

- [ ] `Src/Adapters/VeloxDev.WPF/WorkflowSystem/AttachedBehaviors/` 的文件
- [ ] `Src/Templates/VeloxDev.WPF.Templates/working/content/` 下各条目里对应的那个（`workflow-tree-view` / `-node-view` / `-slot-view` / `-link-view` / `-grid-decorator` / `-minimap-overlay` / `-template-selector`）；XAML 的 `;assembly=VeloxDev.WPF` 与 `PART_*` 名字同步看
- [ ] 两套 demo：`Examples/Workflow/WPF/Demo/` 与 `Examples/Workflow/WPF Trimmed/Demo/`（取舍见 `memory/modules/WorkflowSystem/adapters/wpf.md` 坑 1）
- [ ] `skills/veloxdev-create-workflow/references/practices/gui/wpf.md`
- [ ] `memory/modules/WorkflowSystem/adapters/wpf.md`
- [ ] `memory/modules/Templates/adapters/wpf.md`（模板侧形状变了才动）
- [ ] `VeloxDev.slnx` 只在新增项目时动

### 4.4 以 WPF 为模板搬一家新平台

逐文件搬运在 WinUI 与 Avalonia 上成立：两家的 `WorkflowSystem/AttachedBehaviors/` 与 WPF 是同一组文件名（含 `WorkflowEvents.cs`）。其余四家先认差异：

| 家 | 与 WPF 的差异 |
|---|---|
| MAUI | 没有 `WorkflowCanvasTransformBehavior.cs`，改为 `WorkflowLinkOverlay.cs`；其余附着行为同名 |
| Jalium | 没有 `WorkflowCanvasTransformBehavior.cs`，变换发在 `WorkflowSurfaceBehavior.CanvasTransform`；多一个 `WorkflowLinkBounds` |
| WinForms | 没有 `WorkflowCanvasTransformBehavior.cs`；有一组视觉宿主文件（`WorkflowSurfaceBehavior`、`WorkflowInfoOverlay`、`ViewPoolChangedEventArgs`、`WorkflowSystem/Platform/IWorkflowMinimapScrollSource.cs`、`WorkflowSystem/Platform/NativeWindowStyleHelper.cs`），并有 `WorkflowSystem/ViewHosting/` 的 Core 管线 |
| Razor | `WorkflowSystem/AttachedBehaviors/` 下是 `.cs` 与 `.razor` 两组文件（组件即角色），另有 `WorkflowPresentation.cs` / `WorkflowRuntimeIds.cs` / `WorkflowGeometryScope.cs` / `SurfacePointerKind.cs` / `WorkflowJsModuleHandle.cs`；`WorkflowGridDecorator` 在适配器里 |

两条搬平台相关事实：WPF 与 WinForms 的 csproj TFM 四元组相同；七家模板包都含 `workflow-grid-decorator` 内容项，Razor 另外在适配器里实现了 `WorkflowGridDecorator`。其余注册位置（`VeloxDev.slnx`、各模板条目、两套 demo、skill 平台页、`memory/modules/WorkflowSystem/adapters/` 下各平台文件）见 `memory/modules/WorkflowSystem/extension.md` §4.3。

---

## 五、几个以为能改、其实不该改的地方

1. **`TransitionEffects` 的三个时长**（`TransitionSystem/TransitionEffects.cs` 的 `Empty` 0s、`Theme` 0.46s、`Hover` 0.32s）与其余各家一致；改这里会改所有平台的默认观感。宿主可写静态属性（进程级）。
2. **不要给 `UIThreadInspector.ThreadFor` 加「总是取 UI 线程」的兜底**。这家的语义是从 target 上取它自己的 dispatcher（`TransitionSystem/UIThreadInspector.cs` 的 `ThreadFor`）；对照 `Src/Adapters/VeloxDev.Avalonia/TransitionSystem/UIThreadInspector.cs` 恒取 UI 线程。
3. **`WorkflowCanvasTransformBehavior.OnTransformChanged` 的空实现**（§二·6），以及 `WorkflowMinimapOverlay.RulerBand => 0`；标尺避让在模板装饰器里做，理由见 `memory/modules/WorkflowSystem/adapters/wpf.md` 坑 2。
4. **`Interpolator.cs` 静态构造不要删注册**：删一行不报错，只让某类型动画静默无效；同名注册后写覆盖（§二·1、§二·12）。
5. **连线交互不要搬回模板**：菜单资源由模板声明（`LinkMenuKey` 指过去），订阅、定位、弹出、开合上报在表面（`WorkflowSurfaceBehavior.WireLinkMenu` / `ShowLinkMenu`）；`FocusHoveredLink` 的「不可聚焦退回宿主」兜底是悬停 Delete 在生成工程里的路由。
