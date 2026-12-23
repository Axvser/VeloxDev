# Headless — 架构

> 代码：`Src/Test/Headless/`。共享夹具 `VeloxDev.AdapterTestKit`（`netstandard2.0`，只引用 Core）加五套无头测试：WPF、Avalonia、WinForms、Razor、Jalium；TFM 跟适配器（WPF/WinForms/Jalium 为 `net10.0-windows`，Avalonia/Razor 为 `net10.0`）。五个套件均在 `VeloxDev.slnx` 的 `/Test/Headless/` 下。
> `run-headless-tests.ps1` 按路径跑套件是快循环；`check-coverage.ps1` 跑行覆盖地板；根 `dotnet test` 也会跑套件（含 WPF/WinForms，需要 Windows）。`Unit/`、`Benchmarks/`、`AutoTest/`、`Harness/` 的归属见 `Src/Test/README.md`。
> 与 `AUTO TEST` 的分工：`AUTO TEST` 用真实窗口验七家 demo 的端到端行为；本目录在普通测试进程里验适配器在没有窗口系统时仍遵守的表面契约。

---

## 一、共享夹具：`TestGraph`

`VeloxDev.AdapterTestKit/TestGraph.cs` 建确定性图：两个近节点、一个 6000,4000 的远节点、一条左→右连线；`CreateLoad(nodeCount, linkCount)` 建均匀网格供负载预算用。

- **建图走 Helper，不走命令。** 命令 `Execute` 是 `_ = ExecuteAsync(parameter)`（`Src/Core/VeloxDev.Core/MVVM/CommandPipeline{TParam,TResult}.cs` 的 `Execute(object?)`），返回时工作未必做完；Helper 的 `CreateNode` / `CreateSlot` / `SendConnection` / `ReceiveConnection` 同步。
- **必须换掉 `TreeDefaultViewModel` 的默认 helper。** `TreeHelper()` 默认构造把 `useVirtualization` 设为 `false`；表面写 `Viewport` 是无条件的（`WorkflowSurfaceBehavior.UpdateVisibleRegion`），虚拟化未开时 `WorkflowSpatialEx.VirtualizeCore` 抛 `ArgumentNullException`。夹具先 `tree.SetHelper(new TreeHelper(200d))` 再建节点。
- **200 是栅格边长。** 远节点在 6000,4000，宿主 800×600，默认视口看不到；换格子大小要同步测试坐标。画布 `Layout.OriginSize` 显式设 8000×6000 与远节点对齐。
- **每个套件一份 `SurfaceContractTests`**：按类型/成员名钉住七个角色（`WorkflowSurfaceBehavior`、`WorkflowCanvasTransformBehavior`、`ViewPool`、`WorkflowNodeDragBehavior`、`WorkflowSlotConnectionBehavior`、`WorkflowSlotLayoutBehavior`、`WorkflowMinimapOverlay`）与公共附着点/参数/静态入口。这是「契约 100%」的落点。

---

## 二、WPF：STA + 手工泵

- 表面 `WpfHeadlessSurface` 用代码搭可视树：`Border → TestGridDecorator → ScrollViewer → Canvas`（`PART_ScrollViewer` / `PART_Canvas` / `PART_GridDecorator` / `PART_SurfaceBorder` / 可选 `PART_MinimapOverlay`）。
- 测试类用 `[STATestClass]`（MSTest 4）；WPF 控件要求 STA，整个类跑在一个 STA 线程上。
- **名字自己注册。** `FindName` 是 namescope 查找：`NameScope.SetNameScope(host, scope)` + `scope.RegisterName(...)`；只设 `element.Name` 不够。
- 不调 `Show()`：只 `Measure` / `Arrange` / `UpdateLayout`，不建 `Window`，不需要 `Application.Current`。
- **按优先级排队的工作要泵。** `QueueViewportRestore` 用 `DispatcherPriority.Loaded` 投递，`ViewScheduler` 的批次用 `Background`；`WpfHeadlessSurface.Pump()` 用 `DispatcherFrame` + `PushFrame` 排到 `ApplicationIdle`。
- **`FrameworkElementFactory` 模板必须 `Seal()`**；未密封时 `LoadContent` 抛异常。`AnyTemplateSelector.BuildTemplate` 已封；`FrameworkElementFactory` 已标过时（CS0618 抑制）。
- **Ctrl+滚轮不在 WPF 套件测。** `WorkflowSurfaceBehavior.OnZoomPreviewMouseWheel` 读进程级 `Keyboard.Modifiers`，合成的 `MouseWheelEventArgs` 改不了它；缩放方向与 `[0.1, 10]` 夹取在 Avalonia 无头输入里测。

---

## 三、Avalonia：`HeadlessUnitTestSession`

- `AvaloniaHeadlessSurface` 在无头 `Window` 里搭同一棵树。入口 `HeadlessUnitTestSession.StartNew(typeof(TestApp))`，测试用 `Dispatch(..., CancellationToken.None)` 进 UI 线程；`Dispatch` 每次新建 `Application`（`EnsureApplication`），静态状态按测试重置。
- **必须给主题。** 空 `Application` 没有控件模板，`ScrollViewer.Viewport` 恒 `0×0`，表面拿不到视口。`TestApp.Initialize` 里 `Styles.Add(new FluentTheme())`（套件 csproj 引用 `Avalonia.Themes.Fluent`）。
- **名字同样自己注册。** `NameScope.SetNameScope(host, scope)` + `scope.Register(...)` + `scope.Complete()`；适配器 `FindNamed` 在找不到 namescope 时吞 `InvalidOperationException` 返回 `null`。
- **输入是真的。** `Window.MouseWheel(point, delta, RawInputModifiers.Control)` 走真实路由，`CtrlWheel_ZoomsIn_AndTheScaleStaysClamped` 验方向（Scale 是折叠因子，上滚变小）与 `[0.1, 10]` 夹取；拖拽前先 `MouseMove` 再 `MouseDown`。
- 每次窗口/滚动操作后 `Dispatcher.UIThread.RunJobs()`，让 `ScrollChanged` 与视口恢复的 `Loaded` 队列落地。

---

## 四、其余平台速览

| 平台 | 无头方式 | 关键约束 |
|---|---|---|
| WinForms | `TestWorkflowSurface : VisualHost` + 视觉 `PART_*`，`CreateControl()`，不 `Show()` | 见 §五 |
| Razor/Blazor | `bUnit` 渲染 + `IsEnabled=false` 直驱 `[JSInvokable]` | 见 §六 |
| Jalium | 控件可 `Measure/Arrange`，反射调 `SetLoadedState(true)` 触发 Loaded | 见 §七 |
| WinUI | 无 | 需要 Windows App SDK + XAML 线程/窗口，没有无头模式 |
| MAUI | 无 | 没有一方无窗口宿主 |

---

## 五、WinForms：一个 VisualHost + 视觉部件

- `Infrastructure/WinFormsHeadlessSurface.cs` + `TestWorkflowSurface.cs`：`VisualHost`，`RootContainer`（视觉 `Grid`）内含 `TestWorkflowSurfaceView`（`GridDecorator > ScrollViewer > Canvas`，三个 `Name` 即 `PART_*`）与可选 `WorkflowMinimapOverlay { Name = "PART_Minimap" }`；部件全是视觉元素，没有第二个 HWND。`DpiScaleOverride = 1f` 固定相机数学在逻辑单位。
- `[STATestClass]` + `Size = new System.Drawing.Size(800,600)` + `CreateControl()` + `PerformLayout()`；`RenderSurface()` 走 `RenderTo(graphics, size)`（两遍：先测量新建视图，再断言），`Application.DoEvents()` 泵消息。
- **`Size` 有歧义**：`System.Drawing.Size` 与 `VeloxDev.WorkflowSystem.Size` 同时可见，必须全限定。
- **滚动走 `WorkflowInput.For(tree).Scroller?.ScrollBy(...)`**，不要直接改平移字段；它走适配器注册的滚动路由。
- 禁用（`SetIsEnabled(false)`）走 `DetachCore` 并清滚动口（`ClearScroller`）、持久化世界视口；`Refresh(VisualElement)` 只在宿主仍有 `SurfaceState` 时转发到内部 `Refresh(Control)`。
- `ViewPool` 订阅 `VisibleItems` 的集合变更，按模板物化视图；模板绑定模型几何。

---

## 六、Razor：bUnit 的 C# 半边

- 用 `BunitContext` + `Render<T>`；`TestContext` / `RenderComponent<T>` 已过时（后者是编译错误）。
- `IsEnabled=false` 时 `OnAfterRenderAsync` 不 `import` JS 模块（`_sharedModule.SetUnavailable()`）；测试直接调组件的 `[JSInvokable]`：
  - `WorkflowSurfaceBehavior.OnSurfaceScroll` / `OnWheelZoom`
  - `WorkflowNodeDragBehavior.OnNodeDrag`
  - `WorkflowSlotConnectionBehavior.OnSlotConnectionStart` / `OnSlotConnectionEnd`
- **`WorkflowSurfaceBehavior.ChildContent` 是 `RenderFragment<SurfaceCanvas>`**，`.Add` 的 lambda 必须带 `canvas` 参数。
- 槽连接用 `WorkflowRuntimeIds.Get(graph.RightInput)` 取 id，`TryFind<T>` 解析回实例。
- `.js` 不在 .NET 覆盖率里；这里的覆盖只算 C# 适配层。
- 纯函数 `WorkflowPresentation.ToCss` / `InputSlotsOf` / `OutputSlotsOf` 不需要 bUnit；`WorkflowGridDecorator` 用 `SurfaceViewport` 直接渲染。

---

## 七、Jalium：无显示控件 + 手工加载状态

- 控件可脱离窗口 `Measure/Arrange`，`ScrollViewer` 要显式 `Width/Height`，`TestGridDecorator` 自己 `MeasureOverride/ArrangeOverride` 子控件。
- **只 `RaiseEvent(LoadedEvent)` 不会触发表面 `Loaded`**：`FrameworkElement.SetLoadedState` 在抬路由事件之外还调 CLR `Loaded`。夹具用反射调内部方法 `SetLoadedState(true)`；方法改名会抛 `MissingMethodException`。
- 名字用 `NameScope.SetNameScope(host, new NameScope())` + `Host.RegisterName(...)`，`FindName` 沿父链找。
- `WorkflowSurfaceBehavior.TemplateSelectorKey` 的资源放 `Host.Resources`；`ViewPool` 要同时拿到 `ItemsSource` 与 `TemplateSelector` 才建 manager。
- `DataTemplate()` 不传 `typeof(object)`：Jalium 的 `TemplateKey` 会抛「object is not a valid template data type」；用无参构造 + `SetVisualTree`。
- `ScrollViewer.ScrollTo*` 先把偏移记成 requested，**下一次 Measure/Arrange** 才成为 `HorizontalOffset`/`Viewport`；滚动/恢复后要再排一次版。
- `Dispatcher.PushFrame` 是静态方法；`Size`/`Rect` 会被 `VeloxDev.Jalium.*` 抢先解析，必须 `global::Jalium.UI.Size` 全限定。

---

## 八、今天覆盖的契约

五套套件对同一组不变量说话，失败信息因此直接指出是哪一家：

1. `IsEnabled=false` 时 `Refresh` 不写模型（WPF/Avalonia 的 `Refresh_WhileDisabled_IsANoOp` 断言；WinForms 的禁用路径是清 scroller + 持久化视口）；
2. attach 后命名部件被解析，相机/网格装饰器拿到相同的内容偏移；
3. 滚动同时写 `TreeHelper.Viewport` 与 `Layout.ViewportOffset`；
4. `Layout.ViewportOffset` 在 attach 后恢复到滚动条；
5. 虚拟化的 `VisibleItems` 随视口进出节点；
6. 视图系统为每个可见项建视图（WinForms 走 `ViewPool` + `WorkflowSystem/ViewHosting/`）；
7. detach 后表面停止写模型（WinForms 断言禁用清 scroller 并持久化世界视口）；
8. （仅 Avalonia）Ctrl+滚轮的缩放方向与夹取。

**负载预算**：`Src/Test/Headless/Shared/PerformanceBudget.cs` 与各套件 `AdapterLoadBudgetTests.cs` 用 `TestGraph.CreateLoad(400, 399)` 钉每步分配与机器校准时间预算（机器系数由 100 万次循环标定，夹在 0.5–20）。WPF/Avalonia/Jalium/WinForms 测滚动，Razor 只量 C# 网格装饰器渲染（JS 布局不在 .NET）。

**行覆盖**：`Src/Test/Headless/check-coverage.ps1` 按适配器统计行覆盖并对照参数里的地板；地板只许上调。采样器覆盖在 `Src/Test/AutoTest/Samplers`，脚本额外跑一次按 `(class,line)` 并集合并。字面 100% 行覆盖不是验收线（多 TFM `#if`、窗口、GPU、JS 不在一趟统计里）。

---

## 九、覆盖相关的实测点

- **转换器类名与框架撞名**：WPF 的 `Point/Thickness/CornerRadius/Color/BrushConverter` 与 `System.Windows*` 同名；WinForms 的 `Point/Size/SizeF/Rectangle/Padding/ColorConverter` 与 `System.Drawing*` 同名。测试文件用别名或全限定，避免 CS0104。
- **WinForms 槽布局的坐标宿默认是最近的视觉 `Canvas`**：`WorkflowSlotLayoutBehavior.ResolveCoordinateHost` 经 `PointToSurface`/`PointFromSurface` 写 `Anchor`；期望值按部件实测中心算，不照抄 WPF 的 56/184。
- **WinForms 自绘**：`VisualHost.RenderTo` 触发整树绘制，无需可见窗口；小地图/网格装饰器/InfoOverlay 可直接覆盖绘制分支。
- **WinForms 节点拖拽走视觉指针事件**：`WorkflowNodeDragBehavior` 用 `VisualPointerEventArgs.GetPosition(coordinateHost)`；无头测试经 `VisualHost.ProcessPointer*`（`ProcessPointerDown/Move/Up`、`ProcessPointerHWheel`）驱动。
- **WPF/Avalonia 小地图**：`Measure/Arrange` + `RenderTargetBitmap.Render` 触发 `OnRender`；Jalium 没有对应的托管位图 API（渲染走 GPU）。
- **`Transition<T>` 的 `Property(...)` 重载不需要执行动画**：建带所有属性类型的 POCO 逐个调用即可覆盖适配器的重载层；执行/计时归 Core 测试。
- **`Src/Test/AutoTest/Samplers/CoreSamplerEntries.cs` 的 `StructEntry`** 传 `[start, start, end]`，匹配 `StructAssembler.Create(ISampleable, object? start, object? end)`；`property` 只在 `InsertFrame` 里写回。
