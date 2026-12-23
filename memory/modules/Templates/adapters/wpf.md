# Templates — WPF

> 契约（七角色、附着属性、注册位置）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> **适配器侧**的硬限制与坑在 `memory/modules/WorkflowSystem/adapters/wpf.md`；
> 包结构与跨平台族划分在 `../architecture.md` 与 `../extension.md`。
> **路径写法**：下文裸文件名都相对 `Src/Templates/VeloxDev.WPF.Templates/working/content/`；引用别处一律写全路径。

代码目录：`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-<角色>/`。

---

## 一、这一家的条目产出什么形状

四个条目出 XAML（`workflow-link-view`、`workflow-node-view`、`workflow-slot-view`、`workflow-tree-view`），三个不出
（`workflow-template-selector`、`workflow-grid-decorator`、`workflow-minimap-overlay` 是单个 `TemplateClass.cs`）。

| 条目 | 形状 | 关键锚点 |
|---|---|---|
| link-view | 空壳：`TemplateClass.xaml` 全文只有一个空 `<UserControl>`，几何全在 code-behind | `workflow-link-view/TemplateClass.xaml`、`workflow-link-view/TemplateClass.xaml.cs` 的 `OnRender` |
| node-view | `Viewbox` + 固定设计尺寸卡片 | `workflow-node-view/TemplateClass.xaml` 的 `Viewbox` 与设计尺寸 `Grid`（`TemplateNodeDesignWidth` / `TemplateNodeDesignHeight`，默认 260 / 180） |
| slot-view | `UserControl` 里一个 `Ellipse`（`Fill` / `Stroke` 用模板颜色符号）；连接手势由根上的附着属性提供，code-behind 只有 `InitializeComponent()` | `workflow-slot-view/TemplateClass.xaml` 的 `Ellipse` 与 `WorkflowSlotConnectionBehavior.IsEnabled` |
| tree-view | `Border` → `GridDecorator` → `ScrollViewer` → `Canvas` + 平级 `MinimapOverlay`（条件） | `workflow-tree-view/TemplateClass.xaml` |
| grid-decorator | `RulerThickness` 默认 28，`RulerBand => RulerThickness`，刻度层 `Name = "PART_RulerOverlay"` | `workflow-grid-decorator/TemplateClass.cs` 的 `RulerThicknessProperty` / `RulerBand` / `_rulerLayer` |
| minimap-overlay | 薄派生：继承适配器的 `WorkflowMinimapOverlay`，构造器里只设四个画刷 | `workflow-minimap-overlay/TemplateClass.cs` 的构造器 |
| template-selector | `DataTemplateSelector` 子类，Node / Slot / Link 三个 `DataTemplate?` 属性 | `workflow-template-selector/TemplateClass.cs` |

画刷解析用 `ColorConverter.ConvertFromString(hex)`（`workflow-minimap-overlay/TemplateClass.cs` 的 `CreateBrush`）——
与其他平台的解析 API 不同，见 `../architecture.md` 的 minimap 一族。

---

## 二、模板里必须手写、委派不掉的接线

1. **两个 `xmlns` 前缀指向同一个命名空间**：`xmlns:local` 与 `xmlns:workflowViews` 都是
   `clr-namespace:TemplateNamespace`（`workflow-tree-view/TemplateClass.xaml`）。`local` 指自己，`workflowViews` 指兄弟。
2. **`RenderTransform` 绑定必须写在 `DataTemplate` 的根元素上**，两处：`NodeTemplate` 与 `LinkTemplate`，
   写法都是 `{Binding RelativeSource={RelativeSource AncestorType={x:Type local:TemplateClass}}, Path=(behaviors:WorkflowCanvasTransformBehavior.Transform)}`。
   适配器只写这个附着属性的值，不替你绑定。
3. **`PART_Canvas` 的三件套**：`Background="Transparent"`（命中测试）、
   `behaviors:ViewPool.ItemsSource="{Binding Helper.VisibleItems}"`、
   `behaviors:ViewPool.TemplateSelector="{StaticResource WorkflowTemplateSelector}"`（`workflow-tree-view/TemplateClass.xaml`）。
   Avalonia / WinUI / MAUI / WinForms 同样把两个 `ViewPool` 属性都设上。
4. **标尺避让由模板自己做**：`Canvas.RenderTransform` 里的 `TranslateTransform` 把 X/Y 都绑到
   `ElementName=PART_GridDecorator` 的 `RulerThickness`（`workflow-tree-view/TemplateClass.xaml`）。适配器只把
   `RulerBand` 转发给虚拟化内缩。
5. **连线视图的盒子由 tree-view 给**：`LinkTemplate` 里 `Width/Height` 绑 `ElementName=PART_Canvas` 的
   `ActualWidth/ActualHeight`，并 `Panel.ZIndex="-1"`（`workflow-tree-view/TemplateClass.xaml` 的 `LinkTemplate`）。
   link-view 自己的 XAML 是空的（§一），它拿到画布大小的盒子再 `OnRender`。
6. **五个 `PART_*` 名字一次挂全**：`ScrollViewerName` / `CanvasName` / `GridDecoratorName` /
   `PointerPressSourceName` / `MinimapOverlayName`（`workflow-tree-view/TemplateClass.xaml` 根上的
   `behaviors:WorkflowSurfaceBehavior.*`），另有 `IsEnabled` / `ZoomEnabled` 与条件 `LinkMenuKey`。
   适配器靠 `FindName` 在同一个 `UserControl` 的 XAML 作用域里找它们——名字作用域限制见
   `memory/modules/WorkflowSystem/adapters/wpf.md` §2.2。

---

## 三、这一家模板特有的坑

### P1 · node-view 的三个 `ClipToBounds="False"` 不是装饰

`workflow-node-view/TemplateClass.xaml` 的根元素、设计尺寸 `Grid`、插槽宿主 `Grid` 三处都要
（输出行的 `Grid` 也要）。卡片被 `Viewbox Stretch="Uniform"` 缩放到节点当前尺寸，任何一层剪裁都会在节点缩小时把插槽切掉。
端口宿主还带 `Panel.ZIndex="6"`，缺了它会被卡面盖掉内侧一半。

### P2 · `Viewbox` 下的卡片必须钉在设计尺寸上

`workflow-node-view/TemplateClass.xaml` 是 `<Viewbox Stretch="Uniform">` 套
`<Grid Width="TemplateNodeDesignWidth" Height="TemplateNodeDesignHeight">`（默认 260×180）。文件里 `Viewbox` 上方的注释
说明：钉住 DESIGN 尺寸才能让 Viewbox 的缩放因子恰好等于节点缩放因子的倒数。
改成 `{Binding Size.Width}` 之类的绑定会让 Viewbox 多算一次缩放。

### P3 · `d:DesignWidth/DesignHeight="20"` 只是设计时提示

`workflow-slot-view/TemplateClass.xaml` 的 `d:DesignHeight="20" d:DesignWidth="20"` 与 `mc:Ignorable="d"` 配套，
不影响运行时布局；插槽大小由插槽宿主那一层的布局决定。

---

## 四、指路

| 结论 | 在哪 |
|---|---|
| `UserControl` 是行为链的边界、`FindName` 的作用域不跨 `DataTemplate` | `memory/modules/WorkflowSystem/adapters/wpf.md` §2.1/§2.2 |
| 三连 `UpdateLayout()` 才能读到 `ScrollViewer` 的真实 extent | 同上 §2.3 |
| `MouseUp` 必须 `handledEventsToo: true` 挂、`Mouse.Capture` + `LostMouseCapture` | 同上 §2.4 |
| `IsWorkflowLinkVisual` 靠类名白名单（改连线视图类名会静默改变手势归属） | 同上 §三·2 与坑 1 |
| `Move`/`Replace` 两种集合变更不处理 | 同上 §三·5 |
| 网格装饰器的 `RulerBand => RulerThickness` 在模板里（`workflow-grid-decorator/TemplateClass.cs` 的 `RulerBand`），以及「小地图的 `RulerThickness` DP 未被读」 | 同上 坑 2 |
| 节点拖拽头需要 `Background` 才能命中 | `workflow-node-view/TemplateClass.xaml` 拖拽头 `Grid` 的 `Background="Transparent"`（`memory/modules/WorkflowSystem/adapters/wpf.md` §六） |
| 滚轮方向与缩放提交顺序（模板只消费，不改） | `memory/modules/WorkflowSystem/extension.md` §3.9 |
| 人面向的"怎么用这套模板" | `skills/veloxdev-create-workflow/references/practices/gui/wpf.md` 的 `## Item templates` |
