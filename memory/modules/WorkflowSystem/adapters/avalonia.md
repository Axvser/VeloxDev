# WorkflowSystem — Avalonia

> 契约、七角色与注册位置见 [../extension.md](../extension.md) §3.9 / §4.3；连接/视图层逐角色做法见 `skills/veloxdev-create-workflow/references/practices/view-layer.md` 与本家 `references/practices/gui/avalonia.md`。连线交互规则见 [../architecture.md](../architecture.md) §3.6。
> 代码在 `Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/AttachedBehaviors/`；裸文件名相对这里。
> **输入映射**：平台到标准输入的翻译在 `Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/Input/AvaloniaInputMapper.cs`；`WorkflowSurfaceBehavior` 只留原生事件、命中与手势。
> 平台 API / IL 实测基于仓库锁定版本 Avalonia 11.1.0（`Src/Adapters/VeloxDev.Avalonia/VeloxDev.Avalonia.csproj` 的 `AvaloniaVersion`）。

---

## 一、七个视图角色

| 角色 | 这家的类 | 形状要点 |
|---|---|---|
| 画布宿主 | `WorkflowSurfaceBehavior`（`sealed class : AvaloniaObject`） | 附着公开属性 + 私有 `State`；部件靠 `control.FindControl<T>(name)` 解析，并由 `SurfacePartRegistry` 登记 |
| 画布变换 | `WorkflowCanvasTransformBehavior`（`sealed class : AvaloniaObject`） | WPF/WinUI 同名类是 `static class`，这家不能，理由见 §二·1 |
| 视图池 | `ViewPool` + `ViewSourcePipeline`（`WorkflowSystem/ViewHosting/`） | `ViewPool` 要注册附着属性，继承 `AvaloniaObject`；各层为无附着属性的普通类，见 [../view-hosting.md](../view-hosting.md) |
| 节点拖拽 | `WorkflowNodeDragBehavior`（`sealed class : AvaloniaObject`） | 只认左键；位移在坐标宿主空间计算 |
| 插槽连接 | `WorkflowSlotConnectionBehavior`（`sealed class : AvaloniaObject`） | 按下发送、同元素上松开接收；按下后主动释放指针捕获（§三·3） |
| 插槽布局 | `WorkflowSlotLayoutBehavior`（`sealed class : AvaloniaObject`） | 三条写回路径，全部交给 Core `SlotLayoutPipelineCore`（§三·4） |
| 网格装饰器 / 小地图 | `WorkflowMinimapOverlay`（`class Control, IWorkflowMinimapOverlay`）；网格装饰器由 demo/模板提供 | 小地图覆写 `Render(DrawingContext)`，`RulerBand => 0`（`WorkflowMinimapOverlay.cs` 的 `RulerBand`）；装饰器 `Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/WorkflowGridDecorator.cs`（`sealed class : Panel, IWorkflowGridDecorator`，`RulerBand => RulerThickness`）；刻度层 `Name = "PART_RulerOverlay"`，`EnsureRulerOverlayHosted` 按模板 ScrollBar 名插进模板根 Grid，失败时裁剪刻度层；无约定名刻度层时不裁剪装饰器（会连带剪掉内部 ScrollViewer 的滚动条） | net461/netstandard2.0 没有 `Math.Clamp`/`MathF`，刻度层插入索引与兜底裁剪宽度要用 `Math.Min`/`Math.Max`。

---

## 二、平台硬限制

### 1. 附着属性只能走泛型 `AvaloniaProperty.RegisterAttached<TOwner, THost, TValue>` —— 于是行为类不能是 `static class`

注册签名把所有者类型放在类型参数里（`WorkflowSurfaceBehavior.cs` 的 `IsEnabledProperty` 等、`ViewPool.cs` 的 `ItemsSourceProperty` / `TemplateSelectorProperty`）；C# 不允许静态类作类型参数（CS0718）。仓库统一写 `public sealed class X : AvaloniaObject`（`WorkflowSurfaceBehavior` / `WorkflowCanvasTransformBehavior` / `ViewPool` / `WorkflowNodeDragBehavior` / `WorkflowSlotConnectionBehavior` / `WorkflowSlotLayoutBehavior`）。

接新平台时这里不能照抄 WPF：`WorkflowCanvasTransformBehavior` 方法体与 WPF 逐字相同，只有外壳不同 —— WPF 用 `DependencyProperty.RegisterAttached(...)`，Avalonia 用 `AvaloniaProperty.RegisterAttached<WorkflowCanvasTransformBehavior, Control, ITransform?>("Transform")`。Avalonia 也有收 `System.Type` 所有者的两参重载，仓库一律走泛型那条。

### 2. 属性变化回调挂在静态构造里，签名是 `(THost, AvaloniaPropertyChangedEventArgs)`

```csharp
static WorkflowSlotConnectionBehavior() { IsEnabledProperty.Changed.AddClassHandler<Control>(OnIsEnabledChanged); }
```

（`WorkflowSlotConnectionBehavior.cs` 的静态构造、`ViewPool.cs` 的静态构造及其 `AddClassHandler`。）WPF 是在 `PropertyMetadata` 里传回调、签名 `(DependencyObject, DependencyPropertyChangedEventArgs)`。回调第一参数是宿主控件而不是属性所有者；回调里要自己再取一次 `State` 附着属性（如 `WorkflowSurfaceBehavior.cs` 的 `OnZoomEnabledChanged`）。

### 3. 没有 `PreviewMouseWheel` —— 滚轮缩放与普通滚轮都靠隧道路由

`HookZoom` 上方注释：Avalonia 没有 `PreviewMouseWheel`，滚轮在 `ScrollViewer` 上做隧道（`viewer.AddHandler(InputElement.PointerWheelChangedEvent, state.ZoomHandler, RoutingStrategies.Tunnel)`，`OnZoomPointerWheelChanged`），只有 Ctrl 且开着缩放才处理并置 `e.Handled = true`。

**普通（非 Ctrl）滚轮挂在宿主隧道相**：`control.AddHandler(InputElement.PointerWheelChangedEvent, OnPointerWheel, RoutingStrategies.Tunnel)`（`Attach` 装、`Detach` 卸）。`OnPointerWheel` 先判 `InnerScrollViewerHasRoom`：内层还有余量就 return（不置 `Handled`、不路由、不默认滚，让原生滚动链自己走）；到边或空白处才 `RoutePointer`，路由后置 `e.Handled = true`，没人 `PreventDefault` 就默认竖滚。挂冒泡相会多投递且取到滚动之后的位置与目标，必须留在隧道相。Ctrl+滚轮同样先过输入路由（§二·10）。

### 4. `GestureRecognizerCollection` 只公开 `Add` —— 删内置手势识别器必须反射

`WorkflowSurfaceBehavior.cs` 的 `OnScrollViewerLayoutUpdated`：ScrollContentPresenter 上的 `ScrollGestureRecognizer` 会在拖动中途抢走指针捕获（触摸平台必现），而 `GestureRecognizers` 是 `IReadOnlyCollection`、没有 Remove。代码反射取私有字段 `_recognizers`（`List<GestureRecognizer>`）并 `RemoveAll(ScrollGestureRecognizer)`，随后立刻退订 `LayoutUpdated`，避免每帧重扫。字段名是私有的，Avalonia 改名就静默失效（回到拖动被抢捕获）。注册 Tunnel 的两处（滚轮与按下路由）都不是为了抢在识别器之前。

### 5. 自绘入口是 `Render(DrawingContext)` + `AffectsRender<T>(…)`；没有 `OnRender`

实测 `Avalonia.Visual` 上没有 `OnRender`，`Render` 是 `public virtual`。小地图写 `public override void Render(DrawingContext context)`（`WorkflowMinimapOverlay.cs` 的 `Render`），用 `context.PushClip` / `FillRectangle` / `DrawRectangle` 画；重绘靠静态构造里的 `AffectsRender<WorkflowMinimapOverlay>(…)` 列出相关属性，属性一变自动 `InvalidateVisual`。只有名单外的派生值才需要手动 `InvalidateVisual`。小地图的 `MarkDirty` 可能在非 UI 线程被调用（节点的 `PropertyChanged` 来自 TickManager 线程），先 `Dispatcher.UIThread.CheckAccess()`；UI 线程之外走 `Post(InvalidateVisual)`。

### 6. 布局 pass 走渲染循环，不在 dispatcher 优先队列上 —— 两个后果

IL 实测（11.1.0）：`LayoutManager.QueueLayoutPass()` → `MediaContext.BeginInvokeOnRender` → `ScheduleRender` → `Dispatcher.InvokeAsync(…, DispatcherPriority.Render)`；`Layoutable.UpdateLayout()` 只调 `ILayoutManager.ExecuteLayoutPass()`，`ILayoutManager` 没有「只重排这个控件」的重载。

- **一次 `UpdateLayout()` 就够**：`ApplyLayout(host, state); sv.UpdateLayout();`（`WorkflowSurfaceBehavior.cs` 的 `OnZoomPointerWheelChanged`、`OnCanvasPanMoved` 等），等价于 WPF 的三句连调（`state.Canvas.UpdateLayout(); sv.UpdateLayout(); host.UpdateLayout();`）。
- **`LayoutUpdated` 里的同步写回与 `Dispatcher.Post(…, Render)` 的延迟写回处在同一优先级带**，延后到 Render 的那条不保证赶在本帧渲染之前；插槽布局必须保留同步路（§三·4）。

### 7. `Layoutable.LayoutUpdated` 是整棵树、arrange 之后的事件

IL 实测：`Layoutable.OnAttachedToVisualTreeCore` 订阅 `ILayoutManager.LayoutUpdated`，由每个元素转发成自己的 `LayoutUpdated`；`ExecuteLayoutPass` 在 `InnerLayoutPass`（measure + arrange）跑完之后才触发。与 WPF 同族，不是 WinUI 那种逐元素语义；WinUI 因此要另挂坐标宿主，见 [winui.md](winui.md) §二·L3。Avalonia 的 `WorkflowSlotLayoutBehavior.OnLayoutUpdated` 现阶段注释已不引用 WinUI；同步写回的理由是 WPF 那条（整棵树一次），不要按 WinUI 的逐元素语义改造它。

### 8. 命名控件解析与版本兼容

宿主侧用 `control.FindControl<T>(name)`（`FindNamed<T>`）。小地图不在宿主名字域里，需要反查自己的 `ScrollViewer`：沿 `GetVisualParent()` 上溯到根再按名字找（`WorkflowMinimapOverlay.cs` 的 `OnOverlayAttachedToVisualTree` → `ResolveScrollViewer`）。该处注释约束：Avalonia 12 移除了 `GetVisualRoot()`、`e.Root` 返回类型也变了（11 是 `IRenderRoot`，12 是 `Visual`）；改用两版签名一致的 `GetVisualParent()`；不要用任一版本独有的 API 简化它。

### 9. 每宿主状态寄存在附着属性上

`SurfaceState`（`WorkflowSurfaceBehavior.cs` 的 `StateProperty`）、`LayoutState`（`WorkflowSlotLayoutBehavior.cs` 的 `StateProperty`）、`DragState`（`WorkflowNodeDragBehavior.cs` 的 `StateProperty`）都是私有附着属性：行为类无实例，状态必须挂在被附着的控件上；WPF 同形。`ConditionalWeakTable`（`ViewPool.cs` 的 `Systems`）给不需要在 XAML 里读的管理器用，不是给行为状态用的。表面部件经 `SurfacePartRegistry` 登记、换件经 `SurfacePartBinding<T>`，见 [../pipelines.md](../pipelines.md)。

### 10. 四个自带手势的否决：按下在隧道相路由一次，句柄存在表面状态里

`Attach` 挂隧道处理器 `OnPressRoute`（`WorkflowSurfaceBehavior.cs` 的 `Attach` / `OnPressRoute`），按下无论落在哪都只在这里路由一次，句柄存进 `SurfaceState.PressHandle`。节点拖动（`WorkflowNodeDragBehavior.cs` 的 `OnPointerPressed`）与插槽连接（`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed`）用 `WorkflowSurfaceBehavior.GetPressHandle` 读它；平移（`OnPointerPressed`）与 Ctrl+滚轮（`OnZoomPointerWheelChanged`）读同一份 —— 订阅者置 `PreventDefault`，四个手势都不起。冒泡相的 `OnPointerPressed` 不自己路由，只读 `PressHandle`；在那里再路由一次会让订阅者收到两笔并重写指针目标。

### 11. 松开时按下位可能已清空 —— 按钮映射要兜底左键

`AvaloniaInputMapper.cs` 的 `Released` 用 `ToReleasedButton`：`ToButton` 读 `PointerPointProperties.Is*ButtonPressed`，松开那一刻可能全为 false；`ToReleasedButton` 在 `ToButton` 返回 `None` 时按 `MouseButton.Left` 收尾，与 WinUI `WinUiInputMapper.ToReleasedButton` 同形。直接用 `ToButton` 会让 `PointerReleasedEventArgs.Button` 为 `None`，判左键松手的逻辑不触发。

---

## 三、与其它家的刻意背离

### 1. 平移接受左键或中键 —— 与 WinUI 同款，与 WPF / Jalium 相反

`WorkflowSurfaceBehavior.cs` 的 `ShouldStartPan`：`properties.IsLeftButtonPressed || properties.IsMiddleButtonPressed`，`IsPanStillActive` 拖动中任一键按住都算。WPF 的 `OnPointerPressed` 只认左键。副作用：中键平移到一半、左键随便点一下，`IsPanStillActive` 仍为真，平移不中断。

### 2. 按下在隧道相路由一次、起手势在冒泡相读句柄；释放不判空白也不判 `IsVisible`

- 按下路由在隧道相（`control.AddHandler(InputElement.PointerPressedEvent, OnPressRoute, RoutingStrategies.Tunnel)`，`Attach`），起平移的是冒泡相 `state.PointerPressSource.PointerPressed += OnPointerPressed`；它先读 `state.PressHandle?.PreventDefault`。
- 释放 `OnPointerReleased` 先收尾平移，然后**无条件**执行 `viewModel.VirtualLink.Sender.State &= ~SlotState.PreviewSender;` 与 `viewModel.ResetVirtualLinkCommand.Execute(null)`；WPF 同位置多两道门（`!viewModel.VirtualLink.IsVisible` 直接返回、且必须 `IsSurfaceBlankInteraction` 为真）。

### 3. 插槽连接：按下后主动释放指针捕获，且两个处理器都不置 `Handled`

`WorkflowSlotConnectionBehavior.cs` 的 `OnPointerPressed` / `OnPointerReleased`：按下 `slot.SendConnectionCommand.Execute(null); e.Pointer.Capture(null);`，松开 `slot.ReceiveConnectionCommand.Execute(null);`；与 WPF 的 `PreviewMouseLeftButtonDown/Up` + 两个处理器都 `e.Handled = true`、不碰捕获相反。Avalonia 的指针捕获会把后续事件钉在按下的插槽上，不放开就永远到不了接收方插槽；不能在按下时置 `Handled`，事件要继续冒泡（配合 §三·2 的空白判定），「点空白取消连线」才不断。

### 4. 插槽布局的三条写回路径都汇进 Core 批次

`WorkflowSlotLayoutBehavior` 只保留平台信号与坐标换算，合并、指纹、写回在 Core `SlotLayoutPipelineCore`：

1. **同步**：`LayoutUpdated` → `RequestMeasure(SlotLayoutTrigger.Layout)` → 指纹比较 + `Flush()`（`OnLayoutUpdated`）。
2. **同步**：`Visual.BoundsProperty` 变化 → 同样走 `Layout` 触发（`OnControlPropertyChanged`），由指纹里的实测尺寸变化放行。
3. **异步**：DataContext / 配置属性 / 模型属性（`WatchedPropertyNames`）→ `Attachment` / `Configuration` / `Model` 触发，强制 + `Schedule`（`OnDataContextChanged` / `OnConfigurationChanged` / `OnNodePropertyChanged`）。

`AvaloniaSlotMeasurementHost.Post` 是 `Dispatcher.UIThread.Post(…, DispatcherPriority.Render)`（见 [../scheduling.md](../scheduling.md)）。三条并存是平台决定的：布局 pass 在渲染循环上、与 `Render` 同带（§二·6），「延后到 Render」赶不上本帧，必须留同步路；`Bounds` 与 ViewModel 属性变化又不总有布局 pass。这家没有 WinUI 那种坐标宿主额外订阅（§二·7）；用 `BoundsProperty` 类处理器代替 `SizeChanged`：Avalonia 的 `Visual.Bounds` 是 `Rect` 且是 `AvaloniaProperty`。

`AvaloniaSlotPartLocator.CountSlots` 数**已实例化的枚举容器**（`ContainerFromIndex` 非空），与 `FindEnumeratedSlots` 同口径；数 `ItemCount` 会让「容器还没生成」那一趟得到完整指纹，槽位锚点停在 `NaN`、整条线不画，拖一下端点节点才恢复。`SlotLayoutPipelineCore.BuildWatchedPropertyNames` 除 `Anchor` / `Size` 外，收下 `SlotNames` / `SlotEnumeratorNames` 的每个控制名、每个去 `PART_` 前缀的名字，并无条件加三个字面量 `"InputSlot"` / `"OutputSlot"` / `"OutputSlots"`；XAML 控件名与 ViewModel 属性名是两个命名空间，适配器对齐它们。

### 5. 模板查找的第三级是 `Application.Current.DataTemplates`

`ViewFactory.FindTemplate` 顺序：`_templates`（按 ViewModel 类型缓存）→ `TemplateSelector.Match` → 面板 `DataTemplates` → 沿 `Parent` 链逐个控件的 `DataTemplates` → `Application.Current.DataTemplates`；WPF 的第三级是扫 `Application.Current.Resources` 找按 `DataType` 匹配的 `DataTemplate`。Avalonia 有有序的 `Application.DataTemplates` 集合，WPF 只有资源查找。

### 6. 池的 batching、`ViewPool` 与层

默认 `AdaptiveViewPoolPolicy`（初始 64/8ms，收敛到 8/12/16ms），固定 `ViewPoolPolicy` 是 1024/16ms 的对照（六家默认都用自适应，调度档位差异见 [../view-hosting.md](../view-hosting.md)）。`ViewPool` 在 `DetachedFromVisualTree` 时 `Dispose` system 并摘处理器；管理器放 `ConditionalWeakTable`（`ViewPool.cs` 的 `Systems`）。

- `ViewPool`（附着属性 `ItemsSource` / `TemplateSelector`）只负责重建/销毁 `ViewSourcePipeline`；后者在 `WorkflowSystem/ViewHosting/` 组合 Core 泛型与各层。
- `ViewContainer` 用 `HashSet<Control>`（引用比较）去重挂载；`Activate` 设 `DataContext` + 可见，`Deactivate` 置空 + 隐藏，`Detach` 不摘树，`SetZOrder` 空实现，`Destroy` 摘树并移出集合。`ViewArranger` / `ViewMeasureHost` no-op；`ViewScheduler` 用 `DispatcherPriority.Background` + `Dispatcher.UIThread.Post`；`ViewDiagnostics` 写 `Debug.WriteLine`；`ViewLayerPolicy.GetZOrder` 恒 0；`ViewLinkLayer.IsActive=false`。
- 引擎处理 `Replace`；模板缺失时 `ViewFactory.CreateView` 返回 `null`，按 ViewModel 类型缓存到 system 销毁；**换模板必须重建 system** —— `ViewPool` 的两个附着属性任一变化都会 `Cleanup` + 重建。
- Trimmed 与全量 demo 都用 `behaviors:ViewPool.*`；全量 demo 没有 `TemplateSelector`，走面板 `DataTemplates`。这些类都是 `public sealed`、类名不带平台前缀（`ViewFactory` / `ViewContainer` / `ViewSourcePipeline` …），与 Core `ViewSourcePipelineCore` 形成「Core 泛型 → 适配器短名」。

---

## 三点五、画布滚动与表面级按键

- **原生行为**：未改动构建的基线实测普通滚轮一格竖滚 **50**（X 不动），**Shift+滚轮原生把 X 走 0→50→100、Y 不动**；浏览器同理，WPF/Jalium/WinUI/MAUI/WinForms 都忽略 Shift。接管后「Shift+滚轮走默认竖滚」是把原生行为换掉的有意选择（见 [../architecture.md](../architecture.md) §3.6）。
- **步长**：一格归一成 `Delta ±1`，滚 **50 px**（与原生基线逐字相同）；`SurfaceScroller` 是「乘 50」，与 WPF 的「除 120 再乘 `WheelScrollLines × 16`」不同形。
- **滚轮**：`OnPointerWheel`（宿主隧道相）在非内层分支路由后置 `e.Handled = true`；内层分支见 §三点六。
- **键**：不筛键（没有 `Delete` 门与 `HoveredLink is null` 门），target 是 `input.PointerTarget`。
- **无自动重复标记**：Avalonia 键事件参数没有 `IsRepeat`，两个处理器都传 `false`；要「重复键」得自己合成。
- **`ToKey` 补八个修饰键**：实测 `LWin=70 / RWin=71 / LeftShift=116 … RightAlt=121`，三段算术区间 A–Z `44–69`、D0–D9 `34–43`、F1–F12 `90–101`，修饰键都在区间外。

### 三点六、内层闸门 + 默认滚复用平移路径

| 情形 | 谁滚的 |
|---|---|
| 内层有余量（1–5 格） | 平台原生链（内层 `0→50→…→248`，画布视口恒 `0,0`） |
| 内层到边（第 6 格） | 本适配器（`ScrollBy`，平台链未参与） |
| 空白处 | 本适配器 |

判据 `InnerScrollViewerHasRoom(e.Source as Visual, state, e.Delta.X, e.Delta.Y)`：`GetSelfAndVisualAncestors()` 找最近的 `ScrollViewer`/`ScrollContentPresenter`，`Offset` 对 `ScrollMax(Extent, Viewport)` 判方向余量；画布自己那台由 `IsCanvasOwnScrollContainer` 排除。**按换轴前的原始 `e.Delta` 判**（Shift 换轴发生在 presenter 里）。这家有原生滚动链（`IsScrollChainingEnabled` 默认 true），内层有余量时是「别插手」而非「抢」。到边后 `maxV 506.67 → 656.67`，画布 `3600×1000 → 1150 → 1322`，中部步长仍 50。

### 三点七、横轴符号与操作系统相反，适配器必须吸收

`PointerWheelEventArgs.DeltaX` 的契约是「正 = 向右滚」，Avalonia 交付的是反的：直接订平台原始事件（绕过适配器与 Core 路由）实测 `hwheel +120`（OS 向右）给 `Delta.X = −1`、`−120` 给 `+1`；原样喂 `ScrollBy` 时画面向左走；同一条 `hwheel:+120` 打 WinForms 则正确向右。⇒ 反号是平台自己的。

修法：在构造 `Wf.PointerWheelEventArgs` 的两处（`OnZoomPointerWheelChanged`、`OnPointerWheel`）把横轴取反，纵轴不动。`InnerScrollViewerHasRoom(...)` 那处不能取反 —— 它判平台内层自己的余量，必须用平台原样符号。回归：普通竖滚、Shift+竖滚、Ctrl+缩放 HUD 逐字相同。

### 三点八、单轴写入不是可区分的 A/B（对七家成立）

验收判据原写「先把另一轴弄非零再滚，看那轴动不动」这条验不出东西：竖滚时横轴落在 `[0, maxH]` 内，旧式 `ClampValue(X + 0, 0, maxH)` 数值上也等于 X。要区分必须把那一轴先弄出范围。⇒ 七家探针「都没观测到双轴写副作用」是那一轴本来就在范围内；「两轴齐写」实践可证无害（`ScrollViewer` 会夹住越界值），修它纯粹是契约一致性（`IWorkflowSurfaceScroller` 的 remarks 写着「零增量不动那一轴」）。

- **Shift+滚轮不需要焦点、不需要先点击**：适配器构造 `PointerWheelEventArgs` 时已带上 `Modifiers(e.KeyModifiers)`（`WorkflowSurfaceBehavior.cs` 的 `OnPointerWheel`），七个 Trimmed demo 都读 `e.Modifiers`，没有 `_shiftHeld`。未点击画布实测七家（只 `moveto` + `keydown:Shift`）：普通一格只动纵轴、Shift+一格只动横轴 —— WPF 48/48、Avalonia 50/50、WinForms 48/48、WinUI 74/74、Jalium 48/48、MAUI 62/62、Blazor 120/120。

---

## 四、改这里最容易踩的坑

1. **`Tunnel` 注册有三处**：缩放滚轮（`WorkflowSurfaceBehavior.cs` 的 `HookZoom` → `OnZoomPointerWheelChanged`）、普通滚轮（`Attach` 里的 `OnPointerWheel`）、按下路由（`Attach` 里的 `OnPressRoute`）。反射删识别器独立于这三处。
2. **`IsSurfaceBlankInteraction` 会把 `ScrollViewer` 内部的一切算成空白**（`WorkflowSurfaceBehavior.cs` 的祖先判定包含 `state.ScrollViewer`）；WPF 同方法在此之后显式排除 `ScrollBar`（`Src/Adapters/VeloxDev.WPF/WorkflowSystem/AttachedBehaviors/WorkflowSurfaceBehavior.cs` 的 `IsSurfaceBlankInteraction`），Avalonia 没有这段。
3. **拖拽手柄必须有不透明背景**：`Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/NodeView.axaml` 的拖拽 Grid 带 `Background="Transparent"`；`SlotView.axaml` 用 `Background="#01000000"`（近透明，仍参与命中测试）。空背景的 `Grid`/`Panel` 在 Avalonia 里不做命中测试。
4. **`IsScrollInertiaEnabled="False"`**（demo 的 `PART_ScrollViewer`，`Examples/Workflow/Avalonia Trimmed/Demo/Demo/Views/Workflow/TreeView.axaml`）：这家自建平移逻辑，滚动惯性会与它抢同一组指针事件。
5. **`ViewFactory._templates` 按 ViewModel 类型永久缓存模板**（`ViewFactory.FindTemplate`）：后来才加的模板不会重新解析，同类型换模板也不生效；换模板必须重建 `ViewPool` 的 system。
6. **`ScrollChanged` 驱动刷新**：`OnScrollChanged` → `Refresh(host)` → `UpdateVisibleRegion`（每次写 `Layout.ViewportOffset`）；`Refresh` 里另有 `CaptureViewportRestore`（在 `UpdateVisibleRegion` **之前**取 `Layout.ViewportOffset`）+ `QueueViewportRestore`（末尾 `Dispatcher.UIThread.Post(…, DispatcherPriority.Loaded)`，滚到 `ViewportRestoreScroll` 并按 `ClampValue` 夹到 `GetHorizontalScrollMaximum`）。宿主不自己滚、不自己写 `ViewportOffset` 恢复；见 [../extension.md](../extension.md) §3.9-10。
7. **`ApplyLayout` 复用同一个 `TransformGroup` + `TranslateTransform`**（`WorkflowSurfaceBehavior.cs` 的 `ApplyLayout`，只在画布换件时重设 `Canvas.RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Relative)`）：属性变化会冒到组上，视图照样重绘；`RenderTransformOrigin` 必须保持 `(0,0)`；偏离会改变 `ActualOffset` 语义。
8. **`TranslatePoint` 在这家返回 `Point?`**（未挂同一视觉树根时为 null）。`AvaloniaSlotPart.MeasureCenter` 返回 null 时，Core `SlotLayoutPipelineCore.MeasurePart` 退回 `MeasureCenter(null)` + `SlotAnchorFromNode`；有坐标宿主时 `AvaloniaSlotPartLocator.CoordinateSpace` 报 `ScrollSpace`，Core 调 `SlotAnchorFromVisualCenter` 减去 `ActualOffset`。两种坐标系不同源，不能合并。
9. **`AvaloniaSlotPart.IsMeasured` 在 `Bounds` 未测量时判未测量**（`Bounds.Width <= 0 || Bounds.Height <= 0`），流水线因此不写锚点 —— 这是这家版的「NaN 锚点 = 未测量」门；不要改成用 0 兜底。
10. **建视图传 VM，不是 `null`**：`template?.Build(item)`（`Src/Adapters/VeloxDev.Avalonia/WorkflowSystem/ViewHosting/ViewFactory.cs` 的 `CreateView`）。Avalonia 的 `IDataTemplate` 既选又建：`Match` 挑到选择器时，`Build` 才挑内层模板；传 `null` 会让自定义的 `workflow-template-selector` 抛 `InvalidOperationException`，视图一个都不建、画布空白且不报错。其他四家（WPF/WinUI/MAUI/…）的 `DataTemplateSelector` 只负责选，建由适配器 `LoadContent()`/`CreateContent()` 做。
11. **Android 头那行 `AndroidEnableProfiledAot` 会把整个解决方案的 Debug 构建挡在门外**：`Examples/Workflow/Avalonia Trimmed/Demo/Demo.Android/Demo.Android.csproj` 的 `AndroidEnableProfiledAot` 无条件为 `true` 时，Android SDK 在求值阶段就打开 AOT（`Microsoft.Android.Sdk.Aot.targets` 里以 `'$(AotAssemblies)' == 'true'` 为条件的 `ImportGroup`），去解析 `Microsoft.NET.Runtime.MonoAOTCompiler.Task` 与 `Microsoft.NETCore.App.Runtime.AOT.Cross.android-*`；工作负载不全的机器上 `dotnet build VeloxDev.slnx` 连 MSBuild 求值都过不去。带 `Condition="'$(Configuration)' == 'Release'"` —— Debug 不需要 AOT。另注：`dotnet build VeloxDev.slnx -t:Rebuild` 在解决方案上不安全（每个项目各自 Clean+Build，引用项目的 clean 与依赖方的 build 抢文件，实测 `CS0006`、`MSB3030`、WinUI `XamlCompiler.exe` 退出、NuGet 打包找不到 xml）；CLI 等价写法是 `dotnet clean` + `dotnet build`。

---

## 五、非 Trimmed demo 的连线交互

两个自绘连线视图各有一份，**都要改**：`WorkflowView.axaml` 按 `LinkViewModel.UsePolyline`（默认 `true`，`Examples/Workflow/Common/Lib/ViewModels/Workflow/LinkViewModel.cs` 的 `UsePolyline`）在两者间切换；默认显示 `PolylineCurveView`（带流动光带），`BezierCurveView` 是关掉光带的对照。

两者都不碰指针命中、不自己转发指针事件：命中几何由 Core `LinkHitTestEx` / `LinkCurve` 判，事件由 `WorkflowInput.For(tree)` 路由。视图只做两件事 —— 画，以及把画出来的曲线发布给命中契约：`LinkCurve.BuildLinkCubic(DataContext as ILinkComponent, StartLeft, StartTop, EndLeft, EndTop, PullMinimum)` → `link.PublishCurve(_curve, this)`（`PolylineCurveView.axaml.cs`、`BezierCurveView.axaml.cs` 的 `RefreshGeometry`，`PullMinimum = 40`）。`BezierCurveView` 绘制另用 `Controls()` 拉控制点，那份也来自 `LinkCurve.LinkCurvePoints`；控制点沿每个口自己那条边的外法线拉（见 [../architecture.md](../architecture.md) §3.4）。

| 事 | 归谁 | 锚点 |
|---|---|---|
| 命中 | Core `HitTest`：沿发布曲线逐段判点到线段距离，`DefaultHitRadius = 6d`；`HitTestVisibleLinks` 从 `VisibleItems` 末尾往前、跳过 `VirtualLink`、被节点卡盖住的不算 | `Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Interaction/LinkHitTestEx.cs` 的 `DefaultHitRadius` / `HitTest`、`LinkCurve` 的 `HitTest` |
| 右键菜单 | 适配器订树 helper 的 `Input.PointerPressed`，只有右键落在连线上才弹（判 `e.Button == Right` 与 `e.Target is ILinkComponent`），按宿主根元素 `LinkMenuKey` 取菜单、定位弹出；菜单那条线离树时由 `LinkRemoved` 报给适配器，只收自己那份弹窗 | `WorkflowSurfaceBehavior.cs` 的 `WireLinkMenu` / `ShowLinkMenu`；模板与两个 demo 的 code-behind 无这段 |
| 悬停高亮 / 取焦点 | 高亮由 demo：连线视图订自己 helper 的 `Input.PointerEntered/Exited` 写 `IsHighlighted`；适配器 `FocusHoveredLink` 把键盘焦点交给画线控件，不可聚焦才退回宿主（宿主 `Focusable = true` 在 `Attach`） | `PolylineCurveView.axaml.cs` 的 `OnPointerEntered` / `OnPointerExited`；`WorkflowSurfaceBehavior.cs` 的 `FocusHoveredLink` |
| 删除 | demo code-behind 订树 helper 的 `Input.KeyDown`，`Delete` 落在悬停线上执行 `link.DeleteCommand`；菜单项绑同一个命令 | `WorkflowView.axaml.cs` 订 `Input.KeyDown` 的处理器；`WorkflowView.axaml` 的 `MenuItem` |

- **命中面是画出来的描边，不是整块画布框**（实测 2026-09-26，SendInput 从窗口外跳到离线约 19px 空画布：线体保持静息青色、`PointerEntered` 不触发；压到线上才高亮）。`HitTest` 要求 `link.IsVisible` 且有已发布曲线，点落在半径带内才命中；视图 `PublishCurve()` 在 `!IsVisible` 时直接返回、不发布，池化换绑时旧链接由 `old.PublishCurve(null)` 撤掉。半径 6 与框架带宽同量级（最外辉光本体 + 9px，半宽 ≈ 5.5px）。
- **菜单项绑命令是刻意的**：菜单是 XAML 声明资源 `WorkflowTreeMenu`（`WorkflowView.axaml` 的 `<ContextMenu x:Key="WorkflowTreeMenu">`，模板同键），宿主根元素用 `behaviors:WorkflowSurfaceBehavior.LinkMenuKey="WorkflowTreeMenu"` 指出它（键而非实例：`{StaticResource}` 会在定义它的资源字典之前解析）；适配器弹出前把菜单 `DataContext` 设成连线，条目写 `Command="{ReflectionBinding DeleteCommand}"`。必须用 `{ReflectionBinding}` 而非 `{Binding}`：`AvaloniaUseCompiledBindingsByDefault=true`（`Examples/Workflow/Avalonia/Demo/Demo.csproj`），资源里的 `ContextMenu` 没有 `x:DataType` 作用域。
- **弹菜单不会把高亮弄掉**：popup 拿走指针时 `OnPointerExited` 只在指针离开宿主边界后发 `PointerExitedEventArgs`（`e.GetPosition(host)` 仍在 `Bounds` 内则忽略，子元素之间移动不误发）；但菜单开着时 `WorkflowInput.IsSuspended` 为真，`ApplyDefault` 直接返回、不改指针目标（`Src/Core/VeloxDev.Core/WorkflowSystem/GUI/Events/WorkflowInput.cs` 的 `ApplyDefault`）。`IsSuspended` 由适配器把菜单 `Opened`/`Closed` 报回输入路由收放（`WorkflowSurfaceBehavior.cs` 的 `WireLinkMenu`）。菜单不能比线活得久由树 `LinkRemoved` 提供：线离树时适配器只 `state.LinkMenu?.Close()`，`Closed` 照常报回释放挂起。在视图 `OnPointerExited` 里按「菜单是否打开」跳过取消会把高亮永久留在画布上。

实测（完整版 demo，SendInput + 闭环伺服）：指针落在线体上（48×48 邻域体色像素 ≈25–160 → 同点暖色 ≈340 高亮）→ 右键 → 原生 `ContextMenu` 弹出且只有英文 `Delete` → 左键点它 → 线消失（两端端口由白/绿变灰）。

**悬停取焦点的连带代价 = `ScrollViewer.BringIntoViewOnFocusChange`（默认 `true`）**：连线视图是整块画布大小，焦点一落到它身上画布就跳一段（触发点是 `FocusHoveredLink` 里的 `target.Focus()`）。拦法是在发源地吃掉请求：两个连线视图构造函数各写一次 `AddHandler(RequestBringIntoViewEvent, (_, e) => e.Handled = true);`（`PolylineCurveView.axaml.cs`、`BezierCurveView.axaml.cs`），作用域收在连线视图上，节点卡里输入框被聚焦时照样滚进视口。不要改成 `protected override void OnRequestBringIntoView(...)`（不是可继承虚方法，CS0115）。实测：先把画布滚到 `视口(画布) 210, 42`，悬停一条线后同点由体色变暖色、`VK_DELETE` 删掉（浮层「连线 N/M」12 → 11），`视口(画布)` 前后都是 `210, 42`。

**测量陷阱**：(a) 一份没关掉的菜单会吞掉之后的全部悬停（`IsSuspended` 挂着，适配器照发 Enter/Move、`ApplyDefault` 一律早退），测量前先 `Esc` 并断言菜单确实关了；(b) Avalonia 的 UIA 树里看不到 `ContextMenu` 菜单项（`Delete` 找不到），菜单是否弹出只能靠像素/肉眼判。
