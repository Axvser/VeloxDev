# VeloxDev.Avalonia — 坑

> 与 [architecture.md](architecture.md) / [extension.md](extension.md) 配套。

---

## 一、attached 属性处理函数在 **XAML 装载途中**就会跑

**症状**：demo 启动即崩，`System.InvalidOperationException: Could not find parent name scope.`，栈从 `ControlExtensions.FindControl[T]` 经 `WorkflowSurfaceBehavior.ResolveNamedControls` / `Refresh` 回到 `XamlIlPopulate`（`WorkflowView.axaml`）。

**机制**：Avalonia XAML 加载器把 attached 属性逐条写上，父命名作用域要到装载完成才挂上。`LinkMenuKey` 与 `IsEnabled` 有变更处理函数（`WorkflowSurfaceBehavior` 静态 ctor 的 `AddClassHandler`），触发 `Refresh` → `ResolveNamedControls` → `FindNamed`；此时其他 `*Name` 属性可能已经写上，于是 `FindControl` 被调用而作用域尚未存在。属性顺序不同只是换哪个处理函数先触发。

**修法在解析层**：`WorkflowSurfaceBehavior.FindNamed<T>` 捕获 `InvalidOperationException` 返回 `null`（`<remarks>` 说明「还没有」不是吞异常）。控件挂上可视化树（`OnAttachedToVisualTree`）与 `DataContext` 变化（`OnDataContextChanged`）都会再次 `Refresh`，届时作用域已存在；`ResolveNamedControls` 用 `PartsResolved` 保持未解析完成以便重试。解析层直接 `try/catch`：Avalonia 11 与 12 之间没有共同可探测的 API。

---

## 二、demo 与适配器的 Avalonia 版本不同源

| 位置 | 钉的版本 |
| --- | --- |
| `Src/Adapters/VeloxDev.Avalonia/VeloxDev.Avalonia.csproj` 的 `AvaloniaVersion` | **11.1.0** |
| `Examples/Workflow/Avalonia/Demo/Demo.csproj` 的 `PackageReference Avalonia` | **12.0.1** |
| `Examples/Theme/Avalonia/Demo/Demo.csproj` 的 `PackageReference Avalonia` | **11.3.23** |

NuGet 按最高版本解析，workflow demo 因此是「适配器用 11 编译、跑在 12 上」。升级 Avalonia 时适配器 csproj、各 demo csproj 与被引用的 `adapters/avalonia.md` 实测结论要一起看。§一 的崩溃在 11 上同样存在；这里只说明「适配器支持哪个 Avalonia」在仓库里没有单一答案。

---

## 三、失败的 XAML 编译会让后续「成功」的构建产出没有编译 XAML 的程序集

**症状**：启动即抛 `Avalonia.Markup.Xaml.XamlLoadException: No precompiled XAML found for <App>`（栈顶在 `App.axaml.cs` 的 `Initialize()`）；双击 exe 一闪即退，命令行才看得到 stderr。判据是窗口句柄：`Get-Process Demo | Select MainWindowHandle` 非 0 且 `Responding=True` 才算起来，「运行 N 秒无输出」不是证据。

**机制**：XAML 编译由常驻构建服务进程（`dotnet exec .../avalonia.buildservices/<ver>/tools/...`）或 MSBuild 的 node-reuse 驻留节点持有目标程序集并改写。一次失败的编译把服务留在「载着 `obj/<cfg>/<tfm>/<App>.dll`」的状态；后续增量构建不报错、也不产出编译 XAML（产出的程序集缺 XAML），只有 `-t:Rebuild` 才明说 `AVLN9999: The process cannot access the file '...' because it is being used by another process`。

**处理**：先 `dotnet build-server shutdown`，仍不成再按命令行找持有者并结束（`Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" | ? { $_.CommandLine -like '*avalonia.buildservices*' }`），然后 `-t:Rebuild`。实测（2026-09-22）持有者至少有两种：Avalonia 构建服务与 MSBuild node-reuse 节点；**不可复核**（依赖本机当时进程状态）。推论：改完 XAML 的「构建绿」不足以证明程序集可用，要真启动一次。

---

## 四、kill 掉 Avalonia workflow demo 会留下 WebView2 子进程

- 子进程占着 `bin/.../<App>.exe.WebView2\EBWebView`；下一次启动死在 `COMException 0x800700AA`（资源正在使用中，栈在 `WebView2HwndAdapter.InitializeAsync`）。
- 来源是 `md:MarkdownView`：`AvalonMarkdown` 的 csproj 直接引 `Avalonia.Controls.WebView`（`SubRepos/AvalonMarkdown/src/AvalonMarkdown/AvalonMarkdown.csproj`），每个带对话面板的 workflow demo 都真的起 WebView2（Debug/Release 都有，与 `AvaloniaUI.DiagnosticsSupport` 无关）。
- 收尾要连子进程一起收：`taskkill /PID <pid> /T /F`，或按命令行筛 `msedgewebview2.exe`（`CommandLine -like '*<demo 目录>*'`）。
- 同处 demo 约定：`ConversationMarkdownStream` 直接读转录 `Entries` 写 `MarkdownView`（正文 `AppendStreamAsync`，推理/工具调用 `UpsertStepAsync`，推理初始 `expanded: false`）；`TreeViewModel.ConversationMarkdownOptions` 的 `ChatFences` 只作用于 `ConversationMarkdown` 标量；`WorkflowView.OnConversationReady` 用 `MarkdownThemeViewModel` 把对话预览钉成侧栏深色（`MarkdownView` 默认跟随系统主题，浅色下会露白底）。
- `choice` 围栏两路：Agent 的 `RequestSelection` 由 `ShowSelectionDialogAsync` 在对话内联呈现并 `await WaitForChoiceAsync`；模型自己写的 choice 由 `WorkflowView.OnChoiceSubmitted` 作为下一轮用户消息发回（`selection-` 前缀的宿主选择题只由 `ShowSelectionDialogAsync` 消费）。
