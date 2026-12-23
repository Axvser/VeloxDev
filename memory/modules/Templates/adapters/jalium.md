# Templates — Jalium

> **Jalium 的模板是代码优先的：每个视图条目产出单个 `.cs` 类，没有 `.jalxaml`。** 表面侧机制以
> [WorkflowSystem/adapters/jalium.md](../../WorkflowSystem/adapters/jalium.md) 为准。
>
> 契约（七角色、附着属性、注册位置）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> 包结构与跨平台族划分在 `../architecture.md` 与 `../extension.md`。
> **路径写法**：下文裸文件名都相对 `Src/Templates/VeloxDev.Jalium.Templates/working/content/`；
> 提到 demo 时相对仓库根的 `Examples/Workflow/Jalium Trimmed/`；引用别处一律写全路径。

代码目录：`Src/Templates/VeloxDev.Jalium.Templates/working/content/workflow-<角色>/`
（csproj 与 `content/` 都在 `working/` 下，七家同形）。

---

## 一、这一家的条目产出什么形状

七个条目各产出一个 `.cs` 文件：tree / node / slot / link 是 `UserControl` 视图类，
grid-decorator / minimap-overlay / template-selector 是 `Grid` / `WorkflowMinimapOverlay` / `DataTemplateSelector` 的派生类。
node 的输出槽面板用 `VirtualizingStackPanel`，模板在构造函数上标 `[DynamicDependency]` 与 `[UnconditionalSuppressMessage]`；
demo 另带 `Examples/Workflow/Jalium Trimmed/Demo/ILLink.Descriptors.xml`。

| 条目 | 产物 | 扮演什么 | 关键锚点 |
| --- | --- | --- | --- |
| tree-view | `UserControl` + 构造函数 | 表面：建 Border / GridDecorator / ScrollViewer / Canvas / Minimap；`RegisterName` 注册 `PART_*`；根上设 `WorkflowSurfaceBehavior.*`；代码构造 node/link `DataTemplate` 与 selector | `RegisterName`、`WorkflowSurfaceBehavior.*`、`ViewPool.SetTemplateSelector`、`Resources[WorkflowSurfaceBehavior.TemplateSelectorKey]`、空 `LinkContextMenu` |
| node-view | `UserControl` + 构造函数 | 卡片：`Viewbox` + 设计尺寸 `Grid`（`TemplateNodeDesignWidth` × `TemplateNodeDesignHeight`，默认 260×180）；`PART_InputSlot` / `PART_OutputSlots` 注册后交给 `WorkflowSlotLayoutBehavior`；标题栏挂 `WorkflowNodeDragBehavior` | `RegisterName`、`WorkflowSlotLayoutBehavior.*`、`Viewbox` / 设计尺寸 `Grid`、`WorkflowNodeDragBehavior` |
| link-view | `UserControl` + 绘制 | 连线：端点 DP + `MinimumPull`；`Refresh` 从模型同步端点、`WorkflowLinkBounds.Apply` 自盒化、`UpdateGeometry` 烘焙、`OnRender` 画 | 端点 DP、`SyncEndpoints`、`Refresh`、`OnRender` / `UpdateGeometry` |
| grid-decorator | `sealed class TemplateClass : Grid, IWorkflowGridDecorator` | 网格/标尺：两面自绘子层、静态调色笔刷、`GridSpacing` / `MajorLineEvery`；刻度层 `Name = "PART_RulerOverlay"`；`OffsetsChanged` 供宿主 HUD 镜像四个偏移 | 类声明、`DefaultRulerThickness = 36`、`ScrollOffsetX/Y` / `ContentOffsetX/Y`、`DrawGrid` / `DrawRulers` |
| slot-view | `UserControl` + 构造函数 | 端口图形：一个 `Ellipse`，颜色来自模板符号；`WorkflowSlotConnectionBehavior` | `Ellipse`、`WorkflowSlotConnectionBehavior` |
| minimap-overlay | `class TemplateClass : WorkflowMinimapOverlay` | 薄派生：构造器设四色 | 类声明、构造器里的四色 |
| template-selector | `sealed class TemplateClass : DataTemplateSelector` | 分派：三个 `DataTemplate?` 属性 + `SelectTemplate`，缺了抛 | 类声明、属性、`SelectTemplate` |

三条推论：

1. **视图类就是标记。** 构造函数建树、设附着行为、注册具名部件；没有 `InitializeComponent()`，也没有 XAML 解析阶段。
2. **`grid-decorator` 是 `.cs` 且不派生适配器基类**；其余六家不派生适配器基类；`minimap-overlay` 派生 `WorkflowMinimapOverlay`。
3. **`selector` 条目是 `DataTemplateSelector` 的派生类**；tree 在代码里把 node/link 模板塞进去，并把它同时交给 `ViewPool` 与 `Resources["WorkflowTemplateSelector"]`。

---

## 二、模板里必须手写的接线

### 2.1 命名作用域

`Name` 赋值不会进入 namescope；`FrameworkElement.FindName`（`WorkflowSurfaceBehavior.ResolvePart`、
`WorkflowSlotLayoutBehavior.FindNamedSlot`、`WorkflowMinimapOverlay`）只认 `RegisterName` 登记的名字。

```csharp
var scope = new NameScope();
NameScope.SetNameScope(this, scope);
RegisterName("PART_ScrollViewer", scrollViewer);
```

### 2.2 表面 = 构造函数 + 附着行为

tree 的构造函数装配表面并设 `WorkflowSurfaceBehavior.*`；画布手势、命中、虚拟化、菜单、`ZoomPin` 都在适配器行为里。
tree 在构造函数里把选择器放进 `Resources[WorkflowSurfaceBehavior.TemplateSelectorKey]`：
`BindTree` 会按这个固定键再取一次，只设 `ViewPool.TemplateSelector` 不够。

### 2.3 `DataTemplate` 由代码构造

`ViewFactory` 用 `DataTemplate.LoadContent()` 建视图。模板侧用无参 `DataTemplate` + `SetVisualTree`：

```csharp
var template = new DataTemplate();
template.SetVisualTree(() => new NodeView());
```

node-view 的输出槽用 `ItemsPanelTemplate`（`SetVisualTree(() => new VirtualizingStackPanel())`）与一个返回 `OutputSlotView` 的
item template；`OutputSlotView` 读 `IConditionalSlot`：把 `conditional.Slot` 交给内层 `SlotView.DataContext`，槽布局行为才能沿容器找到它。

### 2.4 跨条目的编译期耦合

tree 直接引用 `NodeView` / `LinkView` / `TemplateSelector` / `GridDecorator` / `MinimapOverlay`（条件：`SlotView`）；
node 直接引用 `SlotView`。只生成 tree 或只生成 node 会 CS0246，与 WinForms 同源（见 `../architecture.md` §五）。
node / link 不引用 tree 类型：它们通过附着属性 `WorkflowSurfaceBehavior.GetCanvasTransform(host)` 从祖先读取变换
（见 §2.6），不用反射。

### 2.5 符号是内联进表达式的

| 写法 | 含义 |
| --- | --- |
| `new Thickness(TemplateNodeBorderThickness)` / `new CornerRadius(TemplateNodeCornerRadius)` | 默认 `1` / `6`，必须是合法 C# |
| `ParseColor("Template…Color")` / `ParseBrush("Template…Color")`（走 `ColorConverter.ConvertFromString`） | 颜色一律是字符串；调色板是静态字段，不是 DP |
| `GridSpacing` / `MajorLineEvery` 的 DP 默认值 | `TemplateGridSpacing` / `TemplateMajorLineEvery`，默认 `40d` / `5` |

给数值符号传非数值（如 `40px`）会在构建时失败，`dotnet new` 只做文本替换。

### 2.6 画布变换与端点

- tree 的 `PushCanvasTransform` 与适配器都遍历 `Canvas.Children` 把 `CanvasTransform` 写进子视图的 `RenderTransform`。
- node / link 在 `DataContextChanged` / `Loaded` 时沿视觉树向上找 `GetCanvasTransform(host)` 读一次当前变换；池化后重新绑定时再执行。
- link 的 `StartLeft/Top`、`EndLeft/Top` 仍是公开扩展点，但 tree 不绑定它们；`Refresh` 从 `Sender.Anchor` / `Receiver.Anchor`
  同步，用 `_syncingEndpoints` 守卫挡住 DP 回调的重入。

---

## 三、这一家模板特有的坑

### P1 · 没有空转 symbol

`slotPath` 是刻意的 parity 参数，只有 `defaultValue`、没有 `replaces`；其余 symbol 都带 `replaces`。颜色与数值都落在代码表达式里。

### P2 · 标尺厚度 `36` 的单一来源在模板的 grid-decorator

权威常量是 `workflow-grid-decorator/TemplateClass.cs` 的 `DefaultRulerThickness = 36`（同时是 `RulerThickness` DP 默认值）；
表面读 `IWorkflowGridDecorator.RulerBand`，拿不到装饰器才兜底 `36d`。本家没有绑定式的那条路。

### P3 · 插槽颜色是模板固定色

`workflow-slot-view/TemplateClass.cs` 的 `Ellipse.Fill/Stroke` 直接用颜色符号；模板不读 `State`，要按状态改外观由宿主自己订。

### P4 · link-view 的自盒化：助手在适配器，调用在模板

`WorkflowLinkBounds.Apply` 在适配器；模板的 `Refresh()` 必须在正确时机调用它。Jalium 渲染器按布局盒决定是否画子元素
（`Visual.ShouldRenderChild`），盒外的曲线会被静默丢弃，症状是深缩放时连线消失。盒是渲染提示，不是命中面；
命中走 `PublishCurve` 发布的曲线。

### P5 · 深缩放守卫在表面行为里

`ZoomPin`（250 ms）+ `NotifyZoomCommitted` 在 `WorkflowSurfaceBehavior`；模板与宿主都不调用。
少了它，缩放后要等 helper 的脏计时器才重算可见集。

### P6 · 与 Jalium 自带类型的撞名

`Size` / `Offset` / `Anchor` 与 `Jalium.UI` 重名；`TreeView` 与 `Jalium.UI.Controls.TreeView` 重名。
demo 在 `Examples/Workflow/Jalium Trimmed/Demo/Views/MainView.cs` 用 `using` 别名
（`using TreeView = Demo.Views.Workflow.TreeView;`、`using Size = VeloxDev.WorkflowSystem.Size;`）并全限定冲突类型。

### P7 · 初始尺寸/兜底在表面行为里

`CanvasWidth/Height = 2000` 只是下界；视口同时挂 `ScrollChanged` 与 `SizeChanged`（Jalium 可能不为视口尺寸变化发 `ScrollChanged`）。

### P8 · 裁剪版必须保留节点显示名的 public 成员

node-view 的输入/输出槽通过 `INodeComponent.Slots` 与 `IConditionalSlotRegistry` 读取，不走反射；
走反射的只有节点显示名 `Name`（`ReadMember` 的 `GetProperty("Name")`）。`PublishTrimmed` 的宿主必须保留该 public 属性；
demo 的 `Examples/Workflow/Jalium Trimmed/Demo/ILLink.Descriptors.xml` 保留 `NodeViewModel` 与 `Demo.Views.Workflow.TreeView`。
`CanvasTransform` 走附着属性，不依赖反射。

### P9 · 模板解析失败是静默的

`ViewFactory` 的三处查找（选择器 → 视觉树资源 → `Application.Resources`）都落空时返回 `null`，
池按类型记一次不支持后跳过。代码化视图把「构造失败」变成异常，但 selector 仍可能返回 `null`：
先查 `Resources["WorkflowTemplateSelector"]` 与 `ViewPool.TemplateSelector`。
（依据：`Src/Adapters/VeloxDev.Jalium/WorkflowSystem/ViewHosting/ViewFactory.cs` 的 `FindTemplate`。）

---

## 四、指路

| 结论 | 在哪 |
| --- | --- |
| 表面侧机制（自盒化根因、`CanvasTransform` 通道、`ZoomPin`、手势/命中/菜单） | `memory/modules/WorkflowSystem/adapters/jalium.md` §2；代码在 `Src/Adapters/VeloxDev.Jalium/WorkflowSystem/AttachedBehaviors/` + `ViewHosting/` |
| 缩放枢轴 / `EnsureNegativeCover` / `ClampScrollOffset` 的模型侧语义 | `memory/modules/WorkflowSystem/extension.md` §3.9 与 §二 #13 |
| 七家同一条目的结构差异 | `../architecture.md` §六 |
| 人面向的"怎么用这套模板" | `skills/veloxdev-create-workflow/references/practices/gui/jalium.md` 的 `## Item templates` |
