# Templates — Avalonia

> 契约（七角色、附着属性、注册位置）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> **适配器侧**的硬限制与坑在 `memory/modules/WorkflowSystem/adapters/avalonia.md`；
> 包结构与跨平台族划分在 `../architecture.md` 与 `../extension.md`。
> **路径写法**：下文裸文件名都相对 `Src/Templates/VeloxDev.Avalonia.Templates/working/content/`；引用别处一律写全路径。

代码目录：`Src/Templates/VeloxDev.Avalonia.Templates/working/content/workflow-<角色>/`。

---

## 一、这一家的条目产出什么形状

四个条目出 AXAML（`link-view` / `node-view` / `slot-view` / `tree-view`），三个不出
（`grid-decorator` / `minimap-overlay` / `template-selector`）。

| 条目 | 形状 | 关键锚点 |
|---|---|---|
| link-view | 空壳：`TemplateClass.axaml` 全文只有一个空 `<Control>`，几何全在 code-behind | `workflow-link-view/TemplateClass.axaml`、`TemplateClass.axaml.cs` 的 `Render` / `RefreshGeometry` |
| node-view | `Viewbox` + 固定设计尺寸卡片，`x:CompileBindings="False"` | `workflow-node-view/TemplateClass.axaml` 的 `x:CompileBindings`、`Viewbox` 与设计尺寸 `Grid`（`TemplateNodeDesignWidth` / `TemplateNodeDesignHeight`，默认 260 / 180） |
| slot-view | `UserControl` 里一个 `Ellipse`（`Fill` / `Stroke` 用模板颜色符号，不读状态），`x:CompileBindings="False"` | `workflow-slot-view/TemplateClass.axaml` 的 `Ellipse` |
| tree-view | 外壳 + 两个 keyed `DataTemplate`（`NodeTemplate` / `LinkTemplate`）+ 一个声明出来的 `TemplateSelector` 资源 | `workflow-tree-view/TemplateClass.axaml` 的 `NodeTemplate` / `LinkTemplate` / `TemplateSelector` |
| grid-decorator | `sealed class : Panel, IWorkflowGridDecorator` + 两个私有嵌套 `Control` 覆写 `Render(DrawingContext)`；刻度层 `Name = "PART_RulerOverlay"` | `workflow-grid-decorator/TemplateClass.cs` 的类声明、`GridLayer.Render`、`RulerLayer.Render` |
| minimap-overlay | 薄派生：继承适配器的 `WorkflowMinimapOverlay`，只设四个画刷 | `workflow-minimap-overlay/TemplateClass.cs` 的构造器 |
| template-selector | `IDataTemplate` 子类（不是 `DataTemplateSelector`）；三个 `IDataTemplate?` 属性 | `workflow-template-selector/TemplateClass.cs` 的 `IDataTemplate` 实现 |

画刷解析用 `Color.Parse(hex)` 包成 `ImmutableSolidColorBrush`（`workflow-minimap-overlay/TemplateClass.cs` 的 `CreateBrush`）。

---

## 二、模板里必须手写、委派不掉的接线

1. **`x:DataType="vm:TreeViewModel"` 是故意指向用户类型的占位**：`workflow-tree-view/TemplateClass.axaml` 的 `x:DataType` 与
   `xmlns:vm="using:TemplateNamespace"`；文件头注释要求用户设到自己的树 VM。
   ⇒ 这条目生成出来就是编译不过的，见 `../architecture.md` §7.4——这是设计，不是缺陷。
   node-view 用 `x:CompileBindings="False"` + 一行 TODO 注释，让用户填具体 `x:DataType`。
2. **`RenderTransform` 用 `$parent[...]` 而不是 `RelativeSource`**：`NodeTemplate` 与 `LinkTemplate` 都写
   `{Binding $parent[local:TemplateClass].(behaviors:WorkflowCanvasTransformBehavior.Transform)}`
   （`workflow-tree-view/TemplateClass.axaml`）。
3. **连线视图的盒子由 tree-view 给**：`Width/Height` 绑 `$parent[Canvas].Bounds.Width/Height`，`ZIndex="-1"`
   （`workflow-tree-view/TemplateClass.axaml` 的 `LinkTemplate`）。link-view 自己的 AXAML 是空的（§一）。
4. **`Canvas` 的三条接线**：`Width/Height` 绑 `Layout.ActualSize`；
   `behaviors:ViewPool.ItemsSource="{Binding Helper.VisibleItems}"`；
   `behaviors:ViewPool.TemplateSelector="{StaticResource WorkflowTemplateSelector}"`
   （都在 `workflow-tree-view/TemplateClass.axaml` 的 `PART_Canvas`）。
5. **标尺避让由模板自己做**：`Canvas.RenderTransform` 里的 `TranslateTransform` 绑
   `ElementName=PART_GridDecorator` 的 `RulerThickness`（`workflow-tree-view/TemplateClass.axaml`）。
6. **`WorkflowSurfaceBehavior` 的名字契约**：`ScrollViewerName` / `CanvasName` / `GridDecoratorName` /
   `PointerPressSourceName` / 条件 `MinimapOverlayName`，外加 `IsEnabled` / `ZoomEnabled` 与条件 `LinkMenuKey`
   （`workflow-tree-view/TemplateClass.axaml` 根上）。这些 `*Name` 值由适配器按名字解析部件，改名即静默失效。

---

## 三、这一家模板特有的坑

### P1 · 插槽颜色是模板固定色

`SlotState` 在模板里没有消费者（`grep SlotState VeloxDev.Avalonia.Templates/working/content/` 零命中）。
slot-view 的 `Ellipse` 直接用 `Fill="TemplateSlotColor"` / `Stroke="TemplateSlotBorderColor"`，不读 `State`；
code-behind 只有 `InitializeComponent()`。

### P2 · `x:CompileBindings="False"` 在 node-view 与 slot-view，不在 tree-view

`workflow-node-view/TemplateClass.axaml` 的 `x:CompileBindings="False"` 与注释
`Replace x:CompileBindings=False with a concrete x:DataType after defining your ViewModel.`；
`workflow-slot-view/TemplateClass.axaml` 也带 `x:CompileBindings="False"`（它没有绑定，不需要改）；
tree-view 没有这一句，靠 `x:DataType="vm:TreeViewModel"`（§二·1）。三个条目的编译绑定策略不同。

### P3 · 模板注册：keyed 资源 + 声明选择器

tree-view 用两个 keyed `<DataTemplate x:Key="NodeTemplate" DataType="framework:INodeComponent">` 与 `LinkTemplate`
（`workflow-tree-view/TemplateClass.axaml`），在同一个 `UserControl.Resources` 里声明 `local:TemplateSelector`，
并在 `Canvas` 上设 `behaviors:ViewPool.TemplateSelector="{StaticResource WorkflowTemplateSelector}"`。
selector 的注释要求 assign `NodeTemplate, SlotTemplate, LinkTemplate` 三个模板；tree-view 默认只给 Node/Link 两个，
`includeSlotTemplate=true` 时才加 `SlotTemplate`。

模板查找找不到时 `Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/ViewHosting/ViewFactory.cs` 的 `CreateView` 返回 `null`，
Core pool 把该类型记进 `unsupportedTypes` 后跳过（`Src/Core/VeloxDev.Core/WorkflowSystem/ViewHosting/ViewPoolCore.Generic.cs`）；
插槽不进池，selector 的 `SlotTemplate` 默认留空是正常的。

### P4 · `IsScrollInertiaEnabled="False"` 是必须的

`workflow-tree-view/TemplateClass.axaml` 的 `PART_ScrollViewer` 上的 `IsScrollInertiaEnabled="False"`。
触控/惯性滚动会与适配器的缩放枢轴补偿打架（数学在 `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Math/WorkflowSurfaceMath.cs`，
七家共用）。别家没有同名属性，跨平台抄 tree-view 时容易一起漏。

---

## 四、指路

| 结论 | 在哪 |
|---|---|
| 坐标换算选哪个 `SlotAnchorFrom*`、缩放的枢轴补偿 | `memory/modules/WorkflowSystem/adapters/avalonia.md` 与 `memory/modules/WorkflowSystem/extension.md` §3.9 |
| 适配器侧"平台检测"等 Avalonia 独有文件 | 同上 |
| `ViewPool` / `ViewFactory` 的模板查找与池化细节 | `Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/ViewHosting/ViewFactory.cs` 的 `FindTemplate` / `CreateView`（找不到模板时返回 `null`） |
| 滚轮方向与缩放提交顺序（模板只消费，不改） | `memory/modules/WorkflowSystem/extension.md` §3.9 |
| 人面向的"怎么用这套模板" | `skills/veloxdev-create-workflow/references/practices/gui/avalonia.md` 的 `## Item templates` |
