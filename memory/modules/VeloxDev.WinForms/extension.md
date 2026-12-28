# VeloxDev.WinForms — 扩展

> 配套阅读：[architecture.md](architecture.md)。平台差异与坑见 `memory/modules/WorkflowSystem/adapters/winforms.md`、`memory/modules/TransitionSystem/adapters/winforms.md`、`memory/modules/Templates/adapters/winforms.md`；契约在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3。

## 一、扩展点地图

本家**没有注册表、没有分析器、没有 `Initialize()`** —— 「加东西」= 加文件 + 在 `VisualElement` 上挂附着属性 / 在宿主侧调静态 `Get`/`Set`。

| 我想加 | 挂点 | 位置 |
|---|---|---|
| 一张新的工作流表面 | `VisualHost` + `WorkflowSurfaceBehavior`：设 `IsEnabled`/`ZoomEnabled`/`VisualTemplateSelector`（或 `VisualTemplateSelectorKey`）与部件 `*Name`；tree 是视觉 `UserControl`，`PART_Canvas` 是视觉 `Canvas` 并挂 `behaviors:ViewPool`。表面嵌在更大的视觉树里时再设 `SurfaceName` | `WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs`；示例 `Examples/Workflow/WinForms Trimmed/Demo/Views/Workflow/TreeView.xaml`、`Examples/Workflow/WinForms/Demo/Views/Workflow/WorkflowSurfaceView.xaml` |
| node/slot/link 视觉模板 | 视觉 `UserControl` 根；node `Viewbox > Grid 260×180` + `PART_InputSlot`/`PART_OutputSlots`，slot `Viewbox > Path`，link DP + `OnRender` 发布曲线；选择器派生 `VisualTemplateSelector`，tree 资源用 `DataTemplate` 包住它们 | 模板 `workflow-node-view` / `workflow-slot-view` / `workflow-link-view`；池 `ViewPool.cs` + `WorkflowSystem/ViewHosting/` |
| 换网格/标尺外观 | 模板条目实现 `IWorkflowGridDecorator`，设调色板与间距；宿主用 `GridDecoratorName` 接上 | 模板 `workflow-grid-decorator/TemplateClass.cs` |
| 「item 类型 → 视图」的选择器 | 派生 `Easel.Visuals.VisualTemplateSelector`（`SelectTemplate` 返回 `VisualElement`） | `workflow-template-selector/TemplateClass.cs`；`Examples/Workflow/WinForms/Demo/Views/Workflow/CustomTemplateSelector.cs` |
| 一个新的附着行为 | `public sealed class` + `DependencyProperty.RegisterAttached` + `ConditionalWeakTable<VisualElement, State>` + 静态 `Get`/`Set` + 幂等 `Ensure(VisualElement)`；需要随视图 `Dispose` 自动退订的注册为 `IVisualHostBehavior`（`AddHostBehavior`） | `WorkflowSystem/AttachedBehaviors/`（`WorkflowSlotLayoutBehavior` 的 `SlotState : IVisualHostBehavior` 是范式）；若每次刷新要推值，改 `WorkflowSurfaceBehavior.Refresh` |
| 一个新的「名字」通道 | 状态里加 `string? XxxName`，用 `FindVisualNamed` 解析；表面部件同时进 Core `WorkflowSurfacePart` 与 `SurfacePartRegistry`（`EnsureParts` 的 `Parts.Set`） | `WorkflowSurfaceBehavior.FindVisualNamed` / `EnsureParts` |
| 一个新的 Win32 补偿 | `NativeWindowStyleHelper` 加常量 + 方法 | `WorkflowSystem/Platform/NativeWindowStyleHelper.cs`；必须同时加调用点 |
| 一个采样器 | `TransitionSystem/Samplers/XxxSampler.cs`，命名空间 `VeloxDev.Adapters.NativeSamplers` | 登记在 `TransitionSystem/Interpolator.cs` 静态构造；且必须给 `Src/Test/Functional/AutoTest/Samplers/WinFormsEntries.cs` 加表项（§三.3 / §四.3） |
| 一个主题转换器 | `DynamicTheme/ThemeValueConverters.cs` 加 `IThemeValueConverter` | 无注册（按目标类型键）；headless `ThemeValueConverterTests` 覆盖，`Examples/Theme/` 无本家 demo |
| 一个自绘小地图 | 派生 `WorkflowMinimapOverlay`（已实现 `IWorkflowMinimapOverlay` / `IWorkflowMinimapScrollSource`） | `WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.cs` |

## 二、官方做法 vs 看着能编译、但错的捷径

| # | 错的捷径 | 为什么错 | 官方做法 | 依据 |
|---|---|---|---|---|
| 1 | 把 `WorkflowSurfaceBehavior` 挂到普通 `Control` | 非 `VisualHost` 分支不回调 `Attach`，界面空着也不报错 | 宿主必须是 `VisualHost`，`Root` 是视觉树 | `WorkflowSurfaceBehavior.AttachCore` |
| 2 | 在宿主里自己 `new` 网格装饰器/小地图 | 两者是模板角色（适配器只留契约）；自造会与表面重复一套 | 模板条目实现 `IWorkflowGridDecorator`、派生 `WorkflowMinimapOverlay`，用 `GridDecoratorName`/`MinimapOverlayName` 接上 | `IWorkflowGridDecorator` / `IWorkflowMinimapOverlay` |
| 3 | `using VeloxDev.TransitionSystem.NativeSamplers;` 或把采样器放别的命名空间 | 本家采样器在 `VeloxDev.Adapters.NativeSamplers`；测试覆盖按这个全名反射 | 用 `VeloxDev.Adapters.NativeSamplers` | `TransitionSystem/Samplers/*.cs`；`WinFormsEntries.cs` |
| 4 | 在 `AttachedBehaviors/` 里直接用 `Transition<T>` | `GlobalUsings.cs` 灌了命名空间，编译能过，但跨轴零引用是七家纪律 | 保持零引用；跨轴的事在宿主侧接 | `GlobalUsings.cs` |
| 5 | 照 WPF 心智期待名字作用域 / 重名报错 | 视觉部件是递归子树顺序查找 + `Ordinal` 比较，取第一个命中，不抛不报 | 名字不重名，挂在视觉根子树里 | `WorkflowSurfaceBehavior.FindVisualNamed` |
| 6 | 不写 `CoordinateHostName` 就以为锚点另有默认 | 默认只找最近的视觉 `Canvas`，找不到才退到树根；锚点写在该宿主的局部坐标里 | 节点/插槽显式给 `CoordinateHostName`（模板用 `PART_Canvas`） | `WorkflowSlotLayoutBehavior.ResolveCoordinateHost` |
| 7 | 自己维护相机/平移状态来缩放 | 七家共用 `Layout.Scale` 折叠 + 滚动偏移；自造相机会让 `Anchor`/`Size`、槽锚点、连线与视口帧脱节 | 缩放写 `Layout.Scale`，平移/滚轮走 `ScrollViewer` + Core `SurfaceScrollerCore` | `ApplyLayout` / `ZoomAroundViewportCenter` |
| 8 | 把弹层/原生控件塞进视觉子树 | 原生 HWND 浮在视觉树之上，不能被变换/裁剪 | 用 `VisualPopup`；原生控件写 `<native:…>`（`NativeElement`，`IsSnapshot` 可变换）或用 `NativeControlHost` | `VisualHost` / `NativeElement` |
| 9 | 整个工作台都塞进 `Root`，却漏给表面根命名，或把行为挂到表面内部的部件上 | 行为挂在视觉根上，控制器以该根 `Name` 从宿主根定位表面；名字缺失时部件/输入/视口按整棵根树解析，外壳里同名 `PART_Canvas` 会先命中 | 行为挂在表面根上并给它 `x:Name`（`SurfaceName` 留空即取 `root.Name`，也可显式 `SetSurfaceName`）；坐标换算走 `SurfaceToWorld`/`WorldToSurface`（内部 `PointFromSurface`/`PointToSurface`） | `WorkflowSurfaceBehavior.EnsureParts` |
| 10 | 用 `WorkflowSlotLayoutBehavior` 却没在节点视图被池回收后清订阅 | 视图 `Dispose` 不会走 `Ensure(false)`；仅靠 `Ensure` 会泄漏 `LayoutUpdated` 订阅 | 状态实现 `IVisualHostBehavior`，随 `VisualElement.Dispose` 的 `DetachHostBehaviors` 退订 | `WorkflowSlotLayoutBehavior.SlotState` |

## 三、步骤清单

### 3.1 搭一张工作流表面

1. 根控件（或 XAML 根）派生 `VisualElement`；写 `PART_Canvas` / `PART_ScrollViewer` / `PART_GridDecorator` 的 `x:Name`。
2. `new VisualHost { Root = treeRoot }`；在**视觉根**上设 `IsEnabled`、`ZoomEnabled`、`VisualTemplateSelector`（或让 tree 资源里的 `VisualTemplateSelectorKey` 解析）与部件 `*Name`（XAML 附加属性或 `WorkflowSurfaceBehavior.SetIsEnabled(root, …)`）。工作台外壳与表面同一棵树时，行为挂在表面根上并给它 `x:Name` —— 控制器以根 `Name` 从宿主根定位表面（`SurfaceName` 留空即取 `root.Name`）。
3. 节点/插槽/连线是视觉 `UserControl`；tree 用 `DataTemplate` 包住它们，`PART_Canvas` 挂 `behaviors:ViewPool.ItemsSource="{Binding Helper.VisibleItems}"` 与 `behaviors:ViewPool.TemplateSelector`。
4. 节点/插槽模板在根上挂对应的 `WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior`；网格/小地图：模板条目实现 `IWorkflowGridDecorator`、派生 `WorkflowMinimapOverlay`，按名字接上。
5. `treeView.DataContext = tree`（或 `host.DataContext = tree`）；模型变更后 `Refresh(treeView)`。

### 3.2 加一个采样器

1. `TransitionSystem/Samplers/XxxSampler.cs`，`namespace VeloxDev.Adapters.NativeSamplers`，实现 `ISampler`（现有先例：`BrushSampler`/`MatrixSampler`/`NullableRectangleFSampler`/`PaddingSampler`/`ThicknessSampler`/`Transform3DSampler`）。
2. 在 `TransitionSystem/Interpolator.cs` 静态构造里 `RegisterInterpolator(typeof(T), new XxxSampler());`。
3. 要能被 `Transition` 面用上，可能需要在 `TransitionSystem/Transition.cs` 加 `Property` 重载。
4. **必须**给 `Src/Test/Functional/AutoTest/Samplers/WinFormsEntries.cs` 的 `All` 加条目（`EntryFactory.Create<...>`）：`SamplerCoverageTests` 反射比对，漏了失败。

### 3.3 加一个主题转换器

1. 在 `DynamicTheme/ThemeValueConverters.cs` 加一个 `IThemeValueConverter`（按目标类型键，无需注册）。
2. 本文件与 `System.Drawing` 多个同名类型共存，用框架那个必须全限定。
3. 转换失败静默返回 `null` 是刻意的。

### 3.4 加一个 Win32 补偿

1. 在 `WorkflowSystem/Platform/NativeWindowStyleHelper.cs` 加常量与方法（`internal static`）。
2. `SetWindowLong` 的 index 不能凭常量值猜 —— `WS_CLIPCHILDREN` 与 `WS_EX_COMPOSITED` 同为 `0x02000000`，一个写 `GWL_STYLE`、一个写 `GWL_EXSTYLE`。
3. 至少加一个调用点，并处理「句柄还没建」：`ApplyStyle` 只在位缺失时才 `SetWindowPos`，`HandleCreated` 处有重挂。

### 3.5 加一个附着行为

1. `WorkflowSystem/AttachedBehaviors/WorkflowXxxBehavior.cs`，`public sealed class`（私有构造）。
2. `private sealed class XxxState` + `static readonly ConditionalWeakTable<VisualElement, XxxState>`；需要随视图释放退订就让 State 实现 `IVisualHostBehavior` 并 `AddHostBehavior`。
3. 每个属性 `DependencyProperty.RegisterAttached(... new PropertyMetadata(...) { VisualPropertyChangedCallback = OnVisualPropertyChanged })` + 静态 `GetXxx`/`SetXxx`；写值回调只调幂等的 `Ensure(VisualElement)`。
4. 名字通道走 `FindVisualNamed`（私有，在 `WorkflowSurfaceBehavior`）。
5. 要不要进 `Refresh`：每次刷新要推值就改 `WorkflowSurfaceBehavior.Refresh`；不推值就自己订阅并在 State 里配对释放。
6. 零注册：加完就能被宿主调用。

## 四、联动清单

### 4.1 改任何 `Set*` / `Get*` 的名字或语义

- [ ] **七个模板条目**（`Src/Templates/VeloxDev.WinForms.Templates/working/content/*/`：tree 是视觉 `UserControl` + `WorkflowSurfaceBehavior`；node/slot/link 是视觉视图；grid/minimap/selector 纯 `.cs`/`.xaml`）
- [ ] **两个 Workflow demo**：`Examples/Workflow/WinForms/Demo/` 与 `Examples/Workflow/WinForms Trimmed/Demo/`
- [ ] `skills/veloxdev-create-workflow/references/practices/gui/winforms.md`、`winforms-xaml.md`
- [ ] `memory/modules/WorkflowSystem/adapters/winforms.md`、`memory/modules/Templates/adapters/winforms.md` + 本文

### 4.2 加 / 换一个视觉模板角色

- [ ] 派生类放宿主工程（基类在 Easel/适配器里）；模板要默认产出就改对应 `TemplateClass`
- [ ] 两个 demo 与 `Src/Templates/VeloxDev.WinForms.Templates/`
- [ ] headless `SurfaceContractTests` 按名字列出角色/附着点时同步

### 4.3 加一个采样器

- [ ] `TransitionSystem/Samplers/` 新文件 + `Interpolator` 静态构造注册
- [ ] **`Src/Test/Functional/AutoTest/Samplers/WinFormsEntries.cs` 的 `All`** —— 漏了被 `SamplerCoverageTests.EveryShippedSampler_IsAccountedFor` 判失败
- [ ] 端点值造不出来 → 进 `UnreachableSamplers.All` 并在 `Src/Test/Functional/AutoTest/Conformance/WinFormsConformance.cs` 加表
- [ ] `memory/modules/TransitionSystem/adapters/winforms.md` + 本文

### 4.4 改 TFM / 包结构

- [ ] `VeloxDev.WinForms.csproj` 的 `TargetFrameworks`（四元组）
- [ ] `skills/veloxdev-create-workflow/references/practices/gui/winforms.md`
- [ ] `VeloxDev.slnx`

## 五、几个「以为能改、其实不该改」的地方

1. **`WorkflowSurfaceBehavior` 的 Win32 样式调用不要摘**：`EnsureClipChildren`/`EnsureComposited` 是自绘画布不闪的前提。
2. **`SurfaceState.PreFilterMessage` 的闸门不要简化**：只接 `WM_MOUSEWHEEL`/`WM_MOUSEHWHEEL`，且要求已附着、宿主未销毁且可见、光标落在宿主矩形内并命中表面；任一放宽都会把别处的滚轮抢来缩放或平移。缩放判定用 `(modifiers & Keys.Control) != 0` 的位测试，别改成只认 `Keys.Control` 的相等比较。
3. **`WS_CLIPCHILDREN` 与 `WS_EX_COMPOSITED` 两个同值常量不要合并**。
