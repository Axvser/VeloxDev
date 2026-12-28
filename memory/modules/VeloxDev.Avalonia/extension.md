# VeloxDev.Avalonia — 扩展

> 契约在 `memory/modules/TransitionSystem/extension.md`（过渡/主题/采样器）、`memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3（七角色与附着属性）；平台硬限制在两篇 `adapters/avalonia.md`。

---

## 一、加一个采样器（本家高频改动）

**先判该不该加。** Core 已覆盖 `System.Drawing` / `System.Numerics` 那一组（`Src/Core/VeloxDev.Core/TransitionSystem/Sampling/Interpolator.cs` 静态构造函数的 `RegisterInterpolator`）；Avalonia 的 `Point`/`Size`/`Color` 等是另一些类型，本家各注册一份（见 architecture.md §六）。判断式：这个类型是不是 Core 表里的类型？是 → 不加；不是 → 加。

步骤：

1. `TransitionSystem/Samplers/XxxSampler.cs`：`public class XxxSampler : ISampler`，命名空间必须写 `VeloxDev.Adapters.NativeSamplers`（`Interpolator.cs` 的 `using VeloxDev.Adapters.NativeSamplers;`）；必须是 `public` 且有无参构造（测试与注册都靠它）。
2. `TransitionSystem/Interpolator.cs` 静态 ctor 加 `RegisterInterpolator(typeof(你的类型), new XxxSampler());`。接口类型（`IBrush`/`ITransform` 那种）也可注册，覆盖面大于基类。
3. **可选**：要在 `Transition<T>` 有强类型 `Property(...)` 重载就加在 `TransitionSystem/Transition.cs`；泛型 `Property<TValue>(…)` 已能覆盖，不加不算遗漏。
4. **测试联动（硬闸）**：`Src/Test/Functional/AutoTest/Samplers/AvaloniaEntries.cs` 在 `All` 加一条 `Entry(...)`。与别家撞名的类型用 `CrossAdapter("XxxSampler")` 反射取（`SamplerAssembly.GetType("VeloxDev.Adapters.NativeSamplers." + name)`），本家独有的类型直接 `typeof(XxxSampler)`；判别见 architecture.md §五。
5. 漏第 4 步是测试期失败而不是编译错：`SamplerCoverageTests.EveryShippedSampler_IsAccountedFor`（`Src/Test/Functional/AutoTest/Samplers/SamplerCoverageTests.cs`）反射所有已加载 `VeloxDev.*` 程序集里的 `ISampler`，与 `SamplerRegistry.Entries`（由 `AdapterSamplerEntries.All` 聚合）+ `UnreachableSamplers.All` 对账。
6. 只有纯数据进程里造不出端点值时才进 `UnreachableSamplers`；`SamplerCoverageTests` 会实际构造该值证伪「造不出」的理由，且条目须在 `Src/Test/Functional/AutoTest/Conformance/*Conformance.cs` 有对应表。本家采样器全部可在纯数据进程构造，没有 Avalonia 条目。
7. 接新平台时的额外联动：新 `<家>Entries.cs` → 挂进 `AdapterSamplerEntries.All` → 程序集名加进 `SamplerCoverageTests.ExpectedAdapterAssemblies`。`ExpectedAdapterAssemblies` 只在引用被摘掉（程序集未加载，反射看不见采样器）时把「静默全绿」变红；`ProductAssemblies` 反射的是已加载的 `VeloxDev.*`。
8. **不要改 Core 注册表**补本家缺口。`Avalonia.Rect` / `Avalonia.Vector` 的缺口只能在本家补（Core 不注册 Avalonia 类型）；补不补见 `TransitionSystem/adapters/avalonia.md` §二.7。

---

## 二、加一个主题值转换器

1. 类放 `DynamicTheme/ThemeValueConverters.cs`，命名空间 `VeloxDev.DynamicTheme`（与 `IThemeValueConverter` 同命名空间，不需要 `using VeloxDev.*`）。
2. **必须 public + 无参构造**：生成器发 `Activator.CreateInstance(typeof(global::…))`（`Src/Generators/VeloxDev.Core.Generator/Theme.cs` 的 `GenerateThemeConfigClass`）。带参构造编译能过，只在切到该主题时炸。
3. 接入方式是 `[ThemeConfig<TConverter, TTheme1, TTheme2>]` 的第一个类型参数（`Examples/Theme/Avalonia/Demo/ThemeTile.cs` 的 `[ThemeConfig<ObjectConverter, Dark, Light>(nameof(Background), ["#1e1e1e"], ["#ffffff"])]`），没有名字约定或注册表。
4. **没有 `ThemeCache.RegisterConverter` / `GetConverter` 入口**（`Src/Core/VeloxDev.Core/DynamicTheme/ThemeCache.cs` 只有缓存存取）；生成器按特性类型参数直接实例化，适配器不注册转换器。
5. 内部实现照现有几条风格：工具自己的解析 API（`Point.Parse`、`Thickness.Parse`、`CornerRadius.Parse`、`Color.TryParse`）、资源查找（`BrushConverter`/`ObjectConverter` 走 `Application.Current.TryFindResource`）、字符串兜底（`DoubleConverter` 的 `double.TryParse`、`ColorConverter` 的 `Color.TryParse`）；`ObjectConverter` 另有 `targetType` 显式转换表（`string`/`bool`/数值/`TimeSpan`/`Color`/`Thickness`/`CornerRadius`/`Point`/`Size`/`Rect`/`FontFamily`/枚举/`IBrush`）。本文件不调 `TypeUtilities.TryConvert`、不调 `TypeDescriptor.GetConverter`（注释写明其 `RequiresUnreferencedCode` 代价）。

---

## 三、加一个工作流附着行为 / 一个被解析的具名控件

契约与注册位置在 `WorkflowSystem/extension.md` §3.9 / §4.3；平台回调形态在 `WorkflowSystem/adapters/avalonia.md` §二.1 / §二.2。本家要守的挂载步骤：

1. 新行为 = `AvaloniaProperty.RegisterAttached<X, THost, TValue>` + 静态 ctor `AddClassHandler<THost>`；`THost` 取最小够用类型（现用 `UserControl` / `Control` / `InputElement` / `Panel` / `AvaloniaObject`）。
2. 开关一律是附着属性 `IsEnabled`；回调里先 `Detach` 再 `Attach`（`WorkflowSurfaceBehavior.OnIsEnabledChanged` → `Attach` 第一句 `Detach`）。重挂不解绑会让事件/订阅翻倍且不报错。
3. 需要宿主推数据的具名控件（小地图/画布/滚动条/网格/指针源）走表面部件机制：`WorkflowSurfacePart` 枚举（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Surface/WorkflowSurfacePart.cs`）加成员 → `WorkflowSurfaceBehavior.ResolveNamedControls` 的 `SetPart(...)` + 缓存的名字字段 → `BindParts` 里加 `SurfacePartBinding<T>`（attach/detach 成对）→ 增对应附着属性（`RegisterAttached` + `Get`/`Set`）。`ReleaseParts` 在 `Detach` 时统一释放；订阅挂在 `SurfaceState.PartBindings` 的 binding 里，重挂/换件不会留旧订阅。
4. **模型事件不自己接订阅**：把 sink 绑到 `WorkflowEvents.Node` / `.Slot` / `.Tree`（`WorkflowEvents.cs` 的三个附着属性），转发由 Core `WorkflowEventRelay` 做，订阅跟随 `DataContext`（池化视图因此安全），`DetachedFromVisualTree` 自解。
5. demo 与模板同步：`Examples/Workflow/Avalonia/Demo/Views/Workflow/*.axaml`（以及其他 demo）要写属性；`Src/Templates/VeloxDev.Avalonia.Templates/working/content/` 下对应条目（`workflow-tree-view/` / `workflow-node-view/` / `workflow-slot-view/` / `workflow-link-view/` 的 `TemplateClass.axaml`）也要改；漏改会让新项目生成的视图缺这一段。
6. 数据/尺寸变化后重解析走公开 `WorkflowSurfaceBehavior.Refresh(host)`，不要自己再解析名字，也不要自己写 `viewModel.Layout.ViewportOffset` / `ScrollViewer.Offset`（都在 `Refresh` 路径上，见 architecture.md §八.3）；缩放后节点视图重测走 internal `RefreshSlotLayouts` 同样的路径。

---

## 四、看着能编译、但错的捷径

| 捷径 | 会怎样 | 正解 |
|---|---|---|
| 测试工程里直接写 `new PointSampler()` | CS0433（与 WPF/WinUI/Jalium 同名同命名空间） | `CrossAdapter("PointSampler")`（`AvaloniaEntries.cs`） |
| 采样器放进自建命名空间 | 注册能过，但覆盖校验/反射路径 `VeloxDev.Adapters.NativeSamplers.*` 断 | 命名空间照 §一.1 |
| 给主题转换器加带参构造 | 编译通过，切主题那次才抛 | 无参构造；内部状态懒建 |
| 找 `ThemeCache.RegisterConverter` 注册转换器 | API 不存在；生成器按 `[ThemeConfig<>]` 类型参数实例化 | 消费方在 `[ThemeConfig<TConverter, …>]` 点名 |
| 只在 `Attach` 加订阅、不解绑 | 重挂/换件后订阅翻倍，静默 | 进 `BindParts` 的 `SurfacePartBinding<T>`（§三.3） |
| 以为 `ThemeValueConverters.cs` 有 `TypeDescriptor.GetConverter` 兜底 | 本文件没有；`ObjectConverter` 用显式 `targetType` 表 | 按 §二.5 的既有路挑 |
| 看到 `Rect` 就以为有采样器 | Core 注册 `System.Drawing.Rectangle`，本家没注册 `Avalonia.Rect`/`Vector` | 见 architecture.md §六缺口 |
| 在 `AttachedBehaviors/` 引 `VeloxDev.TransitionSystem` 类型（或反过来） | 能编译，破坏三条轴独立演进 | 保持零类型交叉引用（architecture.md §一） |
| `ViewPool.TemplateSelector` 当别的类型用 | 属性类型是 `IDataTemplate?`；`ItemsSource` 必须是 `INotifyCollectionChanged` | 按 `ViewPool.cs` 的属性类型接入 |

---

## 五、联动清单

| 你加/改什么 | 必须同步的位置 |
|---|---|
| 一个采样器 | `TransitionSystem/Samplers/XxxSampler.cs` + `TransitionSystem/Interpolator.cs` 静态 ctor +（可选）`TransitionSystem/Transition.cs` 的 `Property(...)` 重载 + `Src/Test/Functional/AutoTest/Samplers/AvaloniaEntries.cs`（以及 `AdapterSamplerEntries.All` 若新增聚合） |
| 一个主题转换器 | `DynamicTheme/ThemeValueConverters.cs` + 消费方的 `[ThemeConfig<>]`（适配器侧无需登记） |
| 一个附着行为 | 本模块新类 + demo XAML + `Src/Templates/VeloxDev.Avalonia.Templates/` 的 item 模板 |
| 一个被解析的具名控件 | §三.3 的 Core 部件枚举/解析/绑定 + 附着属性 + demo 与模板 XAML |
| 接一家新平台 | `Src/Adapters/VeloxDev.<家>/` + `VeloxDev.slnx` + `Src/Test/Functional/AutoTest/Samplers/<家>Entries.cs` + `AdapterSamplerEntries.All` + `SamplerCoverageTests` 的 `ExpectedAdapterAssemblies` |
| Avalonia 版本升级 | `VeloxDev.Avalonia.csproj` 的 `AvaloniaVersion` 一处（三条 `PackageReference` 共用）；同时看 demo 自己的 `PackageReference Avalonia`（architecture/pitfalls 的版本差）并重判两篇 `adapters/avalonia.md` 里标了实测版本的结论 |

---

## 六、什么时候不该在这家动手

- 「生成的属性长什么样」「`[ThemeConfig]` 支持几个主题」→ 生成器（`memory/modules/VeloxDev.Core.Generator/architecture.md`）。
- 三条轴的通则、契约、七角色职责 → `TransitionSystem/extension.md` / `WorkflowSystem/extension.md`。
- 本家在缩放/连线/插槽时序上的偏差 → `TransitionSystem/adapters/avalonia.md` §三 / `WorkflowSystem/adapters/avalonia.md` §三。
- Avalonia 版本行为（`DispatcherPriority` 是 struct、`DispatcherTimer` 没有 `IsRepeating`、`LayoutUpdated` 是整树一次）→ 那两篇平台文件的实测结论。
