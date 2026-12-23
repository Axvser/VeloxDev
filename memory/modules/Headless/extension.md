# Headless — 扩展

> 加一家可直接无头测试的平台，或给已有平台补一条契约时读这一份。架构见 [architecture.md](architecture.md)。

---

## 一、加一家平台套件

1. 新建 `Src/Test/Headless/VeloxDev.<GUI>.Headless.Tests/`：
   - 引用 `VeloxDev.AdapterTestKit`、`Src/Adapters/VeloxDev.<GUI>/` 与 `Src/Core/VeloxDev.Core/VeloxDev.Core.csproj`；
   - MSTest 4 + `IsPackable=false` + `[assembly: DoNotParallelize]`（`AssemblyInfo.cs`）；
   - TFM 跟着适配器走（WPF/WinForms/Jalium 是 `net10.0-windows` 并带 `UseWPF`/`UseWindowsForms`；Avalonia/Razor 是 `net10.0`）。
2. 加进 `VeloxDev.slnx` 的 `/Test/Headless/` 与 `Src/Test/Headless/run-headless-tests.ps1` 的 `$projects`；要计行覆盖再加进 `check-coverage.ps1` 的 `$projects` 与对应 `*Floor` 参数。
3. 复制一份最近的 `Infrastructure/<GUI>HeadlessSurface.cs`，改平台相关的四件事：
   - **命名解析**：WPF `NameScope.RegisterName`；Avalonia `NameScope.Register` + `Complete`；Jalium `Host.RegisterName`；WinForms 用视觉 `VisualElement.Name`（`FindVisualNamed`，无 namescope）；Razor 用 DOM/markup。
   - **滚动容器**：WPF/Avalonia `ScrollViewer`；WinForms `VisualScrollViewer`（经 `WorkflowInput.For(tree).Scroller?.ScrollBy`）；Razor DOM/JS；Jalium `ScrollViewer.ScrollTo*`（下一次 Measure/Arrange 才生效）。
   - **泵**：WPF `DispatcherFrame` + `PushFrame`；Avalonia `Dispatcher.UIThread.RunJobs()`；WinForms `Application.DoEvents()`；Razor `WaitForAssertion`；Jalium `Dispatcher.PushFrame`。
   - **模板选择器**：WPF `DataTemplateSelector`（模板 `Seal()`）；Avalonia `IDataTemplate`；WinForms `VisualTemplateSelector`；Razor `ItemTemplate`；Jalium `DataTemplate`（不传 `typeof(object)`）。
4. 复制 `SurfaceContractTests`，按名字钉住七个角色与附着点；行为测试与现有套件同名、同断言、同错误信息口径。

## 二、给已有平台补一条契约

先判断它属于哪一层：

- **平台无关的数学/状态**（滚动夹取、视口换算、连接校验）→ Core 测试（`Src/Test/Unit/Core/VeloxDev.Core.Test/`），不进这里；
- **适配器把平台事件/布局翻译成模型状态** → 属于这里；
- **真实窗口里的输入序列/视觉表现** → 属于 `AUTO TEST`（`Src/Test/AutoTest/Suites/Checks`）。

写测试时：

- 断言模型侧可观察量（`Tree.Helper.Viewport`、`Layout.ViewportOffset`、`VisibleItems`、`Canvas.Children.Count`），不断言私有 `SurfaceState`/`state` 字段；
- 需要触发姿势时优先用平台真实输入 API（Avalonia `MouseWheel`/`MouseMove`/`MouseDown`；WinForms `VisualHost.ProcessPointer*`）；平台改不了全局修饰键时才退回直调命令（WPF 的 Ctrl+滚轮就是这种情况）；
- 布局/排队之后泵一次；没有泵就断言，失败信息会指向「表面没写」，其实是「工作还没跑」。

## 二·五、平台差异速查

| 平台 | 入口 | 必须记住的一条 |
| --- | --- | --- |
| WPF | `[STATestClass]` + `DispatcherFrame` | 模板未 `Seal()` 时 `LoadContent` 抛 |
| Avalonia | `HeadlessUnitTestSession` + `TestApp` | 必须加载 `FluentTheme`，未加载时 `ScrollViewer.Viewport` 恒 0 |
| WinForms | `[STATestClass]` + `CreateControl()` + `RenderTo` | 禁用走 `DetachCore`：清 scroller 并持久化世界视口 |
| Razor | `BunitContext` + `Render<T>` | `IsEnabled=false` 才不 import JS；`ChildContent` 是 `RenderFragment<SurfaceCanvas>` |
| Jalium | `NameScope` + 反射 `SetLoadedState(true)` | `ScrollTo*` 要下一次 `Measure/Arrange` 才生效；`DataTemplate()` 不传 `object` |

## 三、不要做

- **不要把 GUI 类型放进 `VeloxDev.AdapterTestKit`。** 它只依赖 Core、五家共享；引入任一家 GUI 类型后其余套件装不进来。平台差异留在各自 `Infrastructure/`。
- **不要把 WinUI/MAUI 硬塞进无头测试进程。** 两者没有无头宿主；引入 SDK 会把可跨平台的快套件变成需要交互桌面的套件。
- **不要在测试里用 `TreeDefaultViewModel` 的默认 helper。** 默认虚拟化是关的，表面一写 `Viewport` 就抛（`WorkflowSpatialEx.VirtualizeCore`）；用 `tree.SetHelper(new TreeHelper(200d))`。
- **不要把行覆盖地板往下调。** `check-coverage.ps1` 的地板只许随新增测试上调；字面 100% 行覆盖不是验收线（多 TFM `#if`、窗口路径、GPU、JS 不在一次运行的统计里）。契约 100% 由各套件 `SurfaceContractTests` 执行。
- **不要在测试项目里用 `#if` 假装无头。** 需要后端-only 时维护过滤器/单独的解决方案。
