# Templates — 模板包

> **路径约定**：本文的路径都相对 `Src/Templates/`。`workflow-<角色>/` 指某个条目目录，完整形式是
> `VeloxDev.<平台>.Templates/working/content/workflow-<角色>/`。引用 Core、适配器、demo、skill 时写全路径。
> 契约（七个视图角色、附着属性、注册位置）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3。

---

## 一、这是什么，不解决什么

`Src/Templates/` 下是八个 NuGet 包项目：七家平台的条目模板包，加上面向 `VeloxDev.Core.WebAssembly` 的 `VeloxDev.TypeScript.Templates`（见 TypeScript 模板节）。

| 事实 | 依据 |
|---|---|
| 是模板包，不是类库 | 八份 csproj 的 `<PackageType>Template</PackageType>` |
| 不编译 C# | 同文件的 `EnableDefaultCompileItems=false`、`IncludeBuildOutput=false` |
| 与被模板化的代码没有编译期联系 | 八份 csproj 没有任何 `PackageReference` / `ProjectReference`，只有 `<None Include=… Pack="true">` |
| 仍在解决方案里 | `VeloxDev.slnx` 的 `/Templates/` 文件夹列出八个项目 |

模板产物编译不过不会被本仓库任何构建发现。七家共用
`Src/Test/Functional/Harness/verify-workflow-item-templates-all.ps1`
（装包 → 生成七个条目 → 一起编译 → 与镜像比对，并对残留的 `replaces` 占位符报错）；
`verify-workflow-item-templates.ps1` / `verify-jalium-item-templates.ps1` 分别转发到它的
`-Platform WinForms` / `-Platform Jalium`。见 `extension.md` §一。

生成文件的 `xmlns:behaviors` 指向用户必须自己安装的适配器程序集
（如 WPF `workflow-tree-view/TemplateClass.xaml` 的 `assembly=VeloxDev.WPF`）；模板项目自己不引用它。

**不解决什么**：

- **不是 demo**。`Examples/Workflow/<GUI>*/` 才是能跑的；模板里没有树 ViewModel、窗口、入口。
- **不是适配器**。角色机制与平台行为在 `Src/Adapters/VeloxDev.<GUI>/WorkflowSystem/AttachedBehaviors/`；Jalium 的网格装饰器等视觉策略仍在模板。
- **不是一套模板七家共享**。同一角色在七家结构不同（§六）。
- **不是新设计**。每个条目文件是该平台 `Examples/Workflow/<GUI> Trimmed/` 同名文件的改名副本，
  源头与五类机械改动见 `extension.md` §1.1。

---

## 二、七份包共有的形状

| 事实 | 值 |
|---|---|
| `TargetFramework` | `netstandard2.0` |
| `PackageId` | `VeloxDev.<平台>.Templates` |
| `sourceName` | `TemplateClass` |
| `preferNameDirectory` | `false` |
| `tags.type` | `item` |
| `.template.config/` | 每个条目恰好 `template.json` + `dotnetcli.host.json` 两个文件 |
| 条目目录名 | 七个平台同名同集 |

七家的 csproj 位置、content glob、logo 路径与元数据同形：csproj 在
`working/VeloxDev.<平台>.Templates.csproj`（与 `content/` 同级），
`Pack` 的 content glob 为 `content\**\*`，logo 为 `..\..\..\..\Assets\veloxdev-logo.png`，
并带 `PackageReadmeFile`（共用 `Src/Templates/README.md`）。

---

## 三、条目：七个平台 × 七个角色

| 条目目录 | `defaultName` | `shortName` 后缀 |
|---|---|---|
| `workflow-grid-decorator` | `GridDecorator` | `-decorator` |
| `workflow-link-view` | `LinkView` | `-link` |
| `workflow-minimap-overlay` | `MinimapOverlay` | `-minimap` |
| `workflow-node-view` | `NodeView` | `-node` |
| `workflow-slot-view` | `SlotView` | `-slot` |
| `workflow-template-selector` | `TemplateSelector`（WinForms 为 `CustomTemplateSelector`） | `-selector` |
| `workflow-tree-view` | `TreeView` | `-tree` |

- `shortName` 完整形式是 `<平台小写>-v-<后缀>`（`wpf-v-tree`、`jalium-v-decorator`、`winforms-v-minimap`…）。
- `workflow-template-selector` 只暴露 Node / Slot / Link 三个模板属性，没有 `TreeTemplate`。
- `identity` 是 `VeloxDev.<平台>.<角色名>`（如 `VeloxDev.Jalium.WorkflowNodeView`）。
- `primaryOutputs` 列出的路径恰好等于条目目录里除 `.template.config/` 外的全部文件：
  XAML 平台是 `TemplateClass.xaml` + `TemplateClass.xaml.cs`（Avalonia 用 `.axaml`；Razor 是 `.razor` + `.razor.cs`），
  纯代码平台是一个 `TemplateClass.cs`。

---

## 四、用户拿到之后怎么用

**人面向的用户手册在 `skills/veloxdev-create-workflow/references/practices/templates.md`**（安装、七条命令、每个条目的 CLI 别名与默认值、生成后还要写什么）。

| 从代码能核到的事 | 依据 |
|---|---|
| 用户必须自己装适配器包 | §一；`workflow-tree-view/TemplateClass.xaml` 里 `xmlns:behaviors` 的 `assembly=VeloxDev.WPF` |
| 七个条目必须落进同一个命名空间（WPF 的做法是 tree-view 用两个前缀指向同一个 `clr-namespace:TemplateNamespace`） | `workflow-tree-view/TemplateClass.xaml` 的 `xmlns:local` 与 `xmlns:workflowViews`；兄弟类型都用 `workflowViews:` 取 |
| `sourceName: "TemplateClass"` 是全局文本替换的锚：`-n` 同时改文件名、类名、`x:Class` 和别处的引用 | 所有条目的 `template.json` |
| `preferNameDirectory: false` ⇒ 产物不建子目录 | 所有条目 |

---

## 五、跨条目契约：tree-view 按 `defaultName` 引用兄弟

七个条目是一个宿主加六个部件；tree-view 的产物写死了另外六条的 `defaultName`，七家各自用自己语言的写法引用：

| 平台 | 引用写法 | 依据 |
|---|---|---|
| WPF | `workflowViews:NodeView` / `LinkView` / `TemplateSelector` / `GridDecorator` / `MinimapOverlay`（条件：`SlotView`） | `workflow-tree-view/TemplateClass.xaml` 的 `NodeTemplate` / `LinkTemplate` / `TemplateSelector` / `GridDecorator` / `MinimapOverlayName` |
| WinUI | `local:NodeView` / `LinkView` / `TemplateSelector` / `GridDecorator` / `MinimapOverlay`（条件：`SlotView`） | `workflow-tree-view/TemplateClass.xaml` |
| Avalonia | `local:NodeView` / `LinkView` / `TemplateSelector` / `GridDecorator` / `MinimapOverlay`（条件：`SlotView`）；视图模板是 keyed 资源 + 声明选择器，不是隐式 `DataTemplate` | `workflow-tree-view/TemplateClass.axaml` |
| MAUI | `local:NodeView` / `TemplateSelector` / `GridDecorator` / `LinkView` / `MinimapOverlay`（条件：`SlotView`） | `workflow-tree-view/TemplateClass.xaml` 的 `NodeTemplate` / `LinkView` / `PART_MinimapOverlay` |
| Razor | 组件标签 `<GridDecorator>` / `<LinkView>` / `<MinimapOverlay>` / `<TemplateSelector>` / `<NodeView>`（条件：`<SlotView>`） | `workflow-tree-view/TemplateClass.razor` 的 `GridDecorator` / `Minimap` / `TemplateSelector` / `RenderGenericLink` / `RenderGenericNode` / `RenderGenericSlot` |
| WinForms | `local:GridDecorator` / `CustomTemplateSelector` / `MinimapOverlay`；`NodeView` / `SlotView` / `LinkView` 包在 tree 资源的 `DataTemplate` 里由 `ViewPool` 物化；tree code-behind 只有 `InitializeComponent()` | `workflow-tree-view/TemplateClass.xaml` 的资源与 `VisualElement.Name` |
| Jalium | 代码里按 `defaultName` 引用兄弟：`new NodeView()` / `new LinkView()` / `new TemplateSelector()` / `new GridDecorator()` / `new MinimapOverlay()`（条件：`SlotView`），同一个命名空间；选择器同时交给 `ViewPool` 与 `Resources[WorkflowSurfaceBehavior.TemplateSelectorKey]` | `workflow-tree-view/TemplateClass.cs` |

条件项由 `includeMinimap`（`MinimapOverlay`）、`includeSlotTemplate`（`SlotView` / `SlotTemplate`）开关控制；
`includeLinkMenu` 只加菜单资源/片段（见下）。

用户给某一条传了非默认 `-n`，必须回 tree-view 手写照改引用；没有工具会自动改，缺失类型会在编译时报错。

**WinForms 的 tree-view 直接引用全部兄弟类型**：XAML 实例化 `local:GridDecorator`、`local:MinimapOverlay`（`includeMinimap` 时），
资源 `DataTemplate` 引用 `local:NodeView` / `local:SlotView` / `local:LinkView`，并实例化
`local:CustomTemplateSelector`。只生成 tree 会因缺这些兄弟类型编译失败；harness 一次生成七个。

**WinForms 与 minimap 的类型耦合来自 tree 的 `local:MinimapOverlay` 引用（`includeMinimap` 默认 true）**；
`IWorkflowMinimapScrollSource` 声明在适配器
（`Src/Adapters/VeloxDev.WinForms/WorkflowSystem/Platform/IWorkflowMinimapScrollSource.cs`），
由 `WorkflowSurfaceBehavior` 与 `WorkflowMinimapOverlay` 引用，模板侧不出现该接口名。

**可见集在标记/代码里绑**：WinForms、WPF、WinUI、Avalonia、MAUI 的 `PART_Canvas` 都把
`behaviors:ViewPool.ItemsSource` 绑到 `Helper.VisibleItems`（MAUI 走 `BindingContext.Helper.VisibleItems`），
WinForms/WPF/WinUI/Avalonia/MAUI 也都设 `ViewPool.TemplateSelector`；
MAUI 由适配器的 `ViewLinkLayer`（`IsActive=true`、`Handles` 判连线）在入队前挡掉连线，交给共享 overlay 画；
Jalium 在 tree 的 `DataContextChanged` 里 `ViewPool.SetItemsSource(canvas, tree.GetHelper().VisibleItems)`
（`workflow-tree-view/TemplateClass.cs`）——给的是可见集，不是全量 `Nodes`；
Razor 的 `Items="Tree.GetHelper().VisibleItems"` 在 `workflow-tree-view/TemplateClass.razor` 的 `TemplateSelector` 上。

**`workflow-tree-view` 带连线的右键菜单**：

- 条目声明在模板里：WPF / Avalonia / WinUI / MAUI 是 tree 资源里的空 `ContextMenu` / `MenuFlyout`（键 `LinkContextMenu` 或 `WorkflowTreeMenu`）；
  WinForms 是根上的 `LinkMenuKey="LinkContextMenu"` + 资源里的空 `VisualContextMenu`；
  Jalium 在构造函数里 `Resources["LinkContextMenu"] = new ContextMenu()`；
  Razor 是 `<WorkflowSurfaceBehavior>` 下的空 `<LinkMenu Context="link">` 片段，条目是其中的带 `@onclick` 按钮（Trimmed demo 的
  `Examples/Workflow/Blazor Trimmed/Demo/Components/Workflow/TreeView.razor` 给出示例）。
- 接线在适配层：WPF / Avalonia / WinUI / MAUI / WinForms 只多一行附着属性
  `behaviors:WorkflowSurfaceBehavior.LinkMenuKey="…"`，Jalium 在代码里 `SetLinkMenuKey(this, "…")`，
  适配器按这个键/片段取菜单并包办订阅、定位、弹出、开合上报。XAML 五家的 tree code-behind 因此只剩 `InitializeComponent()`；
  Razor 的 tree 只声明参数；Jalium tree 类另有 `CanvasTransform` 镜像属性（`adapters/jalium.md`）。
- 菜单挂在 tree-view 而不是 link-view：弹出需要屏幕坐标与树的交互源。
- 弹出前菜单上下文是那条连线：WPF / Avalonia 设 `DataContext`，MAUI 设 `BindingContext`；
  WinUI 逐条设 `MenuFlyoutItem.DataContext`（`MenuFlyout` 没有 `DataContext`）；
  条目写 `Command="{Binding DeleteCommand}"` 即成一个新动作。Avalonia 的资源里没有 `x:DataType`，
  而模板项目默认开编译绑定，新增条目要写 `{ReflectionBinding …}`，不能退回 `Click`。
  WinForms 的条目在 tree 资源的 `VisualContextMenu` 上增删（`VisualMenuItem` / `CommandPath`）；
  Jalium 的条目在资源里的 `ContextMenu` 上增删；Razor 条目保留内联 `@onclick`。
- **MAUI 的一份菜单有两副面孔**：Windows 上把声明的 `MenuFlyout` 翻成原生 flyout；非 Windows 没有任意点弹出，
  翻成由适配器搭的浮层（`WorkflowSurfaceBehavior.EnsureLinkMenuLayer`）。非 Windows 的「请求菜单」手势是长按
  （`LongPressDelay = 500` ms，位移超过 `LongPressMoveSlop = 8` 设备无关单位即取消），由链接层翻译成一次合成右键。
- 菜单不会活得比它指着的那条线久：树发 `LinkRemoved` 时适配器收自己那份菜单（接线在适配层，模板不参与）。
- 模板里的注释一律英文，只标扩展点、一行说清（见 `code-comment-specifications.md` §五）。

Jalium tree 还在构造函数里引用 `NodeView` / `LinkView` / `TemplateSelector` / `GridDecorator` / `MinimapOverlay`（及条件的 `SlotView`），
少生成对应条目就编译不过；见 `adapters/jalium.md`。

---

## 六、平台族：同一条目在七家的结构差异

跨平台抄模板前先确认两边同族。

### 轴 1 · 标尺默认厚度：28 与 36

| 值 | 平台 | 依据 |
|---|---|---|
| **28** | WPF、Avalonia、WinUI、MAUI、Razor、WinForms | WPF/Avalonia/WinUI/MAUI `workflow-grid-decorator/TemplateClass.cs` 的 `RulerThicknessProperty`（MAUI 为 `BindableProperty`）；Razor `workflow-grid-decorator/TemplateClass.razor.cs` 的 `RulerThickness`，tree-view 又写死 `RulerThickness="28"`（`workflow-tree-view/TemplateClass.razor`）；WinForms `workflow-grid-decorator/TemplateClass.cs` 的 `RulerThicknessProperty`（默认 `28d`），tree-view 也显式传 `RulerThickness="28"` |
| **36** | Jalium | `workflow-grid-decorator/TemplateClass.cs` 的 `DefaultRulerThickness = 36`（同时是 `RulerThickness` DP 默认值） |

这个数字在别处的引用方式分三种：

- **绑定式**（改厚度自动跟随）：WPF / Avalonia / WinUI 在 tree-view 里把 `TranslateTransform` 的 X/Y 绑到
  `PART_GridDecorator` 的 `RulerThickness`；MAUI 把 `PART_RulerOffsetHost` 的 `TranslationX/Y` 绑到它。
- **复制式**（改厚度必须手改）：Razor 的 tree-view 写死 `RulerThickness="28"`，与 grid-decorator 的默认值分开；
  WinForms tree-view 写死 `RulerThickness="28"`，覆盖 grid-decorator 的 `28d` 默认值。
- **单一来源**：Jalium 的 36 只在模板的 grid-decorator 一处。

### 轴 2 · 连线用什么方式画：四族

| 族 | 平台 | 依据 |
|---|---|---|
| **立即模式**：继承可覆写绘制入口的元素，XAML 只是空壳 | WPF、Avalonia、Jalium、WinForms | WPF `workflow-link-view/TemplateClass.xaml` 是空 `<UserControl>`，几何在 `.xaml.cs` 的 `OnRender`；Avalonia 是空 `<Control>`，`Render` 在 code-behind；Jalium 是纯代码 `UserControl`，几何在 `.cs` 里算、自盒化（`WorkflowLinkBounds.Apply`）并 `PublishCurve`；WinForms 是视觉 `UserControl` + `.xaml.cs`，`OnRender` 画 cubic 并 `PublishCurve` |
| **保留式几何在代码里构造**：XAML 空壳，`Path` + `PathGeometry` 在构造函数里 new | WinUI | `workflow-link-view/TemplateClass.xaml` 的 `Clip="{x:Null}"`；`TemplateClass.xaml.cs` 的 `_path` / `_pathGeometry` / `_pathFigure` 字段在构造里创建并 `Children.Add`。平台原因见 `memory/modules/WorkflowSystem/adapters/winui.md` §二·L2 |
| **标记语言里的元素 + 代码给几何字符串** | Razor | `workflow-link-view/TemplateClass.razor` 的 `<svg>` + `<path d=…>`；虚线 `stroke-dasharray="@dash"`（`EffectiveIsVirtual` 为 true 时 `"6 4"`，false 时 `none`）；`data-veloxdev-link-curve="1"` 是给适配器缩放 JS 认的标记 |
| **复用适配器的视口级图层** | MAUI | `workflow-link-view/TemplateClass.xaml` 直接放 `behaviors:WorkflowLinkOverlay`；一个表面只放一个 link 层（每条线一个 `GraphicsView` 会在深缩放下超出 Win2D 纹理上限并静默消失） |

**连线的绑定属性七家统一**（DP / BindableProperty）：`StartLeft` / `StartTop` / `EndLeft` / `EndTop` / `CanRender` / `IsVirtual` /
`LineColor` / `LineThickness`。MAUI 是显式例外（单 overlay，改用 overlay 级属性，见
`item-template-specifications.md` §6.1）；Razor 的端点属性是可选覆盖，默认从模型读。

WPF 的 tree-view 给 `LinkView` 绑了 `Width/Height` 到 `PART_Canvas` 的 `ActualWidth/ActualHeight`；
WinUI 的 tree-view 故意不绑，注释写明 `Do not bind Width/Height here; LinkView sizes its own box.`
（`workflow-tree-view/TemplateClass.xaml` 的 `LinkTemplate`）。两者最终都在代码里画，盒子来源相反。

### 轴 3 · minimap：适配器画，模板给可重写钩子

七家都是薄壳调色板，并各自留一个空的绘制覆写（默认只调 `base`），底层绘制全在适配器：

| 平台 | 覆写入口 |
|---|---|
| WPF / Avalonia / Jalium | `protected virtual void DrawMinimap(DrawingContext, MinimapDrawContext)` |
| WinUI | `protected virtual void DrawMinimap(MinimapDrawContext)` |
| WinForms | `protected virtual void DrawMinimap(Graphics, MinimapDrawContext)` |
| MAUI | `protected virtual void DrawMinimap(ICanvas, MinimapDrawContext)` |
| Razor | 适配器组件的 `DrawMinimap` render fragment（组件不能覆写渲染树） |

`MinimapDrawContext`（`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Surface/MinimapDrawContext.cs`）带树、
内容/视口包围盒、节点世界矩形、预映射的节点/视口矩形、拟合原点与比例、圆角；
小地图元素铺满表面，`AvailableRight/Top/Bottom` 与 `MinimapMargin` 一起进 context，
默认绘制用 `GetMinimapRect(min)` 放小地图，命中/拖拽只认这个矩形。

**WinForms 除 minimap 外不是「基类 + 派生」**：tree / node / slot / link 是视觉 `UserControl`（基类 `Easel.Visuals.Controls.UserControl`），
由 `ViewPool` 物化、`DataTemplate` 定位，`WorkflowSlotLayoutBehavior` 写锚点，`LinkView` 自己发布曲线；
grid / selector 是纯 `.cs`，minimap 是适配器 `WorkflowMinimapOverlay` 的薄派生。
颜色解析统一走 `XamlRuntime.ParseColor`（minimap 经基类 `ParseColor`）。

`node-view` 收掉的只有机制（绑定/定位/折叠/反射读名字），卡片视觉是用户的设计。

**Jalium 是代码优先（单文件 C# 视图类）**：适配器不提供可继承基类（minimap 除外），角色落成附着行为
（见 `memory/modules/WorkflowSystem/adapters/jalium.md` §一），模板是四个 `.cs` 视图类（tree / node / slot / link）
+ 三个纯 `.cs`（grid-decorator / minimap-overlay / template-selector）。
校验：`Src/Test/Functional/Harness/verify-workflow-item-templates-all.ps1 -Platform Jalium -Strict`。见 `extension.md` §4.1。

---

## 七、静默失败清单

### 7.1 一批「命令行收得下、什么也不替换」的 symbol

`template.json` 里的 symbol 若 `type: parameter` 而没有 `replaces`，`dotnet new --help` 会列出、命令行能传、不报错、也不替换任何文本。
分布如下；`slotPath` 七家都有，其余按家：

| 平台 | 条目 | 空转的 symbol |
|---|---|---|
| 七家 | `workflow-slot-view` | `slotPath`（槽口统一画 `Ellipse` / `<circle>`，路径值只作 CLI 兼容） |
| Razor | `workflow-slot-view` | `slotBackground` |
| Razor | `workflow-grid-decorator` | `gridBackground`、`minorGridColor`、`majorGridColor` |
| Razor | `workflow-tree-view` | `surfaceBorderBrush`、`surfaceBorderThickness`、`surfaceCornerRadius` |

这批参数的 `description` 自陈 `Accepted for cross-GUI CLI parity; <这家为什么没有消费者>`，是刻意的跨 GUI 契约
（`skills/veloxdev-create-workflow/references/practices/templates.md` 的 "The style contract" 一节）：
七家接受同一套参数名、同一套默认值，命令行因此能在 GUI 之间原样搬。删参数会让 `dotnet new` 报未知参数。

`slotColor` / `slotBorderColor` 七家都有 `replaces`；`slotPath` 七家都没有，模板不解析 SVG 路径。

### 7.2 条件指令按文件类型换注释符

模板引擎按扩展名识别条件语法：`.xaml` / `.axaml` 用 `<!--#if (symbol) -->`，`.razor` 用 `@*#if (symbol)*@`，
`.cs` 用 `#if (symbol)`。写成 `//#if` 的 XAML / Avalonia / Razor 不会被处理，指令原样留在生成文件里并让编译失败。
`.xaml` 的指令可以放在开始标签的属性之间——引擎先剥指令，XML 解析器看不到它们。

### 7.3 可选 symbol：设计尺寸与树的附加部件

| 条目 | symbol | 默认 | 说明 |
|---|---|---|---|
| `workflow-node-view` | `designWidth` / `designHeight` | 260 / 180 | 卡片设计尺寸与缩放除数；MAUI 只按宽度缩放，只有 `designWidth` |
| `workflow-tree-view` | `includeMinimap` / `includeLinkMenu` | true | `false` 时删掉对应元素/资源/键（Razor 删片段子项） |
| `workflow-tree-view` | `includeSlotTemplate` | false | `true` 时给树资源与 selector 加 `SlotTemplate`；WinForms 已自带，不提供该参数 |

默认值必须让生成结果与 `Examples/Workflow/<GUI> Trimmed` 的镜像逐字一致；只有非默认组合才改变生成物。

### 7.4 Avalonia 的 tree-view 生成出来就编译不过

`workflow-tree-view/TemplateClass.axaml` 设置 `x:DataType="vm:TreeViewModel"`，`xmlns:vm="using:TemplateNamespace"`，
文件头注释写着 `generate the sibling views, then set x:DataType to your tree VM and update the local type names.`。
`vm:TreeViewModel` 不是模板生成的类型，是用户自己的树 ViewModel；生成即编译失败是设计（逼用户填对类型），不是缺陷。node-view 则用 `x:CompileBindings="False"` 并附 TODO，让用户换成具体 `x:DataType`。

### 7.5 插槽状态着色：框架与模板都不做

槽模板是一个 `Ellipse`（Razor 是 `<circle>`），`Fill` / `Stroke` 直接用 `slotColor` / `slotBorderColor`，不读 `State`。
`ISlotComponent.State` 是普通可观察属性；要按状态改外观的宿主自己订 `PropertyChanged`，框架不提供配色转换器、palette，
也没有 `StateChanged` 事件。

WPF / Avalonia / WinUI / MAUI / WinForms 的 slot-view code-behind 只有 `InitializeComponent()`；
Razor 只声明参数（`IconSize = 20`、`SlotSize`），不订 `PropertyChanged`；Jalium 构造函数自建 `Ellipse` 并启用连接行为。

### 7.6 渲染就绪门：各家的落点

契约是 `WorkflowSystem/extension.md` 那条「连线视图首行过渲染就绪门，不画的路径要 `PublishCurve(null)` 收回」。

| 平台 | 写法 | 位置 |
|---|---|---|
| WPF | `link.IsRenderReady()`；两个早退分支先 `PublishCurve(null)` | `Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-link-view/TemplateClass.xaml.cs` 的 `OnRender` |
| Avalonia | `link.IsRenderReady()`；未就绪时 `PublishCurve(null)` | `workflow-link-view/TemplateClass.axaml.cs` 的 `Render` / `RefreshGeometry` |
| Jalium | `!link.IsRenderReady()` 早退；`Refresh` 里另有 `double.IsNaN` 守卫 | `Src/Templates/VeloxDev.Jalium.Templates/working/content/workflow-link-view/TemplateClass.cs` 的 `Refresh` |
| Razor | `WorkflowSlotUpdateGate.IsLinkRenderReady(link)`；另有 `double.IsNaN` 守卫 | `workflow-link-view/TemplateClass.razor.cs` 的 `BuildCurve` |
| WinForms | `!CanRender` 或 `!link.IsRenderReady()`；不满足时 `PublishCurve(null)` | `Src/Templates/VeloxDev.WinForms.Templates/working/content/workflow-link-view/TemplateClass.xaml.cs` 的 `OnRender`；`CanRender` 由 `LinkTemplate` 绑到 `IsVisible` |
| WinUI | `CanRender && 四个端点非 NaN`，不满足时发布 `null` | `Src/Templates/VeloxDev.WinUI.Templates/working/content/workflow-link-view/TemplateClass.xaml.cs` 的 `UpdatePath` / `PublishCurve` |
| MAUI | 无 per-link 视图；overlay 的 `TryGetEndpoints` 失败时跳过绘制 | 适配器 `WorkflowLinkOverlay` |

### 7.7 WinForms 少生成一条兄弟条目 ⇒ 编译不过

WinForms tree-view 的编译期兄弟包括 `GridDecorator`、`CustomTemplateSelector`、`NodeView`、`SlotView`、`LinkView`
（后三者包在 tree 资源的 `DataTemplate` 里），以及 `includeMinimap` 默认打开时的 `MinimapOverlay`
（`workflow-tree-view/TemplateClass.xaml` 的 `local:MinimapOverlay`）。`includeMinimap=false` 会移除这条引用。
与 §7.4 不同，这个耦合没有注释标明，只能读代码发现。

---

## 八、调色板与连线：模板默认值

模板默认配色是 `template.json` symbol 的 `defaultValue`，七家同名 symbol 取值一致（例外见下）：

| 用途 | 值 |
|---|---|
| 画布底 / 边框 | `#1E1E1E` / `#33FFFFFF`（1px；圆角默认 3，WinForms 为 0） |
| 次网格 / 主网格 / 轴 / 刻度 / 分隔 | `#2A2D2E` / `#3A3D40` / `#4D4D4D` / `#555555` / `#3A3D40` |
| 标尺底 / 标尺字 | `#C8252526` / `#888888` |
| 节点卡 底 / 字 / 边 | `#DDFFFFFF` / `#DD1E1E1E` / `#331E1E1E` |
| 槽位 填充 / 描边 | `#DD1E1E1E` / `#FFFFFFFF` |
| 连线 | `#DDFFFFFF`，粗 2 |
| 小地图四色 | `#331E1E1E` / `#DC94A3B8` / `#DC38BDF8` / `#F0FFFFFF` |

WinForms tree-view 的 `surfaceCornerRadius` 默认是 `0`；node-view 另有 `surfaceBackground`（默认 `#FF1E1E1E`）。

改配色的落点：网格与标尺集中在各家的 `WorkflowGridDecorator`（WinForms 在模板的 `workflow-grid-decorator/TemplateClass.cs`，
标尺由它的视口固定层画；Razor 在适配器 `WorkflowGridDecorator.razor.cs` 加 surface）；连线默认色一般在各家自己的连线视图里；
MAUI 模板没有本地连线视图，用的是适配器的 `WorkflowLinkOverlay.cs`；WinForms 的默认色在 `workflow-link-view` 的视觉视图
与 tree 的 `LinkTemplate` / `WorkflowSurfaceBehavior.SetVisualLinkColor` 里。

**模板与 Trimmed demo 的连线不画箭头**：一条平线 + 悬停高亮。Avalonia Trimmed 的
`Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/LinkView.axaml.cs` 在 `OnPointerEntered` / `OnPointerExited`
画一圈白色 halo（`(color, 0.25)`、`thickness + 6`）；WPF Trimmed 的 `LinkView` 由 `HighlightColor` / `IsHighlighted` 做同类效果。
动的光带只在部分非 Trimmed demo 里，例如 Avalonia 的
`Examples/Workflow/Avalonia/Demo/Views/Workflow/PolylineCurveView.axaml.cs`（沿曲线裁剪几何做「彗星拖尾」，`TailFraction = 0.30`）——
不在模板、也不在 Trimmed demo 里。`BezierCurveView` 仓内只有 Avalonia 非 Trimmed demo 的
`BezierCurveView.axaml(.cs)`，被 `WorkflowView.axaml` 引用。

---

## 九、视图层的三个坑：端口被裁一半、命中面缺失、`Slot.State` 静默失败

### 9.1 端口有一半骑在卡外，上方不能有裁剪面

端口宽 32 设计单位（EnumSelector 的输出列表里 24），外溢一半骑在卡边上。任何 `ClipToBounds="True"` 的祖先都会切掉外侧那一半。

当前 Avalonia demo 的做法（`Examples/Workflow/Avalonia/Demo/Views/Workflow/`）：

- 三处端口都带 `ZIndex="6"`：`ControllerView.axaml` 的 `SlotView` 自己带；`TimerNodeView.axaml` 与 `EnumSelectorNodeView.axaml` 用根 `Grid` 作宿主层。端口因此不被卡面盖住。
- `EnumSelectorNodeView.axaml` 的 `Border Grid.Row="1" ClipToBounds="True"` 只包滚动内容（输出列表的 `StackPanel` Margin 14），
  输入端口宿主是与它同级的根 `Grid`；输出列表里的 24 宽端口外溢 12，仍在 `Border` 内 2 单位，够用。
- `PythonNodeView.axaml` 用三个相等的 N 把端口留在滚动视口内：`ScrollViewer` Margin `-12`、`ItemsControl` Margin `12`、
  端口 Margin `-12`（左右各一份，当前端口 24 ⇒ N = 12）。N 必须等于端口尺寸的一半。

**核查方法**：沿端口往上数祖先，只要有一个 `ClipToBounds="True"` 就是错的。

### 9.2 删掉 `SlotView` 的命中面会静默丢掉交互

`Examples/Workflow/Avalonia/Demo/Views/Workflow/SlotView.cs` 是纯代码视觉类（没有 `.axaml`），构造函数里做了两件不报错的事：

- `WorkflowSlotConnectionBehavior.SetIsEnabled(this, true)` —— 给控件挂连接手势（`Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` 的 `OnIsEnabledChanged`）；没有它端口拖不出连线。
- 把控件自己的 `Background` 与子 `Border` 都填成 `Color.FromArgb(1, 0, 0, 0)` —— 端口的命中测试面；没有它指针事件到不了控件。

两样都在构造函数里，卡片不必重复。类注释说明：标记语言控件的根附着属性与 `Background` 若随 axaml 一起去掉，端口就收不到指针事件；
标记语言控件改自绘时会连带丢掉根元素上的附着属性、`Background` 与 `x:Name`。

### 9.3 输出槽的 `State` 只能从槽自己的 DataContext 读

输出槽在 `DataTemplate` 里（`ItemsSource="{Binding OutputSlots.Items}"`），那个 `DataTemplate` 的 DataContext 是包装项
（成员是 `Slot` 与 `Name`）。槽视图元素上写 `DataContext="{Binding Slot}"` / `BindingContext="{Binding Slot}"`，
此后它的上下文就是槽自己——槽内部统一写 `{Binding State}`。

在同一元素上再写 `SlotState="{Binding Slot.State}"` 会失败：DataContext 已被改成槽 VM，这一行改在槽 VM 里求值，
而 `ISlotComponent` 没有 `Slot` 成员 ⇒ 绑定失败、槽永远拿不到状态，且不报错。七家模板的 node-view 都不传 `SlotState`；
槽视图用的是模板固定色（§7.5）。

---

## 十、我要改 X → 打开哪个文件

| 我要改 | 先打开 |
|---|---|
| 某平台某个部件生成后长什么样 | 那一条目目录下的 `TemplateClass.*` |
| 外壳结构（`PART_*` 嵌套、绑定关系） | 该平台的 `workflow-tree-view/TemplateClass.*` |
| 标尺厚度 | 该平台 `workflow-grid-decorator` 的 `RulerThickness`（WinForms 还要改 `workflow-tree-view/TemplateClass.xaml` 的 `RulerThickness="28"`；Razor 还要改 `workflow-tree-view/TemplateClass.razor` 的 `RulerThickness="28"`） |
| 条目对外的 CLI 参数 | 该条目 `Src/Templates/*/working/content/*/.template.config/template.json` 的 `symbols`（没有 `replaces` 就是 §7.1）+ `dotnetcli.host.json` 的 `symbolInfo` |
| 条目名 / 命令名 / 默认类名 | `.template.config/template.json` 的 `identity` / `shortName` / `defaultName`，并回头查 tree-view 里对它的引用（§五） |
| 新增一个平台 | `extension.md` §三 |

---

## 十一、TypeScript 条目包（非七家适配器）

`VeloxDev.TypeScript.Templates` 面向 `VeloxDev.Core.WebAssembly`，七个条目同名同短名前缀 `ts-v-`。六个有 DOM 的角色各产出三件套 `TemplateClass.html` + `TemplateClass.css` + `TemplateClass.ts`（`workflow-template-selector` 只有 `TemplateClass.ts`）；`primaryOutputs` 列出全部三件套。

- `.ts` 模块顶层 `await loadViewTemplate(new URL('./TemplateClass.html', import.meta.url), new URL('./TemplateClass.css', import.meta.url))`，`createElement()` 克隆 `template.content.firstElementChild` 再绑定子节点；`TemplateClass`/`TemplateClass.html`/`TemplateClass.css` 都靠 `sourceName` 替换成用户名字；模板 CSS 用 `veloxdev-ts-*` 前缀、数据属性用 `data-veloxdev-*`，子节点查询随同一名前缀。
- `workflow-tree-view` 的 TS 与 `Examples/Workflow/TypeScript Trimmed/src/WorkflowTreeView.ts` 同构（兄弟类型名换成 `GridDecorator`/`MinimapOverlay`/`TemplateSelector`/`NodeView`/`SlotView`/`LinkView`），节点选择经 `SurfaceViewBase` 的 `selection.*` 写入 Core 通道，Escape 走 `escape()`（`input.escape`）；七个生成文件落同一目录时一起通过 `tsc --noEmit`。
- 该包不在 `verify-workflow-item-templates-all.ps1` 的 `-Platform` 枚举里（它编译 C# 平台并比对镜像）；TypeScript 侧目前只能手工生成后跑 `tsc --noEmit`。
