# WorkflowSystem — WinUI 适配器

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/winui.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码在 `Src/Adapters/VeloxDev.WinUI/WorkflowSystem/AttachedBehaviors/`；裸文件名相对这里。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.WinUI/WorkflowSystem/Input/WinUiInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势。
> 参考实现是 `Examples/Workflow/WinUI Trimmed/`（offset frame）；完整版用每条线自己的包围盒（§四·P3）。

---

## 一、这一家与契约的接法

七个角色都落在适配器里，与别家同名。视图池各层在 `WorkflowSystem/ViewHosting/`，由 `ViewSourcePipeline` 闭合成 Core 的 `ViewSourcePipelineCore<Panel, FrameworkElement, …>`；`ViewPool` 只保留附着属性入口；附着属性名与 `PART_*` 约定与 WPF 一致。契约之外多出来的公开成员：

**`WorkflowSurfaceBehavior.Refresh(UserControl host)`**（`WorkflowSurfaceBehavior.cs`）：解析 `PART_*` 走名称域查找（`FindName`，`ResolveNamedControls`），名称域挂在 `UserControl` 上、不在可视树上 —— 宿主换树或重套模板后必须再调一次 `Refresh`；别家靠可视树遍历自愈，没有这个成员。名称解析失败静默（`FindName` 返回 null，行为退化成没有缩放/小地图，不抛异常，§四·P5）。

- **`Viewport` 与 `Layout.ViewportOffset` 写在 `WorkflowSurfaceBehavior.ApplyVisibleRegion`**，触发链 `UpdateVisibleRegion` → `ApplyVisibleRegion`。挂树恢复：`CaptureViewportRestore` 在 `Refresh` 里取值（持久化延后，读模型即可），走既有 `DispatcherQueue` Low 队列，并**跳过那一轮的 `ApplyVisibleRegion`**（`ChangeView` 异步，此刻读到的是旧偏移；落地后的 `ViewChanged → Refresh` 再写）。见 [../extension.md](../extension.md) §3.9-10。
- **渲染就绪门在视图侧**，两个 demo 都过了：`Examples/Workflow/WinUI/Demo/Views/Workflow/PolylineCurveView.xaml.cs` 收在 `RenderReady` 属性里（`CanRender && 四端点非 NaN`）；`Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/LinkView.xaml.cs` 没有独立属性，在 `PublishCurve` 里现算同一个合取。

---

## 二、平台硬限制（决定了别家能照抄什么）

**L1 · 没有 Preview / 隧道阶段，且指针事件在到达自定义处理器前已被框架标记 handled。**
滚轮挂在 **`ScrollContentPresenter`**（覆盖整个视口，且在平台滚动那一层之前冒泡）、拿不到时退回**画布**，走冒泡、注册 `handledEventsToo: true`（`WorkflowSurfaceBehavior.HookWheel`）。首次挂接可能早于模板应用，模板/尺寸稳定后由 `RefreshWheelBinding` 重估，只在宿主引用变化时退订重挂（`SizeChanged` 的 Low 回调、`Refresh`、`OnZoomEnabledChanged`）。缩放与普通滚轮共用 `OnSurfaceWheel` —— `Ctrl` 且开着缩放走缩放；其余在内层无可滚余量时置 `e.Handled` 拦下平台滚动再路由（普通滚轮的位置与目标取自本笔滚动之前）。Ctrl+滚轮那一支不置 `Handled`，平台滚动仍可能发生。宿主上的 `control.PointerWheelChanged += …` 与 `control.AddHandler(UIElement.PointerWheelChangedEvent, …, true)` 都实测两格 0 行 —— 这家从不把滚轮交给宿主。挂接不跟 `ZoomEnabled` 走：解析到画布就装，卸载在 `UnhookWheel`，只改开关时 `OnZoomEnabledChanged` 补一次。

插槽连线同源：冒泡 `PointerPressed`/`PointerReleased`，不置 `e.Handled`，用下降沿 `ReleasePointerCaptures()` 代替「抢在子元素之前」（`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed`）。没有隧道相；四个手势的否决只能由组件自己路由这一笔按下（L9）。对照 WPF：走隧道 `PreviewMouseLeftButtonDown` 并置 `Handled`（`Src/Adapters/VeloxDev.WPF/WorkflowSystem/AttachedBehaviors/WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed` / `OnPointerReleased`）。

**L2 · 没有公共 `OnRender`。** 小地图只能是保留式元素：`WorkflowMinimapOverlay : Canvas`（`WorkflowMinimapOverlay.cs` 的类声明），`RebuildShapes` 复用 `Rectangle` 池并原地改 `Width/Height/SetLeft/SetTop`。重绘是节流而非去抖：`ScheduleRebuild` 配一个 ctor 里建的 16 ms `DispatcherQueueTimer`（去抖会让连续平移期间只画一次）；`Tick` 里吞 `COMException`（构造函数的 `catch`）。WPF/Avalonia/Jalium 覆写 `OnRender`/`Render`，MAUI 走 `GraphicsView`/`IDrawable`。

**L3 · `LayoutUpdated` 是逐元素的，且画布在节点子树布局之后才重排自己的子元素。**
节点自身的 `LayoutUpdated` 早于画布搬动子元素那一刻；插槽测量要读坐标宿主（`PART_Canvas`）在画布重排之后的通知（`WorkflowSlotLayoutBehavior.AttachCoordinateHost`，理由注释在 `LayoutState.CoordinateHost`）。坐标宿主只有一个订阅者：宿主经 Core `WorkflowCanvasArrangeHook`（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Scheduling/WorkflowCanvasArrangeHook.cs`）一次扇出（`CanvasArrangeLease`），每个节点不各挂一份宿主 `LayoutUpdated`。WPF 的 `LayoutUpdated` 整棵树一次 layout pass、天然 post-arrange，不需要两级。同源三个附带事实：`LayoutUpdated` 的 `sender` 恒为 `null`，只能用闭包捕获控件；`SizeChanged` 与之并行挂（`OnSizeChanged`）；两者都先比 `WorkflowLayoutStamp` 再同步 `Flush`（异步 hop 会晚一帧；其余触发的强制请求才走 `Schedule`，见 [../scheduling.md](../scheduling.md)）。

**L4 · 名称域查找只有 `FindName` 一条路。** 见 §一 的 `Refresh(UserControl)`。`PART_*` 必须真的落在 `UserControl` 的 `x:Name` 域里；「模板不生成 `x:Name="Root"`」的坑（`skills/veloxdev-create-workflow/references/practices/gui/winui.md`）与 demo 侧 `Examples/Workflow/WinUI/Demo/Views/Workflow/TreeView.xaml` 根元素的 `x:Name="Root"` 是这条限制的两面（有 `Root` 的是非 Trimmed demo）。

**L5 · 画布平移只能用合成变换。** `state.Canvas.Translation = new Vector3(ActualOffset.H, ActualOffset.V, 0f)`（`WorkflowSurfaceBehavior.ApplyLayout`，注释写明 WinUI 子元素不像 WPF 那样把 `RenderTransform` 绑到 `CanvasTransformBehavior.Transform`）。由此产生整套 offset frame（连线几何里烘进 `+offset`、元素定位到 `-offset`、`Clip` 三处清空），见 `gui/winui.md` 的「Adding your own content to a node」与「Links — the offset frame」。推论：

- 合成平移已经反掉画布平移，插槽锚点用 `SlotCoordinateSpace.CanvasLocal`（`WorkflowSlotLayoutBehavior.cs` 的 `WinUiSlotPartLocator.CoordinateSpace`；注释：`TransformToVisual` 到画布已经反转画布平移、不能再减 `ActualOffset`），Core 流水线写 `SlotAnchorFromCanvasLocal`（恒等形式）。用视觉中心形式会二次减去 `ActualOffset`，表现为每条连线整体偏一个常量。
- 指针世界坐标要手动补偿画布渲染平移（`WorkflowSurfaceBehavior.ToCanvasLocalCoordinates`，注释：少减一段不会报错，只会在平移/缩放后命中另一条线）：`EffectiveScroll + point − canvasTranslate − ActualOffset`。

**L6 · `DispatcherQueuePriority` 只有 Low / Normal / High 三档，没有 `Render`。** 「延后做、别挡当前帧」靠选档位 + 落地前重校验：

| 延后的事 | 档位 | 重校验 |
|---|---|---|
| 可见区域/虚拟化重算（`UpdateVisibleRegion`） | `Low`（`TryEnqueue`） | `ReferenceEquals(currentState, state)` |
| 一批视图的物化（`ViewPoolCore.ScheduleNextBatch`） | `Normal` 连续泵送；累计 48ms 后下一批 `Low` 让一帧（`ViewScheduler`） | 入队返回值交池复位 `scheduled`；批大小/预算由 `AdaptiveViewPoolPolicy` 决定 |
| 槽位同步的非布局触发（`WorkflowLayoutBatch.Schedule`） | `Normal`（`WorkflowSlotLayoutBehavior` 的 `WinUiSlotMeasurementHost.Post`） | 入队返回值交批次复位 `scheduled`；只有完整跑完的一趟才认指纹，没测全的不认（`WorkflowLayoutBatch.Flush`） |
| 小地图在 `ScrollViewer` 尺寸变化后的重算 | `Low`（`WorkflowMinimapOverlay.OnScrollViewerResized`） | —— |

在任何「异步重算 + 下一帧才生效」的宿主上，「排到低优先级」与「落地时确认自己还是当前那份状态」必须成对出现。

**物化泵的边界**：`ViewScheduler` 把批次交给 Core 的 `ViewBatchPump`（迭代执行批尾续排、不递归）；`Schedule` 只投递、从不调用 `batch`；低优先级重投被拒（调度器关闭）时就地跑完剩余批。

**这张表的代价**：`Low` 只在 Normal 队列空的时候才跑；持续每帧干活的动画会把仍排 `Low` 的那些饿住（TransitionSystem 对可见性一无所知；每个动画还各占一个自己重装填的 `DispatcherQueueTimer`）。症状不是画错，而是延迟：节点/连线物化慢一拍、可见区域重算落后、新连线不出现 —— 「迟迟不出现」和「一直看不到」是同一个开关。**这条是推断，不是实测。**

**L7 · WinRT 控件只能在有 XAML 运行时、且在 UI 线程上构造。** 小地图 ctor 里 `DispatcherQueue.GetForCurrentThread()?.CreateTimer()` 用 `?.` + `catch (COMException)` 兜住；在非 UI 线程构造就是永不重绘且不报错；在纯数据进程里构造则是类激活失败（同 TransitionSystem，见 `Src/Test/Functional/AutoTest/Samplers/UnreachableSamplers.cs` 里 MAUI `BindableObject` 那几条：`BrushSampler` / `ShadowSampler` / `TransformSampler`）。

**L8 · 命中测试全走 `DataContext` 契约类型，只剩一个 WinUI 内部类型靠比名字符串。** `IsSurfaceBlankInteraction` 对节点/插槽用 `DataContext is INodeComponent or ISlotComponent`（`IsWorkflowNodeOrSlotVisual`），对连线视图用 `DataContext is ILinkComponent`（`IsWorkflowLinkVisual`）—— 都是契约类型，重命名演示视图类型不影响判定。唯一的字符串比较留给 `ScrollContentPresenter`（WinUI 内部类型，适配器引不到）：`string.Equals(x.GetType().Name, "ScrollContentPresenter", StringComparison.Ordinal)`。没有 `BezierCurveView`/`PolylineCurveView` 的类名兜底。路由 `Target` 也用同一套 DataContext 判定（`ResolveTarget`，见 L9）。

**L9 · 四个自带手势的否决：组件自己路由这一笔按下，`PressRouted` 保证一笔只路由一次。**
没有隧道相，节点卡片与插槽比表面先跑，句柄只能由组件自己交回路由：`RouteComponentPress(control, component, e)` 的 `Target` 就是组件本身（`WorkflowSurfaceBehavior.RouteComponentPress`），节点拖动（`WorkflowNodeDragBehavior.cs` 的 `OnPointerPressed`）与插槽连接（`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed`）起手势前读它的 `PreventDefault`；表面平移先看 `SurfaceState.PressRouted`，没被路由过就自己路由并置位（`OnPointerPressed`），Ctrl+滚轮同样路由（`OnSurfaceWheel` 的缩放分支）。**卡片内的 `ButtonBase` / `TextBox` / `RichEditBox` / `PasswordBox` / `ComboBox` / `ToggleSwitch` / `RangeBase` 不能起拖动**：它们自己要吃下这一笔，`WorkflowNodeDragBehavior.OnPointerPressed` 若仍 `CapturePointer` 并置 `Handled`，子控件收不到 Release，Compile/Run 等按钮表现为点了没反应；`IsInteractiveSource` 从 `OriginalSource` 向上找这些基类并直接返回。

坑：不能用 `e.Handled` 代替这个标记 —— 表面的按下处理器是 `handledEventsToo: true` 挂的（`Attach` 的 `AddHandler`），无视 `Handled` 照跑；标记只由冒泡链上最后的连线处理器消费并清除（`OnLinkPointerPressed`）；那个处理器必须保持 `handledEventsToo: true`。

---

## 三、刻意背离（与另外六家不一样，以及为什么）

**D1 · 画布平移用合成 `Translation`，不是共享 `TranslateTransform` 的模板绑定。**
WPF/Avalonia 是「适配器设一个附着属性，节点与连线视图在 XAML 里把 `RenderTransform` 绑上去」（`Examples/Workflow/WPF/Demo/Views/Workflow/WorkflowView.xaml`、`Examples/Workflow/Avalonia/Demo/Views/Workflow/WorkflowView.axaml`、`Src/Templates/VeloxDev.WPF.Templates/working/content/workflow-tree-view/TemplateClass.xaml`）。WinUI 子元素不做那个绑定（`WorkflowSurfaceBehavior.ApplyLayout` 注释），平移由画布自己的合成变换承担。本条带一处注释与代码不符，见 §四·P1。

**D2 · 节点几何是「模板绑定 + 适配器命令式再写一遍」两套并存。**
示例模板里节点视图直接绑 `Canvas.Left/Top/ZIndex` 到 `Anchor`（`Examples/Workflow/WinUI/Demo/Views/Workflow/TreeView.xaml` 的 `NodeTemplate`），同时 `ViewArranger.ApplyGeometry` 又命令式写同样三个附着属性、外加 `Width`/`Height`（`ViewHosting/ViewArranger.cs`）。WPF/Avalonia 的 `ViewContainer` 只写可见性与绑定态，几何全交给模板（WPF `ViewArranger` 是 no-op）。机制：池化宿主 `behaviors:ViewPool` 挂在 `PART_Canvas` 上，`ViewContainer` 把模板视图直接 `Children.Add` 到 Canvas（`ViewHosting/ViewContainer.cs` 的 `Attach`），几何由适配器挂树后亲手写一遍，与模板绑定取同一个 `Anchor`、互为保险。`Width/Height` 是本家必需的（D3）。

**D3 · `Size` 为 `(0,0)` 时写 `Width/Height = double.NaN`，而不是 0。**
`ViewArranger.ApplyGeometry`：还没测量过，用 NaN 让平台自己定尺寸；WinUI 里 `Width = 0` 是「真的宽 0」，没有别家「0 表示未设」的约定，`Layout.ActualSize` 的后续写入依赖这一点。

**D4 · 缩放后同步重跑一次虚拟化，并强制三次 `UpdateLayout()`。**
`WorkflowSurfaceBehavior.OnSurfaceWheel`：`EnsureNegativeCover` 之后 `Canvas.UpdateLayout()` → `sv.UpdateLayout()` → `host.UpdateLayout()`（`ChangeView` 会按陈旧 extent 夹取滚动位置），紧接着 `VirtualizeAtScroll(...)`，世界原点那条分支也再跑一次。本家池化视图的几何更新排在低优先级（L6 表），不强制重排会「池化视图滞后缩放约 100 ms」（`gui/winui.md` 的「Pooled views can lag a zoom by ~100 ms」）。

**D5 · 网格装饰器不在适配器里，但它的虚拟化与刻度托管接线在适配器里。**
适配器目录里没有 `WorkflowGridDecorator`，装饰器是示例/模板产物（`Examples/Workflow/WinUI/Demo/Views/Workflow/WorkflowGridDecorator.cs`）；Razor 把它放进了适配器（`Src/Adapters/VeloxDev.Razor/WorkflowSystem/AttachedBehaviors/WorkflowGridDecorator.razor.cs`），WPF/Avalonia/MAUI/WinForms 与 WinUI 一样归模板/demo。契约要求的 `RulerBand → SetVirtualizeInset` 转发由适配器做（`WorkflowSurfaceBehavior.UpdateGridDecorator`：`SetVirtualizeInset(left: decorator.RulerBand, top: decorator.RulerBand)`）。`EnsureRulerOverlayHosted` 在装饰器视觉树按 `Name`/`Tag` 找 `PART_RulerOverlay`，插进 ScrollViewer 模板根 Grid：`ScrollContentPresenter` 之后、两根 `ScrollBar` 容器之前，并清 `Canvas.ZIndex=0`；模板根结构是 `Border#Root > Grid > { ScrollContentPresenter, 空 Grid, VerticalScrollBar 容器, HorizontalScrollBar 容器, ScrollBarSeparator }`；找不到槽位时裁剪刻度层兜底；无约定名刻度层时不裁剪装饰器（会连带剪掉内部 ScrollViewer 的滚动条）。启动早期 `Refresh`（窗口尚未挂载）时刻度层已在装饰器 `Children` 里，但 `VisualTreeHelper.GetParent(ruler)` 与 `ruler.Parent` 都是 `null`；判重与摘旧父以 `panel.Children.Contains/IndexOf(ruler)` 为准，避免 `RestoreRulerOverlay` 重复 `Add` 同一元素、抛 `0x800F1000`「Element is already the child of another element」并表现为 WinUI 启动崩溃。新接平台不要以「装饰器不归我」为由把 inset 那两行一起搬出去。

**D6 · 小地图指针按下总是重新居中，没有抓取锚点。**
导航归 Core `MinimapPipelineCore.PointerPressed` → `NavigateTo`；`WorkflowMinimapOverlay.OnPointerPressedHandler` 只把指针喂给管线。

**D7 · 小地图推给重绘的视口尺寸取 `ActualWidth/ActualHeight`，不是 `ViewportWidth/Height`**
（`WorkflowMinimapOverlay.OnScrollViewerResized` 读 `_scrollViewer.ActualWidth/Height`；`WorkflowSurfaceBehavior.UpdateMinimapOverlay` 推同一对值）。小地图是铺满表面的画布元素、尺寸即视口尺寸，实际渲染尺寸比 `ScrollViewer.ViewportWidth/Height` 可靠（后者中途会滞后或报大值）。

---

## 三点五、画布滚动与表面级按键

- **没有预览相时挂哪里**：挂滚动容器本身会漏，挂 `ScrollContentPresenter`（拿不到时退回画布）就不漏。`handledEventsToo` 救不回来：`Handled` 在 `ScrollViewer` 上跑时 presenter 已经滚过一段（实测一格漏 **74 DIP**，接管后会是 148 = 原生 + 自己那份）。presenter 在 `ScrollPresenter` 之内、平台滚动之前冒泡；退回画布同样早于 presenter（实测一格 **74**、四格 **296**，泄漏 0）。
- **步长**：这家自己的 `ScrollViewer` 一格 **74 DIP**（1 格 74、4 格 296）。
- **基线**：普通滚轮竖滚 74；Shift+滚轮也竖滚（WinUI 原生忽略 Shift，同 WPF/Jalium/MAUI/WinForms；只有 Avalonia 与浏览器原生横滚）。
- **`VirtualKey` 实测**（反射）：`LeftShift=160 / RightShift=161 / LeftControl=162 / RightControl=163 / LeftMenu=164 / RightMenu=165 / LeftWindows=91 / RightWindows=92`，A–Z `65–90`、Number0–9 `48–57`、F1–F12 `112–123`，八个修饰键都在算术区间外。Alt 拼作 `Menu`，`LeftMenu → LeftAlt`。
- **焦点**：没有可设的 `Focusable`，用 `Focus(FocusState.Pointer)`；按下就收焦点（`AddHandler(..., handledEventsToo: true)` 挂的按下处理器顶端，空白画布/节点/插槽/连线都看得到；可编辑控件与按钮由 `OwnsItsFocus` 排除），`RoutePointer` 里「悬停连线才收焦点」原样保留。点空白画布后 Ctrl+Z / Ctrl+Y 生效。
- **键**：target 是 `input.PointerTarget`，Delete 是唯一被吞的键。
- **Ctrl 分支的齐一性**：订阅方置 `PreventDefault` 时跳过缩放且不置 `Handled`，原生滚动仍可能发生 —— 与 WPF/Avalonia 参考实现逐字相同。

### 三点六、宿主级按下与焦点归属

- **宿主按下处理器只处理画布区域**：完整 Demo 把侧栏与画布装在同一个 `UserControl` 里，`OnLinkPointerPressed` 挂在宿主上、`handledEventsToo`；无条件 `host.Focus(FocusState.Pointer)` 会让侧栏元素列表按钮在真实慢点击（按住 100–150ms）时失焦：焦点跳到画布里的 SEED `TextBox`，按钮 `Click` 不落地 —— 表现为「点 Locate 只让输入栏获得焦点、HUD 不动」；同一刻 down+up 的合成点击不触发这个竞态。处理器开头用 `IsWithinScrollViewer(e.OriginalSource, state.ScrollViewer)` 判门：不在画布滚动容器里的按下直接 return。
- **卡片内的按钮要另一条判据**：节点卡上的 Compile/Run/Stop/Close 在滚动容器里，`IsWithinScrollViewer` 放行后仍会被 `surfaceViewer.Focus(FocusState.Pointer)` 收走焦点，`Button.Click` 不落地 —— 真实鼠标点 Compile 后 `Run` 永不高亮、节点不出现 `#N`，而 UI Automation `Invoke` 能编译（`Invoke` 不走指针与焦点）。`WorkflowSurfaceBehavior.OwnsItsFocus` 从 `OriginalSource` 向上找 `TextBox`/`RichEditBox`/`PasswordBox`/`ButtonBase`/`ComboBox`/`ToggleSwitch`/`RangeBase`，命中就跳过 Focus；空白画布、卡片面、插槽、连线仍收焦点。
- **焦点不能再落在宿主上**：`host.Focus(FocusState.Pointer)` 会沿焦点链落到节点卡第一个 `TextBox`（完整 Demo 的 SEED 输入框），`ScrollViewer` 随后 `BringIntoView` 把它滚进视口 —— 「Locate 几下再进画布 / 大幅拖动后画布闪回」的另一半根因。现在 `PART_ScrollViewer.IsTabStop = true`（`ResolveNamedControls`），两处 `host.Focus` 改成 `viewer.Focus(FocusState.Pointer)`（按下处理器与 `RoutePointer` 悬停连线收焦点）；键仍从滚动容器冒泡到宿主的 KeyDown。Trimmed Demo 没有可聚焦的节点输入，看不到这一条。
- **视图池按类型复用，TwoWay 选择器会把复位写回新节点**：`ViewContainer.Deactivate` 池化时把 `DataContext` 置空、`Activate` 复用时再赋新 VM；ComboBox 的 `SelectedItem` 在 `ItemsSource` 换引用（`EnumValues`/`CompileModeOptions` 每次 getter 都是新数组）时复位并回写 null —— 绑到非空枚举会变成 `default` = `Static`，绑到 `SelectedValue` 直接清空。表现：Enum Selector 卡滚出再滚回视口后 COMPILE MODE 自己变 Static、SELECTED METHOD 变空；再编译时 Static 拿不到分支键，整条下游 `Order = -1` 不执行（节点仍拿得到 `#N`）。修法在共享 VM `EnumSelectorNodeViewModel`：`SelectedValue` 忽略 null 并重推；`CompileMode` 的 UI 面走字符串 `CompileModeName`/`CompileModeNames`（WinUI 的 `EnumSelectorNodeView.xaml`），空值同样忽略。WPF 的 `VirtualizingStackPanel` 也是 `Recycling`，同一条判据可能成立但未实测。

### 三点七、滚动写入与扩张

- **滚动写入只有一个入口，读位置只认逻辑目标**：`RequestScroll(state, x, y)` 先记 `PendingScrollX/Y`（NaN = 该轴在途）→ `ApplyLayout` 用 `ActualOffset − (pending − 实际滚动)` 写 `Canvas.Translation` → 再 `ChangeView`。`OnViewChanged` 落地后清 pending，Translate 回到 `ActualOffset`；`OnDataContextChanged`、滚动容器换实例、目标落到可滚范围外都会清。所有读当前位置的地方（平移起点、`ToCanvasLocalCoordinates`、可见区、grid/minimap、滚轮/缩放起点）都走 `EffectiveScrollX/Y`，不能在 `ChangeView` 未落地时读 `HorizontalOffset`：`ChangeView` 异步，负向扩画布又同时改 `ActualOffset`（合成变换当帧生效），不补偿会先平移再被滚动拉回（非 Trimmed 大幅拖动/Locate 后的闪回）。小地图拖拽导航也必须走同一入口（`WorkflowSurfaceBehavior.TryRequestScroll(this, x, y)`）。在途目标有 **150ms 一次性定时器**兜底：`ChangeView` 被夹取/忽略、用户途中自己拖滚动条时，定时器清补偿并 `Refresh`。
- **平移越边先让布局认下新 extent，再读 `ExtentWidth/Height`**：`ClampScrollOffset` 只改模型（`Negative/PositiveOffset` → `ActualSize`/`ActualOffset`），`ScrollViewer` 的范围要到下一次布局才更新。`OnCanvasPanMoved` 用与 `CenterOn` 同形的修法：`ApplyLayout` → `Canvas.UpdateLayout()` → `ScrollViewer.UpdateLayout()` → `host.UpdateLayout()` → 再读 max（滚轮与定位本来就有三连）。非 Trimmed Demo 的 3600×1000 画布最容易碰到；Trimmed 画布大，普通拖动到不了边。

### 三点八、滚轮混合、闸门与实测

- **内外一起滚**：指针压在卡片内层可滚区上滚一格，有拦截时内层 `0→30`、画布 `0→74`；bypass（路由前 return）内层 `0→30`、画布完全不动。入口 `handledEnter=True` —— 内层 `ScrollViewer` 早已滚过并置 `Handled`，`handledEventsToo` 让我们照样跑到，再无条件 `e.Handled=true` + `ScrollBy(0, delta)`；外层那 74 是适配器叠上去的。默认 demo 数据下卡片全不溢出（`scrollableH=0`），验它必须先灌数据。
- **「两轴齐写」无观测副作用**：先把 H 平移到 60 再竖滚一格，H 精确保持 60；代码确实违背 `IWorkflowSurfaceScroller` 的「零增量不动那一轴」，但症状未复现，修它的理由是违反已写下的契约而非抖动。
- **横向/倾斜滚轮**：`agent-ui-harness.ps1` 的 `hwheel:`（`MOUSEEVENTF_HWHEEL`）已测。
- **闸门判据在本家必须叠加**：处理器挂在画布上、带 `handledEventsToo`，轮到我们时内层 `ScrollViewer` 已经跑过；实测内层到边那一格照样置 `Handled`（`off=(0,12) max=(0,12)` 仍 True），`if (e.Handled) return;` 单独不够（会吞掉到边那一格）。成立的判据：只要内层沿这一笔方向仍有余量，这一笔归它；停在边界（max 或 0）才交回画布。改前内层 `0→9→18→27` 且画布同时 `0→74→148→222`；改后内层有余量时画布恒 `0,0`，到边那一格画布 `0,74`、此后每格 +74。边缘：改后第 8 格起撑大 `3600×1000 → 3600×1150`（+150 = 0.15×1000），中部步长仍 74（3 格 = 222）。这家没有原生滚动链，每格画布滚动都必然是适配器自己的 `ScrollBy`。
- **`DeltaX` 硬编码 0 已修**：`hwheel` 两次改后 `H 0→74→148`、`V=0`；Ctrl+横滚不进缩放分支、当普通横滚处理（设计选择，非实测）。
- **卡片内层 `ScrollViewer` 的滚轮步长不是常量**：视口 `vp=60` 时实测 9 DIP/格，高视口下 30/格。

---

## 四、坑（带依据）

**P1 · `WorkflowCanvasTransformBehavior` 的 `OnTransformChanged` 注释与代码不符。**
注释写「节点与连线视图在 XAML 里把自己的 `RenderTransform` 绑到这个附着属性」，但 WinUI 侧只有 `WorkflowSurfaceBehavior.ApplyLayout` 经 `Apply` 写它，没有任何 WinUI `.xaml`（适配器、模板、两个 demo）读过它；那样绑的只有 WPF/Avalonia 的 demo 与 WPF 模板（§三·D1）。读它的人会去模板找绑定，或补上它，与 `Canvas.Translation` 叠加成双倍位移。`OnTransformChanged` 为空是对的（只是通知载体）。

**P2 · 池化视图的几何订阅由 `ViewLayoutTracker` 统一持有，落地前重校验。**
`ViewArranger.Arrange` 每次按新 item 重订，`ViewContainer.Deactivate`/`Destroy` 释放；跨线程属性变更 `TryEnqueue(Low, …)` 落地时先确认 `_entries[view].Source` 仍是该 item（`ViewLayoutTracker.Track`）。一帧内视图被回收复用给另一 ViewModel 时旧几何不会写到新宿主上；`Deactivate` 之后订阅已释放。

**P3 · 连线视图的盒子绝不能绑画布尺寸；完整版用每条线的包围盒。**
把 `PolylineCurveView` 的 `Width/Height` 绑到画布 `ActualWidth/ActualHeight` 时，曲线伸出画布（节点锚点/尺寸不必落在 `OriginSize` 内）或缩放/长大的一帧里尺寸落后，线会被裁在画布边。现在 `PolylineCurveView.RefreshGeometry` 取四次贝塞尔四点的 min/max（加 `BoxPadding` 覆盖光晕/圆头），视图 `Width/Height` 设为这个包围盒、`RenderTransform` 平移回包围盒原点，几何与合成线段都写成「原始坐标 − 原点」；模板里已无 `Width/Height` 绑定。Trimmed 的 `LinkView.UpdatePath` 用 offset frame（`Canvas.SetLeft(−ActualOffset)`、宽高 `ActualSize`、几何烘 `+offset`），适用于画布尺寸能覆盖内容的模板。共同点：不要按画布尺寸裁线。

**P4 · `MeasureParts` 的 `_measuring` 守卫是 try/finally。**
`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/SlotLayout/SlotLayoutPipelineCore.cs` 的 `MeasureParts`：`_measuring` 在 `finally` 里复位；异常跳过复位会让槽位同步永久停止且不报错。`WinUiSlotPart.MeasureCenter` 另吞掉 `TransformToVisual` 的 `ArgumentException` 并返回 null（流水线退回节点局部空间）；未测量的部件由 `ISlotPart.IsMeasured`（`ActualWidth/Height > 0`）判出，`ScheduleRetry` 排 Low 重试。

**P5 · 名称解析失败是静默的。** `FindName` 找不到返回 `null`，行为退化成没有缩放/小地图、不抛异常（`ResolveNamedControls`）。改模板布局后要调 `Refresh(UserControl)`。

**P6 · 小地图在非 UI 线程构造 = 永不重绘且不报错**（L7）。定时器建不出来时没有补偿路径。

**P7 · 入队被拒必须复位旗标，不复位即永久失效。** `ViewPoolCore.ScheduleNextBatch` 与 `WorkflowSurfaceBehavior.UpdateVisibleRegion` 都是「先置旗标 → `TryEnqueue` → 回调清旗标」。视图池由 `ViewScheduler.Schedule` 返回 `TryEnqueue` 的真实结果，池在 `false` 时立刻复位 `scheduled`；`UpdateVisibleRegion` 同样在拒绝时复位并 `Debug.WriteLine`。不复位的话队列关闭时回调永远不跑 ⇒ 旗标永远立着 ⇒ 之后每次调用第一行返回 ⇒ 画布一个视图都不会再加。症状好认：小地图照旧画（读模型，不读这批视图），画布上节点/连线却没了。`WorkflowMinimapOverlay.OnScrollViewerResized` 也丢返回值但没旗标，只丢一次更新，下一次事件补上。槽位同步走 Core `WorkflowLayoutBatch`：`post` 返回真实结果，`Schedule` 在 `false` 时复位 `scheduled`；`WorkflowSlotLayoutBehavior.ScheduleRetry` 用 `state.RetryQueued` 旗标，拒绝时复位。

  与 P4 同一教训，正确范形在 `ScheduleRetry`：用可判定条件（`ISlotPart.IsMeasured`）判断「还没测量」并排 Low 重试。另外，Agent 对话进行中节点/连线概率消失的成因在 Core 空间索引而非本家：`Insert` 时边界为空的条目只登记、不进网格，之后只靠可能不来的 `PropertyChanged` 补进去 ⇒ 不在任何格子里、重入 Viewport 也救不回来。修在 `SpatialGridHashMap.Query` 先 `EnsureIndexed()`，见 [../architecture.md](../architecture.md) §3.5 与 `SpatialIndexFreshnessTests`。

**P8 · 空白处按下判定只对 `ScrollContentPresenter` 一个类型名字符串敏感**（L8）。节点/插槽/连线都走 `DataContext` 契约类型，演示重命名连线视图类型（`BezierCurveView`/`PolylineCurveView`）不影响手势归属。

**P9 · 保留模式下「写进去的几何 = 画出来的东西」；连线视图必须在每个入口重算渲染状态。**
本家没有 `OnRender`，`PolylineCurveView` 的整幅画面由两类元素承载：3 条静息线各一个 `Path`（`BezierSegment`），彗星 24 段（16 尾 + 8 光晕）在合成层、是 `CompositionSpriteShape`（P10）—— 几何只由依赖属性变更驱动重写。Avalonia/WPF/Jalium 同一视图每帧重算，`_length <= 0` 这类守卫被 NaN 穿过最多错一帧；这里错的是永远 —— 写进去什么就一直画什么。同一视图有两个不触发 `Loaded`/`Unloaded` 的入口必须自己挂：`DataContextChanged`（池化视图改绑/回收，`ViewContainer.Deactivate` 只改 `Visibility` + `DataContext`、从不摘树）以及「本帧没有属性变化」。两条硬规则：**几何里不许出现 NaN**（NaN 参与的比较全是 false，`_length <= 0`、`lo >= _length` 都拦不住，NaN 点画不出任何东西）；**「停周期」不能只挂 `Unloaded`**（池化视图永远等不到它，旧链接的 `Transition` 会一直按帧写那 24 段合成段，表现为整体略不流畅）。

`Examples/Workflow/WinUI/Demo/Views/Workflow/PolylineCurveView.xaml.cs` 的 `Refresh()` 是几何/显隐/周期重算入口（颜色/粗细/高亮走 `OnChanged` → `UpdateRestingLine` + `RedrawComet`，不经过它），`RenderReady` 是唯一门。参照写法在 Trimmed 的 `Examples/Workflow/WinUI Trimmed/Demo/Views/Workflow/LinkView.xaml.cs`：构造里挂 `DataContextChanged`（处理器 `OnDataContextChanged`，注释明写池化复用与「hide 会先给一个 null 的 DataContext」），发布曲线时现算同一个 `CanRender && 四端点非 NaN` 合取（`PublishCurve`）。

`SlotView` 确实漏了第二条：非 Trimmed 的 `Examples/Workflow/WinUI/Demo/Views/Workflow/SlotView.xaml.cs` 在 `Loaded` 起波纹周期、只在 `Unloaded` 停，池化节点视图永远等不到 `Unloaded` ⇒ 每个曾物化过的节点都把端口波纹一直画下去（每帧约 16 次属性写入，写进 `Collapsed` 元素；每个 SlotView 还各占一个 60 fps 的 `DispatcherQueueTimer`）。Trimmed 的 `SlotView` 与 `Src/Templates/VeloxDev.WinUI.Templates/` 那份都没有周期，这一条只属于非 Trimmed demo。

`TimerNodeView` / `EnumSelectorNodeView` 的端口用 `Visibility="{Binding DataContext.HasInputSlot, ElementName=Root, …}"` 收起（`TimerNodeViewModel.HasInputSlot`、`EnumSelectorNodeViewModel.HasInputSlot`），折叠与 `InputSlot is null` 是同一件事。祖辈（节点视图）被折叠对子元素完全不可观察：`Visibility` 不继承、`IsLoaded` 仍为 true、`EffectiveViewportChanged` 在祖辈 `Collapsed` 时根本不触发 —— 「被回收」只有 `DataContext` 一个入口。

**P10 · 每帧写布局属性 = 每帧让整块画布重排一次（2026-10-01 实测）**

XAML 里改 `Shape` 几何（`PathGeometry` 的点）或 `Width/Height`/`StrokeThickness` 会让该元素测量失效，一路冒到画布 ⇒ 整个 `PART_Canvas` 重排一次，视图是否在池里、是否 `Collapsed` 都拦不住（只要还挂在树上）。实测方法：`PART_Canvas.LayoutUpdated` 计数 + 1s `DispatcherQueueTimer` 写 `%TEMP%` 日志（不挂调试器也能跑）。空闲（鼠标不动）画布重排次数/秒：原始约 60；只关彗星约 60（来自 SlotView）；只关波纹约 60（来自彗星）；两条都关 0。⇒ 两条动画各自单独就足以按帧重排；彗星那条曲线：FPS 60 → ~65、30 → ~75、15 → ~65、2 → ~6、1 → ~4、关掉 → 0。

改法（两处都已落地）：

1. **`SlotView`：`Width/Height` → `ScaleTransform`**（官方性能指南点名「animate `ScaleTransform.ScaleX`/`ScaleY` instead of the `Width` and `Height`」）。四个圆按基准尺寸建一次，每帧只写 `ScaleX/ScaleY` 与 `Opacity`。实测约 930 次/秒的端口重画下，重排从 60–108/s 降到 0。
2. **`PolylineCurveView` 的彗星：从 XAML `Path` 搬到合成层。** 24 段改成 `ShapeVisual` + 24 个 `CompositionSpriteShape`，几何用 `CompositionLineGeometry` 的 `Start`/`End`（每帧写两个 `Vector2`）。合成对象不参与 XAML 布局，实测两条动画全开、彗星仍以 60 fps 重画时，重排 0–3/s。

搬运事实：`CompositionPathGeometry` + `TrimStart`/`TrimEnd` 走不通（要 `CompositionPath`，要 `IGeometrySource2D`，C# 里只有 Win2D 的 `CanvasGeometry` 能提供；`CompositionLineGeometry` 是纯 C# 可达的，且与那 24 段直线一一对应，代价是每段只有一条直线，段够短时看不出差别）；子视觉与 XAML 内容谁在上不要赌，多插一层什么都不画的末位 `Grid` 当载体钉死顺序；合成层没有 `Visibility`（布局概念），出窗的段把画刷 `Color` 写成透明；`ShapeVisual.Size` 要跟着视图尺寸走（`SizeChanged` 同步），不跟着走线段会被裁。

通用判据：这一家任何「每帧都在动」的东西，先问它写的是不是布局属性。是 → 按帧重排整个画布，微优化救不了（实测把 24 次恒定 `StrokeThickness` 写入挪出逐帧路径、把每条 `Path` 的 Width/Height 钉死都不减重排 —— `Shape` 只要几何变了就无条件失效测量）。不是 → 可能免费（`SlotView` 改完后如此）。

**P12 · 节点 Z 序只能有一个写入者。** `ViewArranger.ApplyGeometry` 不能在每次 `Anchor`/`Size` 变化时写 `Canvas.SetZIndex(view, layer)`：组选把选中节点抬到 `5100+layer` 以越过 z=5000 的透明选框 blocker，几何更新（节点/组拖动或视图重排）再把层号写回去会把节点压回 blocker 下，表现为组选后拖一次节点/画布就再也点不中内部节点。WinUI 的节点 Z 序由模板的 `Canvas.ZIndex="{Binding Anchor.Layer}"` 与宿主选中视觉（`NodeSelectionVisual` 监听 `Anchor` 重写）负责，`ViewArranger` 只管位置/尺寸。

`PolylineCurveView` 不自己跑周期：WPF/Avalonia/WinUI 共用 `Examples/Workflow/Common/Lib` 的 `WorkflowFlowClock`，每棵树一条 30fps 周期，所有 LinkView 订同一个 `LateUpdate`；视图 tick 只把 `BandHead`/`BandIntensity` 抄进字段并 `RedrawComet()` 一次。一棵树无论多少链接都只有一个帧调度器，两个标量同帧落地。

**P11 · `OnLinkKeyDown` 只吞 `Delete`。** 置位只在 `Windows.System.VirtualKey.Delete` 上（`WorkflowSurfaceBehavior.OnLinkKeyDown`，与 Avalonia 的「非 Delete 直接 return」、Jalium 的「只吞 Delete」同形）。实测悬停连线上按 PageDown：视口从 `0,0` 滚到 `0,437` —— `ScrollViewer` 是宿主下代，冒泡相先处理，宿主再置 `Handled` 追不上它；被吞的只是继续往宿主之上（窗口级处理器）的那一段。这是对齐，不是键盘不可用的修复。

---

## 五、连线交互落点（命中在 Core，右键菜单接线在适配器）

右键菜单接线在 `WorkflowSurfaceBehavior` 的 `WireLinkMenu` / `ShowLinkMenu` / `UnwireLinkMenu`（挂附着属性 `LinkMenuKey`）；模板与两个 demo 的 code-behind 只剩 `InitializeComponent()`（Trimmed/模板）或自身设置（非 Trimmed），菜单条目在表面的 `<UserControl.Resources>` 里声明。

**命中在 Core，不在元素上。** 连线视图整块不可命中：`PolylineCurveView` 在 `UpdateInteractivity` 里恒置 `IsHitTestVisible = false`、`IsTabStop = false`，三条静息线各自的 `Path` 也恒为 `false`（`RestingStroke` 处）—— 它是整块画布大小，一旦可命中就把画布手势全吃掉。判定由视图把画出的曲线发布给 Core（`_boundLink?.PublishCurve(RenderReady ? _curve : null, this)`），适配器 `RoutePointer` 先按 `ResolveTarget` 从来源视觉 `DataContext` 认节点/插槽，都不认才落到 `tree.HitTestVisibleLinks` 做几何判定（`WorkflowSurfaceBehavior.cs` 的 `RoutePointer` / `ResolveTarget`），半径 `LinkHitTestEx.DefaultHitRadius = 6d`（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Interaction/LinkHitTestEx.cs`，画布单位、不随缩放放大，见 `HitTest` 的 remarks）；带宽 ≈±6px，与「把 halo 描边设成可命中」那套 ±5.5px 同量级但机制不同。**输入仍要够得着宿主**：`PART_Canvas` 本身 `Background="Transparent"`（`TreeView.xaml` 的 `PART_Canvas`）提供元素级命中面；行为侧 `PointerMoved += OnPointerMoved`（`Attach`）、按下走 `AddHandler(..., handledEventsToo: true)`（`Attach` 的 `PointerPressedEvent` 注册）。

| 事 | 代码落点 | 依据 |
|---|---|---|
| 命中 | Core 几何判定 `HitTestVisibleLinks`（半径 6，跳过橡皮筋与被节点卡盖住的线）；视图只发布曲线、全程不可命中 | `WorkflowSurfaceBehavior` 的 `RoutePointer` / `ResolveTarget`、`LinkHitTestEx.HitTest` / `HitTestVisibleLinks`；`PolylineCurveView.xaml.cs` 的 `UpdateInteractivity` / `PublishCurve` |
| 选中即取焦点 | 适配器：`OnPointerMoved`（经 `RoutePointer`）／`OnLinkPointerPressed` 各 `Focus(FocusState.Pointer)` 一次（悬停到线上即取，不用先点） | `WorkflowSurfaceBehavior.RoutePointer`、`OnLinkPointerPressed` |
| 右键菜单 | `WireLinkMenu` 按 `LinkMenuKey` 解析 `MenuFlyout` 资源、订输入面 `Input.PointerPressed` 与树的 `LinkRemoved`；弹出时画布坐标转锚点坐标、逐条喂 `DataContext`、`ShowAt(PART_SurfaceBorder, …)`，`Opened`/`Closed` 订在 `MenuFlyout` 上报回输入路由（置/放 `IsSuspended`）。菜单那条线离 `tree.Links` 时树报 `LinkRemoved`，表面按 `ReferenceEquals(state.MenuLink, link)` 认领并 `Hide()` 自己那份 | `WorkflowSurfaceBehavior` 的 `WireLinkMenu` / `ShowLinkMenu` / `UnwireLinkMenu` / `FindResource`；资源在 `TreeView.xaml`（非 Trimmed/Trimmed）与模板的 `MenuFlyout x:Key="LinkContextMenu"` |
| 删除 | 菜单项 `Command="{Binding DeleteCommand}"`（条目 DataContext 由适配器在 `ShowAt` 前逐条喂成被按的连线）；Delete 键由宿主执行 | `TreeView.xaml` 的 `MenuFlyoutItem`；`WorkflowSurfaceBehavior.OnLinkKeyDown`；`Examples/Workflow/WinUI/Demo/Views/Workflow/TreeView.xaml.cs` 的 `KeyDown` 处理器 |

四条要点：

1. **视图整块不可命中**：给连线视图加 `Background` 会把它变成命中面：它是整块画布大小（P3），加了背景就会把画布平移整个吃掉 —— 这正是恒置 `IsHitTestVisible = false` 的原因。`SlotView.xaml` 那句「命中面是控件自己的 `Background`」是给小控件的规矩；命中落在 Core 曲线判定上。
2. **元素命中那条路**：根 `UserControl` 没有 `Background` 时，画出来的内容全是 `Path` 且逐个 `IsHitTestVisible = false`，容器 `Grid` 也无背景 ⇒ 元素命中面为空，`PointerEntered`/`PointerMoved`/`RightTapped` 一个都不派发。实测（SendInput + 闭环伺服）：指针停在线体正上方（48×48 邻域体色像素 120–186）线体仍静息青色；从窗口外跳进来再压线体也没高亮；同一窗口里空画布左键拖动照常平移 —— 窗口收得到输入，是这个视图收不到。现在判定已由 Core 几何取代。
3. **右键入口是表面的 `PointerPressed`（右键），不是 `RightTapped`**：`WorkflowSurfaceBehavior` 冒泡转发按下（`AddHandler(PointerPressedEvent, handledEventsToo: true)`，`Attach`），`ShowLinkMenu` 订在输入面的 `Input.PointerPressed` 上、判 `e.Button == Right` 与 `e.Target is ILinkComponent`。否决菜单在更靠前一级（连线自己）订同一条 `Input.PointerPressed` 置 `e.Handle.PreventDefault`，`ShowLinkMenu` 读它。
4. **WinUI 特有四件**：(a) `MenuFlyout` 继承 `FlyoutBase → DependencyObject`，不是 `FrameworkElement`，没有 `DataContext` —— 资源里的菜单不在可视树、绑定拿不到上下文；`ShowLinkMenu` 在 `ShowAt` 前逐条把连线喂给条目（`foreach (var item in state.LinkMenu.Items) if (item is FrameworkElement element) element.DataContext = e.Link;`），用户只要在 `MenuFlyoutItem` 上写 `Command="{Binding …}"`。(b) 资源 `MenuFlyout` 要自己给 `XamlRoot`：`ShowAt` 前写 `state.LinkMenu.XamlRoot = host.XamlRoot`；`MenuFlyout.Closed` 是唯一的收起通知，订在 `WireLinkMenu` 里报 `Closed`。(c) 弹窗寿命由树的 `LinkRemoved` 判、表面只收自己的弹窗（`ReferenceEquals(state.MenuLink, link)` → `Hide()`），收起照常走 `Closed` 报回、`IsSuspended` 放开。(d) WinUI 没有 `TryFindResource`：`FindResource` 从宿主沿父链逐级查 `Resources`、最后落到 `Application.Current.Resources`；菜单资源声明在该表面自己的 `<UserControl.Resources>` 里，第一站就是宿主本身。

**这家没有「悬停取焦点 ⇒ 画布跳一段」的代价**（不同于 Avalonia/WPF 的 `BringIntoViewOnFocusChange` 症状）。焦点由适配器给：悬停到线上时 `RoutePointer` 对宿主 `UserControl` 做 `Focus(FocusState.Pointer)`（按下时 `OnLinkPointerPressed` 再来一次）。实测：把视口滚到非聚焦偏移（`视口(画布) 1998, 421`）后，指针逐步走到线上 → 体色（105 像素）变暖色（306）= 高亮，随后 `VK_DELETE` 删线 = 焦点确实拿到，而 `视口(画布)` 前后都是 `1998, 421`（UI Automation 读 HUD 浮层文本，不依赖前台窗口）。没查到官方文档的明确条件（当时取不到 learn.microsoft.com），只留实测结论。连线视图 `IsTabStop = false`（`PolylineCurveView.xaml.cs` 的 `UpdateInteractivity`）；若改这条路径，可用的防线是 `ScrollViewer.SetBringIntoViewOnFocusChange(…)`（别把整块画布的自动滚进视口关掉）。

**虚拟连接（橡皮筋）的可见性**（实测）：

- **被卡挡住是合法的**：橡皮筋在连线层，连线层在节点卡之下（非 Trimmed `Canvas.SetZIndex(this, -100)`，Trimmed 模板 `Canvas.ZIndex="-1"`）⇒ 指针还压在卡上时本来就被挡住，「越过一段距离才看到」的距离 = 从插槽到卡外。实测非 Trimmed（输出插槽在卡右边缘）：上下拖 20px 就看到；向卡内拖到 650px 看不到。
- **「没画出来」的根因**：`LinkView.UpdateLayoutSubscription()` 只从 `Sender/Receiver.Parent.Parent` 找承载树，而虚拟连线两端故意没有父节点（`IsVirtualLink` 按此判）⇒ `_layout` 恒为 null ⇒ `UpdatePath` 的 `if (w > 0 && h > 0) { Width = w; Height = h; }` 从不生效 ⇒ 视图盒子退化成 `actualH=0`（正常应为 1340）⇒ 保留模式 `Path` 被元素边界剪掉 ⇒ 橡皮筋从按下第一帧就不可见（修前每档拖拽 20/60/150/300/600/900/1200px 整幅画布 0 像素变化）。修法：`tree ??= FindHostTree();` 沿宿主链（`Parent as FrameworkElement` → `DataContext is ITreeComponent`）找树；修后 `actualH=1340`、20px 拖拽 30 像素、150px 346 像素（bbox 148×4），连跑两遍一致。
- **同一段代码也在 item 模板里**（`Src/Templates/VeloxDev.WinUI.Templates/working/content/workflow-link-view/TemplateClass.xaml.cs` 的 `UpdateLayoutSubscription`），已同步修（模板内容在本仓库没有编译校验，只有静态依据 + 同形代码在 demo 侧的运行时验证）。
- **量这块的陷阱**：(1) Trimmed 的线是白色 `#DDFFFFFF`（`LinkTemplate` 对所有线都写它，「是不是虚拟」由 `LinkView` 从数据上下文推，模板从不绑 `IsVirtual` DP），拿青色筛找不到；(2) 插槽拖拽同时平移画布（`WorkflowSlotConnectionBehavior` 不置 `Handled`，实测一次 260px 拖拽改了 7154 像素），像素判定要扣掉平移；(3) `WindowFromPoint` 要按进程号比而不是句柄（XAML 在 `InputSiteWindowClass` 子窗口里）；(4) 指针必须「走」到线上（多步小位移），一步 `SetCursorPos` 不派发 `PointerEntered`/`PointerMoved`；(5) `MoveWindow` 对这家窗口不生效，要挪窗口/改尺寸用 `SetWindowPos(hwnd, None, x, y, w, h, SWP_NOZORDER|SWP_NOACTIVATE)`。

**实测（完整版 demo）**：悬停 → 线体从静息色变高亮暖色并加粗成 OrangeRed；`VK_DELETE` → 悬停那条被删、两端端口变灰；右键 → `MenuFlyout` 一项 `Delete` → 点它 → 线消失。回归：空画布左键拖仍平移、节点拖拽仍生效、端口拖动仍出橡皮筋（空处释放即取消）、Ctrl+滚轮仍缩放。

---

## 六、核不到的东西

- 「WinUI 上池化视图可能在离树状态下收到属性变更」不成立：池化视图从不离开视觉树 —— `ViewContainer.Deactivate` 只做 `Visibility = Collapsed` + `DataContext = null` + 退订 + 入池，从池里取回时不 `Children.Add`。跨线程属性变更订阅在 `ViewLayoutTracker`，落地前重校验（P2），与离树无关。
- `WorkflowCanvasTransformBehavior` 错注释的具体来历无法考证，只能确证现状与注释不符（P1）。
