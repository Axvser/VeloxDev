# Templates — Razor (Blazor)

> 契约（七角色、附着属性、注册位置）在 `memory/modules/WorkflowSystem/extension.md` §3.9 / §4.3；
> **适配器侧**的硬限制与坑在 `memory/modules/WorkflowSystem/adapters/razor.md`（尤其 §一 组件对应表、
> §二·1 服务端没有元素/几何往返、§二·2 尺寸/网格/坐标轴/小地图视口归 JS 独占、§三 刻意背离、§四 坑），
> 包结构与跨平台族划分在 `../architecture.md` 与 `../extension.md`。
> **路径写法**：下文裸文件名都相对 `Src/Templates/VeloxDev.Razor.Templates/working/content/`；引用别处一律写全路径。

代码目录：`Src/Templates/VeloxDev.Razor.Templates/working/content/workflow-<角色>/`。

---

## 一、这一家的条目产出什么形状

每个条目都产出两个文件（`TemplateClass.razor` + `TemplateClass.razor.cs`，`primaryOutputs` 各两条）。
写标记在这家不是某个条目的特征，而是全部条目的形态；`template-selector` 也是一层 `.razor` 包着 `ViewPool`。

| 条目 | `.razor` 的形状 | 关键锚点（`.razor` / `.razor.cs`） |
|---|---|---|
| tree-view | 一个 `<WorkflowSurfaceBehavior>` + 片段参数槽（`GridDecorator` / `Minimap` / `ChildContent` / `LinkMenu`），内容层只有一个 `<TemplateSelector>`：节点与连线都由它物化 | `.razor`：`WorkflowSurfaceBehavior`、`GridDecorator` / `Minimap` / `TemplateSelector`；`.razor.cs`：`ComponentBase` 基类与 `Tree` / `ScrollViewerId` / `CanvasId` / `NodeTemplate` / `GridSpacing` 参数 |
| link-view | `<svg>` + 条件渲染的 `<path d="@d" data-veloxdev-link-curve="1">`（虚线的 `stroke-dasharray="@dash"`；`dash` 在标记里按 `EffectiveIsVirtual` 取 `"6 4"` / `"none"`） | `.razor`：`<svg>` 与两个 `<path>` 分支；`.razor.cs`：`BuildCurve`、`IsLinkRenderReady`（`WorkflowSlotUpdateGate`）与 `double.IsNaN` 放行守卫、`Dispose` |
| node-view | 两层适配器行为包裹 + 定尺寸卡片 div，`transform:scale()` 缩放 | `.razor`：`WorkflowSlotLayoutBehavior` / `WorkflowNodeDragBehavior` 与卡片 div；`.razor.cs`：`DesignWidth` / `ScaleCss` |
| slot-view | 一个 `<svg viewBox="0 0 100 100">` + `<circle>`，`fill` 用 `WorkflowPresentation.ToCss("TemplateSlotColor")` | `.razor`：`<svg>` / `<circle>`；`.razor.cs`：`IconSize`（20）/ `SlotSize` / `SlotSizeCss` |
| grid-decorator | 薄壳：`@if (Viewport is { } vp)` 后渲染适配器的 `<WorkflowGridDecorator>` | `.razor`：`Viewport` / `<WorkflowGridDecorator>`；`.razor.cs`：`Viewport` / `RulerThickness` / `GridSpacing` / `MajorLineEvery` |
| minimap-overlay | 薄壳：同上，渲染适配器的 `<WorkflowMinimapOverlay>` + `<DrawMinimap>` 片段 | `.razor`：`<WorkflowMinimapOverlay>` / `<DrawMinimap>`；`.razor.cs`：`Viewport` / `Width` / `Height` |
| template-selector | `<ViewPool ItemsSource KeySelector>` + 一个 `<ItemTemplate>` | `.razor`：`<ViewPool>` / `<ItemTemplate>`；`.razor.cs`：`Select` |

三个"薄壳"条目（decorator / minimap / selector）自己不画任何东西，只把 `Template*` 符号解析成 CSS 值/组件参数后交给适配器组件。
C# 侧的数值（缩放因子、点串、rgba 串）都在 code-behind 算。

---

## 二、模板里必须手写、委派不掉的接线

1. **同一段标记里 `GridDecorator` 出现两次，是两层不同的东西**：
   外层 `<GridDecorator Context="vp">`（`workflow-tree-view/TemplateClass.razor`）不是组件，它是在给
   `WorkflowSurfaceBehavior` 的片段参数 `GridDecorator` 传值（适配器：
   `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor.cs` 的
   `RenderFragment<SurfaceViewport>?`），`Context="vp"` 给这个片段的形参起名；
   内层 `<GridDecorator Viewport="vp" …/>` 才是本模板生成的组件。
   两者同名是必需的：若外层按类型解析，内层就成了它的 `ChildContent`，而生成的 `GridDecorator` 没有这个参数——标记直接编译不过。
   `Minimap` / `ChildContent` 是同一套写法，只是没有重名。
   第三个名字相近的类型是 `WorkflowGridDecorator`（适配器里画标尺的那个），由生成的 `GridDecorator.razor` 里的
   `<WorkflowGridDecorator>` 渲染。
2. **tree-view 的订阅与重渲染在适配器里**：模板的 `.razor.cs` 只声明 `Tree` / `ScrollViewerId` / `CanvasId` / `NodeTemplate` / `GridSpacing`
   参数，基类是 `ComponentBase` 而不是 `IDisposable`。重渲染、槽枚举、默认调色板都由适配器的
   `WorkflowSurfaceBehavior` 与 `WorkflowPresentation` 提供。改重渲染行为要改
   `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor.cs`，不是在模板里补订阅。
3. **连线的视图由池物化，模板只提供 `LinkTemplate`**：tree-view 把 `LinkTemplate="RenderGenericLink(sc)"`
   （`workflow-tree-view/TemplateClass.razor` 的 `TemplateSelector`）交给选择器，该模板是 `@code` 里的 `RenderGenericLink` 成员，
   只做两件事：把生成的 `<LinkView>` 包进 `display:contents;pointer-events:none` 的 wrapper
   （`pointer-events:none` 必需：SVG 铺满整张画布，少了它画布的平移/手势会被它吃掉；`display:contents` 让 wrapper 不产生盒子，
   SVG 的定位祖先仍是内容层），并把 `SurfaceCanvas` 的 `Width/Height` 传下去。
   虚线的 `stroke-dasharray` 在 link-view 标记里按 `EffectiveIsVirtual` 算。
   `<svg>` 上的三个 id 属性（`data-veloxdev-link-id` / `data-veloxdev-sender-slot` / `data-veloxdev-receiver-slot`）来自
   `WorkflowRuntimeIds.Get`（`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowRuntimeIds.cs`；
   这个 API 设成 `public` 就是给模板/demo 的 link-view 用）。
   画曲线的那一个元素必须带 `data-veloxdev-link-curve`（两个 `<path>` 上）：JS 只写带它的元素
   （`wwwroot/veloxdev.workflow.js` 的 `LINK_CURVE_ATTR`、`resolveLinkCurve`）；少了它，缩放那一帧的曲线停在旧端点。
   多画几个元素时只标一个是有意的，标记即"这个由 JS 接管"。
   JS 的 `resolveLinkCurve` 每趟重新 query `[data-veloxdev-link-id]`、不缓存元素引用（池化后元素随可见集进出 DOM）。
4. **slot-view 必须被 `WorkflowSlotConnectionBehavior` 包住，且只能包一层**
   （`workflow-slot-view/TemplateClass.razor` 文件头注释：`keep the WorkflowSlotConnectionBehavior wrapper`）。
   生成的 slot-view 自己已包好行为；给 `<SlotView>` 再套第二层会重复测量锚点、重复挂连线手势处理器。
5. **node-view 的两层包裹是契约的一部分**（`WorkflowSlotLayoutBehavior` 外、`WorkflowNodeDragBehavior` 内，
   `workflow-node-view/TemplateClass.razor`），文件头注释明说"keep the wrappers"。
   拖拽宿主的尺寸不是常量，而是标记里从模型算出来的
   （`workflow-node-view/TemplateClass.razor` 的 `WorkflowNodeDragBehavior` 的 `Style`：`width:{Node.Size.Width}px;height:{Node.Size.Height}px`），
   内部卡片才是 `TemplateNodeDesignWidth` × `TemplateNodeDesignHeight`（默认 260×180）定尺寸后 `transform:scale(...)`。
   两层尺寸不是一回事。
6. **池喂的是 `Helper.VisibleItems`（可见节点 + 连线 + 虚拟连线），节点与连线由同一个选择器派发**：
   `Items="Tree.GetHelper().VisibleItems"`、`KeySelector="i => i"`，配 `NodeTemplate` + `LinkTemplate`
   两个模板（`workflow-tree-view/TemplateClass.razor` 的 `TemplateSelector`）。
   `VisibleItems` 由 `TreeHelper.Install` 里的 `EnableMap` 建出来
   （`Src/Core/VeloxDev.Core/WorkflowSystem/Templates/Helpers/TreeHelper.Generic.cs` 的 `OnItemAddedToVisibleItems` / `OnItemRemovedFromVisibleItems`），
   首元素是 `tree.VirtualLink`（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Virtualization/WorkflowSpatialEx.cs` 的 `EnableMap` 里 `observable.Add(tree.VirtualLink)`），
   其余按视口增删 ⇒ 虚拟连线天然被池覆盖，模板不需要 `@if (Tree.VirtualLink.IsVisible)` 分支；
   画不画由生成的 `<LinkView>` 自己的 `CanRender` 门决定。
   "选择器"在这一家是组件，不是选择器实例：适配器的对应物是 `ViewPool.ItemTemplate` + 消费方自己派发
   （`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/ViewPool.razor.cs` 的 `ItemTemplate`；没有 `TemplateSelector` 参数，
   整个适配器也没有 `ViewManager`）⇒ 判定"这家接没接选择器"看 `<TemplateSelector>` 那一行。
   同族对照见 `../architecture.md` §五（WinForms 由通用视觉 `ViewPool` 按 `VisibleItems` 建视觉元素）。
7. **输入/输出插槽按通道拆的逻辑在适配器 `WorkflowPresentation`**：`InputSlotsOf`（只带 source 标志、排除任何 target 标志）
   与 `OutputSlotsOf`（带 target 标志）
   （`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowPresentation.cs` 的 `InputSlotsOf` / `OutputSlotsOf`），
   插槽显示名走 `IConditionalSlotRegistry`（`SlotNamesOf`，理由在其 `<remarks>`）。
   两处尺寸写死在 `workflow-node-view/TemplateClass.razor`：输入 `SlotSize="18"`、输出 `SlotSize="14"`；
   slot-view 自己的默认是 `IconSize = 20`（`workflow-slot-view/TemplateClass.razor.cs` 的 `IconSize`）。
   改节点上的插槽大小要改 node-view 这两个字面量，不是 slot-view 的常量。
8. **标尺避让在这一家是两个独立的 28，模板只写了一个**：
   生成的 tree-view 给 decorator 传 `RulerThickness="28"`（`workflow-tree-view/TemplateClass.razor` 的内层 `GridDecorator`），
   但从不给 `<WorkflowSurfaceBehavior>` 传 `RulerThickness`（组件上只有 `GridSpacing` / `GridColor` / `Background`）——
   surface 那边用适配器默认 28（`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor.cs` 的 `RulerThickness`）。
   两者相等只是默认值巧合。改标尺厚度要同时改两处，只改模板那一处会让刻度带与"世界原点预留"错开同样的像素数。
   同一份常量在 grid-decorator 条目里也是硬编码（`grid-decorator/TemplateClass.razor.cs` 的 `RulerThickness`），
   而两个条目的 `template.json` 都没有 `rulerThickness` 符号 ⇒ Razor 的标尺厚度不可经 CLI 配置。

---

## 三、这一家模板特有的坑

### P1 · 三类"结构性空转"符号：不是漏了 `replaces`，是没有对应的绘制面

`../architecture.md` §7.1 记了本家的空转 symbol。它们与别家的空转不同类，根因都在结构上：

| 空转符号 | 为什么换不回来 |
|---|---|
| `surfaceBorderBrush`、`surfaceBorderThickness`、`surfaceCornerRadius`（tree-view） | tree-view 根的 `<div>` 只有 `position:relative;width:100%;height:100%`，没有边框/圆角样式；适配器的外壳 `<div class="veloxdev-wf-surface">` 也只带 `outline:none`（`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.razor`）⇒ 没地方画这个边框 |
| `gridBackground`、`minorGridColor`、`majorGridColor`（grid-decorator） | 在 Razor 里网格背景/细线/粗线/坐标轴不由 decorator 画，而由 surface 画布元素的 CSS 变量承载：`--veloxdev-gs/-gc/-mgc/-ac`（`WorkflowSurfaceBehavior.razor.cs` 的 `CanvasBackgroundStyle`，参数 `Background` / `GridColor` / `MajorGridColor` / `AxisColor`）⇒ decorator 上放这三个颜色没有绘制面 |
| `slotBackground`（slot-view） | slot-view 只画一个 `<circle>`（fill + stroke，`workflow-slot-view/TemplateClass.razor`），适配器的连接行为也不提供背景层；这一条在 `template.json` 的 `description` 里自陈（`workflow-slot-view/.template.config/template.json` 的 `slotBackground.description`：`Accepted for cross-GUI CLI parity; this GUI's slot has no separate background surface.`） |

给这三个补 `replaces` 只会把 token 换成没人读的字面量（理由与 `../extension.md` §4.3 同）。

### P2 · 生成 tree-view 之后，decorator 条目的一部分符号被覆盖、其余仍有效

tree-view 实例化生成组件时显式传了哪些参数（`workflow-tree-view/TemplateClass.razor` 的内层 `GridDecorator`）决定了这件事：

| decorator 的符号 | 用生成的 tree-view 时 |
|---|---|
| `gridSpacing`、`rulerBackground`、`rulerTickColor`、`rulerDividerColor` | 被覆盖：tree-view 传自己的 `GridSpacing`，三个标尺色传适配器 `WorkflowPresentation` 的静态值 |
| `axisColor`、`rulerLabelColor`、`majorLineEvery` | 有效（tree-view 不传，落到生成组件自己的符号默认值上） |

想改标尺配色却改了 `razor-v-decorator` 的参数时，表现是"什么都没发生"。
单独生成 `razor-v-decorator` 放在自己的表面上时，它的符号全部有效。

### P3 · tree-view 里的颜色：只有一个是符号，其余在适配器里硬编码

一组默认色定义在适配器 `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowPresentation.cs` 的静态属性里：
`MinorGridColor = ToCss("#2A2D2E")`、`RulerBackground = ToCss("#C8252526")`、`RulerTickColor = ToCss("#555555")`、
`RulerDividerColor = ToCss("#3A3D40")`、`NodeForegroundCss = ToCss("#DD1E1E1E")`
（`NodeForegroundCss` 用在 `workflow-node-view/TemplateClass.razor` 的输出插槽标签 `span` 上）——都是属性、不是符号。

变量名会骗人：名叫 `MinorGridColor` 的那个喂的是 surface 的 `GridColor`（`workflow-tree-view/TemplateClass.razor` 的
`<WorkflowSurfaceBehavior>`），而 surface 的 `MajorGridColor` / `AxisColor` / `MajorLineEvery` 在生成的 tree-view 里从不被传
（`<WorkflowSurfaceBehavior>` 上只有 `GridSpacing` / `GridColor` / `Background`）⇒ 生成出来的项目里，粗网格线颜色与坐标轴颜色改不了
（只能手改 `<WorkflowSurfaceBehavior>`），细网格颜色要改适配器 `WorkflowPresentation`。
经符号可配的颜色只有 `Background`（`<WorkflowSurfaceBehavior>` 的 `TemplateSurfaceBackground`）。

### P4 · minimap 薄壳把一个适配器默认值写死覆盖了，且没有符号

`workflow-minimap-overlay/TemplateClass.razor` 传 `ViewportFill="transparent"`，而适配器的默认是
`rgba(255,255,255,0.15)`（`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowMinimapOverlay.razor.cs` 的 `ViewportFill`）。
生成的小地图是"只有描边的视口框"，没有任何 `Template*` 或 CLI 参数能把它换回来；想要半透明填充只能手改这一行。
同一文件里的 `Width="180" Height="120"`（tree-view 传给 `MinimapOverlay` 的，`workflow-tree-view/TemplateClass.razor` 的 `Minimap`）
与适配器 `WorkflowMinimapOverlay.razor.cs` 的默认值一致；改小地图尺寸要改 tree-view 的标记。

### P5 · 参数/格式暗坑

| 坑 | 依据 | 表现 |
|---|---|---|
| `gridSpacing` 的符号默认值是 `'40d'`（XAML 的 double 字面量风格），要 `ParseGridValue` 剥尾缀 `d` | `grid-decorator/TemplateClass.razor.cs` 的 `GridSpacing` / `ParseGridValue` + `.template.config/template.json` 的 `"defaultValue": "40d"` | 不剥就是 `double.Parse("40d")` 抛 `FormatException`——组件构造时才炸，`dotnet new` 只做文本替换不会发现 |
| 尾缀 `d` 只有这一处被剥：`nodeBorderThickness` / `nodeCornerRadius` 走 `WithCssUnits`（只补单位、不剥后缀） | `node-view/TemplateClass.razor.cs` 的 `BorderThicknessCss` / `CornerRadiusCss` / `WithCssUnits` | 把这两个符号写成 XAML 风格的 `1d`，得到 `1dpx`，浏览器静默丢弃这条声明 ⇒ 边框/圆角消失（默认 `'1'` / `'6'` 不带 `d`，开箱是对的） |
| `majorLineEvery` 是裸 `int.Parse("TemplateMajorLineEvery")` | `grid-decorator/TemplateClass.razor.cs` 的 `MajorLineEvery` | 传 `--majorLineEvery 5d` ⇒ 组件构造时 `FormatException`；默认 `'5'` |
| `linkThickness` 不是解析陷阱：`TemplateLinkThickness` 直接落成 C# double 字面量（`double? LineThickness` 与 `EffectiveLineThickness => LineThickness ?? TemplateLinkThickness`） | `link-view/TemplateClass.razor.cs` 的 `LineThickness` / `EffectiveLineThickness` | `--linkThickness 2d` 生成合法的 C# `2d` |

### P6 · link-view 的 `Sync` 只在 `OnInitialized` 跑，池的 `@key` 保住配对

`Sync(Link)`（订阅链自身与两个端点）只从 `OnInitialized` 调用（`workflow-link-view/TemplateClass.razor.cs` 的
`OnInitialized` / `Sync`）；没有 `OnParametersSet` 覆写。`Sync` 挂上 `PropertyChanged` 后由
`OnLinkChanged` / `OnEndpointChanged` 调 `StateHasChanged`；`Dispose` 收回曲线并退订。
`BuildCurve()` 与 `@if` 门用的是 `EffectiveCanRender` / `EffectiveIsVirtual`（由 `Link` 与 override 参数现算）。
这里成立的前提是「一个 link 实例始终配同一个 `LinkView` 实例」：同一组件实例换了 `Link` 参数时 `Sync` 不会重跑，订阅留在旧链上。
tree-view 把连线交给池（本文 §二·3 / §二·6），池对每个 item 下 `@key`（`KeySelector="i => i"`，
`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/ViewPool.razor` 的 `@key`）⇒ 配对按对象身份稳定。
若把连线拿出池自己 `foreach`，要补 `@key`。

### P7 · 同一份小工具在多个文件里各抄一遍

`ToCss`（`#AARRGGBB` → `rgba(...)`）与 `HexByte` 在多处逐字重复：
`link-view` / `node-view` / `grid-decorator` / `minimap-overlay` 各自的 `TemplateClass.razor.cs`
（`template-selector` 没有；tree-view 用适配器的
`WorkflowPresentation.ToCss`，`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowPresentation.cs` 的 `ToCss` + `HexByte`）。
改解析规则（比如支持 `#RGB` 缩写）要改这些地方加适配器那一份。

设计尺寸 260 在 node-view 里多处各写一份：标记的 `width:TemplateNodeDesignWidthpx;height:TemplateNodeDesignHeightpx`
（默认 260×180，`workflow-node-view/TemplateClass.razor` 的卡片 `div`）与 code-behind 的
`DesignWidth = TemplateNodeDesignWidth`（`TemplateClass.razor.cs` 的 `DesignWidth`）。
后者是 `ScaleCss` 的分母 ⇒ 只改标记里的尺寸，缩放因子会按错误的设计宽算，卡片内容与盒子对不上。
标记内部还有一对必须同步的数字：卡头 `height:36px` 与卡体 `top:36px`。

---

## 四、指路

| 结论 | 在哪 |
|---|---|
| 组件对应表、`SurfaceViewportFeed` 的用途、JS 侧持有几何 | `memory/modules/WorkflowSystem/adapters/razor.md` §一 |
| 服务端不做元素测量、几何往返 | 同上 §二·1 |
| 尺寸/网格/坐标轴/小地图视口归 JS 独占（本文 P1/P3 的"网格不是 decorator 画"的上游原因） | 同上 §二·2 |
| 跨进程编组没有失败信号、滚轮方向在 JS 侧翻号 | 同上 §二·4、§二·5 |
| `WorkflowRuntimeIds` 的 id 映射：`Get` 分配、`TryFind` 经反向字典反查（弱引用） | `Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowRuntimeIds.cs` |
| 区域设置陷阱（写 CSS/SVG 的 `double` 必须 `InvariantCulture`，含解析侧，且模板/适配器两侧都有） | `memory/modules/WorkflowSystem/adapters/razor.md` §四·1 —— 本文的 `ToCss` / `ToFixed` 系写法都在其射程内 |
| 适配器组件的异步刷新与销毁边界（`WorkflowMinimapOverlay.MarkDirty` 的 16ms 节流等） | 同上 §四·5 |
| `WorkflowCanvasTransformBehavior` 是静态助手、不是组件 | 同上 §四·6 |
| 五类机械改动、`InfoOverlay` 是 demo 独有（本文 §二·6 的池喂什么在此） | `../extension.md` §1.1 |
| 本家的空转 symbol 清单、空转参数的全局盘点 | `../architecture.md` §7.1 |
| 七家同一条目的结构差异（连线怎么画、标尺厚度 28/36、minimap 薄壳 vs 自带实现） | `../architecture.md` §六 |
| 滚轮方向与缩放提交顺序（模板只消费，不改） | `memory/modules/WorkflowSystem/extension.md` §3.9 |
| 人面向的"怎么用这套模板" | `skills/veloxdev-create-workflow/references/practices/gui/razor.md` 的 `## Item templates` |
