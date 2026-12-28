# TransitionSystem — Razor (Blazor) 适配器

> 代码：`Src/Adapters/VeloxDev.Razor/TransitionSystem/`（项目名 `VeloxDev.Razor`，demo 目录叫
> `Examples/Transition/Blazor/`）。
> 契约、注册位置与共性在 [`../extension.md`](../extension.md)；逐平台写法见
> `skills/veloxdev-create-animation/references/practices/adapter.md`。

---

## 一、这家必须实现什么，为什么是这些

| 成员 | 这家的实质内容 | 为什么 |
|---|---|---|
| `Interpolator` | 静态构造只注册 `string` 采样器 + `CreateScheduler` 判 `ITransitionEffect<NonPriority>` 后 `FindOrCreate`（`Interpolator.cs`） | 平台上可动画的载体是 CSS/属性字符串 |
| `UIThreadInspector` | 线程归属 = **circuit 的** `SynchronizationContext`；WASM 上无上下文，`IsCurrentFor` 恒真；存活 = 手动 `_isAppRunning`（`UIThreadInspector.cs`） | 一个进程多个 circuit，答案不是进程级的；浏览器单线程无上下文 |
| `Transition<T>` | 逐类型手写的 `Property` 重载表，无泛型 `Property<TValue>`（`Transition.cs`） | 用户能声明什么由这张表决定 |
| `State` / `TransitionEffect` / `TransitionEffects` / `TransitionScheduler` / `TransitionInterpreter` | 空壳 / 空壳 / 预置三例 / 绑三型参 / `CreateFramePacer` 返回 `BrowserFrames.CreateFramePacer()`（Core.WebAssembly；未附着或非浏览器时 null） | `NonPriority` 无优先级；pacer 有无取决于宿主（§二.2） |

`Transition<T>` 带 `where T : class`（`Transition.cs` 的声明）。`Transition.cs` 的手写重载表含 `int`、`string?`、`double`、`float`、`decimal`、`System.Drawing.*` 与 `System.Numerics.*`，**没有 `long`**，也没有泛型版。

---

## 二、平台硬限制与由此产生的做法

### 2.1 服务端进程里没有元素对象：目标是 POCO + `PropertyChanged`

Blazor Server 的 UI 元素是浏览器里的 DOM，服务端没有它的对象，中间隔着 SignalR。动画目标是用户自己的 POCO：demo 的 `Examples/Transition/Blazor/Demo/Demo/Models/BoxModel.cs` 是 `INotifyPropertyChanged` 对象，`Style` 属性把字段拼成 CSS 串（`transform:translateX(..) translateY(..) rotate(..) scale(..)`）。适配器侧没有元素可挂，「什么时候重绘」变成用户责任：demo 在 `Home.razor.cs` 的 `OnInitialized` 调 `UIThreadInspector.CaptureUIThread()`（`Examples/Transition/Blazor/Demo/Demo/Components/Pages/Home.razor.cs`），并给 `LoadTargets` / `OvershootTargets` 每个对象挂 `PropertyChanged += (_, _) => InvokeAsync(StateHasChanged)`。

`CaptureUIThread` 的显式调用只用于「第一次动画从后台线程（无 `SynchronizationContext`）启动」；`ThreadFor` 和它都会调 `EnsureCaptured`，首次在带 `SynchronizationContext` 的线程上触碰时自动记录 context 与线程 id。`NotifyShutdown()` 把 `_isAppRunning` 置 false。

### 2.2 没有「渲染线程上的定时器」：Server 无 pacer，WASM 用 rAF pacer

Blazor Server 没有在渲染器自己线程上 tick 的定时器：服务端没有渲染器线程，渲染发生在浏览器。Server 上 `TransitionInterpreter.CreateFramePacer` 的 `BrowserFrames.CreateFramePacer()` 为 null，退回基类默认等待：`ArmNextFrame` → `ReusableTimerWait`（`PreciseTimerWait`）→ 服务端桌面 .NET 的 `Timing` 共享高分辨率调度器。`FrameWait` 刻意不还原 `SynchronizationContext`（`Src/Core/VeloxDev.Core/TransitionSystem/Runtime/TransitionInterpreter.cs` 的 `FrameWait` remarks），第一帧之后 `Update` / `LateUpdate` 在线程池线程上跑；属性写入经 `SamplerSet.Apply` → `UIThreadInspector.PostCore` → circuit 的 `context.Post`，一帧一次 dispatch。

WebAssembly（`OperatingSystem.IsBrowser()`）：
- `BrowserFrames.AttachAsync(IJSRuntime)` 是 `VeloxDev.Core.WebAssembly` 的 `WebAssemblyCore.AttachAsync` 门面（`Src/Core/VeloxDev.Core.WebAssembly/Frames/BrowserFrames.cs`），必须在 `RunAsync` 前调；demo 的 `Examples/Workflow/Blazor/Demo/Demo.Client/Program.cs` 直接调用 `WebAssemblyCore.AttachAsync`。附着内容见 `VeloxDev.Core.WebAssembly/architecture.md`。
- `BrowserFramePacer`（`Frames/BrowserFramePacer.cs`）：所有 pacer 共用 JS 一个 rAF 循环，循环只在有已武装 pacer 时开；JS 每帧调 `BrowserFrameDriver.OnFrame(timestamp)` 一次，C# 按帧时间戳判到期。等待基准是帧时间戳（画面边沿），`deadline = base + interval`，而 `interval` 是 `RunPassAsync` 传来的距绝对截止网格的剩余量——用回调时刻做基准会因采样/派发耗时系统性错过下一帧 vsync。还没收到过帧时由第一帧锚定。
- 未附着时仍走 `PreciseTimerWait` 回退（WASM 上是 `System.Threading.Timer`）。
- `UIThreadInspector` 在 `OperatingSystem.IsBrowser()` 时 `IsCurrentFor` 恒真：WASM 事件回调里 `SynchronizationContext.Current` 为 null、`ThreadFor` 得 `ThreadRef.None`；`IsCurrentFor` 必须返回真，`PostAsync` 才会执行 Awake；返回假时动画静默丢掉。
- `BrowserFrameTimeSource`（`Src/Core/VeloxDev.Core.WebAssembly/Frames/BrowserFrameTimeSource.cs`）经 `TimerCore.RegisterTimeSource<ITimeSourceControl>` 替换默认源：底层仍是 `Stopwatch`，`visibilitychange` 隐藏时冻结戳并 `SetHostFeeding(false)`，恢复时扣除隐藏时长（`BrowserFrameClock`）；隐藏期间所有 `TimerCore.CreateTimeSource` 消费者（Transition / TickManager channel / DynamicTheme）位置不动、循环 park。
- `TimerCore.RegisterTimerWaitScheduler(driver)`：附着后每个默认构造的 `PreciseTimerWait` 都换成 `BrowserTimerWait`（`Src/Core/VeloxDev.Core.WebAssembly/Frames/BrowserTimerWait.cs`，实现 `ITimerWait` + `IBrowserFrameWait`），与 `BrowserFramePacer` 共用同一个 rAF 循环和帧时间戳到期判定（首帧锚定、跳帧、续体里重装表）。消费者的异步泵（TickManager 的 Update / FixedUpdate 循环、Transition 的 `ReusableTimerWait` / 段间延时）因此也落在 rAF 回调上；取消由 `PreciseTimerWait` 的令牌注册立即放行，不等帧。`/wasm-frames` 探针的 `tick60/30/10` 段量这两条泵。
- 浏览器演示页 `/wasm-frames`（`Examples/Transition/Blazor/Demo/Demo.Client/Pages/WasmFrames.razor`，`@rendermode InteractiveWebAssembly`）量 timer 回退与 rAF 60/30 FPS 的帧间隔。
- `VeloxDev.Razor.csproj` 的 net10.0 档引用 `Microsoft.AspNetCore.Components.Web` 包而不是 `FrameworkReference Microsoft.AspNetCore.App`：后者会流进 `BlazorWebAssembly` 消费方，构建报 NETSDK1082。net6.0 档保留 FrameworkReference。

### 2.3 只有 `string` 采样器

`Interpolator.cs` 的静态构造只有 `RegisterInterpolator(typeof(string), new StringSampler());`，`Samplers/` 下只有 `StringSampler`。`string` 不是 Blazor 的类型而是服务端把值送到浏览器的载体；其余可动画数值由 Core 的静态构造注册（数值、`System.Drawing` 几何/颜色、`System.Numerics` 向量/四元数），查找还按「精确类型 → 基类由近及远 → 接口按名字序」向上走（`Sampling/Interpolator.cs` 的 `TryGetInterpolator`）。

`StringSampler` 的数学（`Samplers/StringSampler.cs`）：颜色要按 R/G/B 共用一条 `BoundedProgress(t, 0d, 255d)`、alpha 自成一界并饱和；两端颜色解析结果缓存在 `working`（`ColorRange`，每动画一次）；非颜色串退化成离散标记（`DiscreteMarker`），保持起始值到 `t >= 1` 才换终点。端点 `t == 0` / `t == 1` 写回调用方给的 `start` / `end` 原文，中间帧才格式化成 `rgba(...)`。只一端能解析为颜色时，另一端按同 RGB 的透明色参与（`TryResolveColorRange`）。

### 2.4 `SynchronizationContext` 属于 circuit，不属于进程

一个 Blazor Server 进程同时跑多个 circuit，每个有自己的同步上下文；「UI 线程」不是进程级答案，而是「哪个 circuit 在问」（`UIThreadInspector.cs` 的 `ThreadFor` remarks）。

`ThreadFor` 返回**当前线程的 context 优先、首次捕获的兜底**（`SynchronizationContext.Current ?? _uiSyncContext`）；`IsCurrentThread` 是 `SynchronizationContext` 引用相等；调度器在启动这趟动画的线程上把答案钉进 `TransitionRun.Thread`（`../architecture.md` §三），两个同时活着的 circuit 才不会互相投递。`_uiSyncContext` / `_uiThreadId` 是 static，记住第一个触碰它的 circuit 的 context，所以兜底只在「动画从后台线程启动」时有意义——`CaptureUIThread` 的 remarks 正是这种用法。`IsAlive` 只由 `NotifyShutdown()` 翻牌（首次自动捕获会把 `_isAppRunning` 置回 true），没有框架生命周期可依赖。

### 2.5 编组的失败没有信号

`SynchronizationContext.Post` 返回 `void`：队列已消失（circuit 断了）不抛也不报。`PostCore` 因此：`ThreadRef` 里没有 context 时返回 `false`；`context.Post` 抛异常时（`OutOfMemoryException` 除外）返回 `false`；`Post` 正常返回后返回 `true`，即使动作后来被静默丢弃（`UIThreadInspector.cs` 的 `PostCore` 注释：「Post 没有失败信号…静默丢弃仍只能由帧侧的取消标记兜住」）。这与「`PostCore` 必须诚实报告是否入队」的表面冲突是平台做不到：能报的半句（没有 context / 投递抛错）已报。

可靠判据是 `run.Cts`（与宿主自己的 `Dispose`）；兜住迟到帧的是 `SamplerSet.Apply` 的两道 stale-frame 守卫。

---

## 三、与其它六家的刻意背离

1. **动画目标天然是 POCO，别家天然是 UI 元素。** 别家的 `InvalidateVisual` / `Invalidate()` 能直接挂在 `Transition` 的 `LateUpdate` 上；这家必须由用户代码把 `PropertyChanged` 桥接成重绘（§二.1），适配器给不了这个桥。
2. **Server 走契约默认路径，只有 WASM 附着后返回 pacer。** `TransitionInterpreter.CreateFramePacer` 总是调 `BrowserFrames.CreateFramePacer()`，非浏览器或未附着时返回 null，循环按 Core 默认落到线程池定时器，再靠 `UIThreadInspector` 把每一帧编组回去（Blazor Server 没有渲染线程定时器可用）；WASM 附着后返回 rAF pacer（§二.2）。
3. **`Property` 是手写重载表，别家是泛型。** 后果是「Core 有采样器的类型在这家可能声明不出来」（`long`）；反过来，声明得出来却没有采样器的格子在这家同样存在（`decimal`，六家共有，见 `../extension.md` §二·2b）。
4. **只有这家必须把 `double` 格式化进 CSS/SVG 属性串。** 别家的动画产物是 CLR 值；完整格式化清单见 `WorkflowSystem/adapters/razor.md`。

---

## 四、坑（带依据）

1. **Culture：把 `double` 格式化进 CSS。** 采样器侧是净的：`StringSampler` 输出颜色用 `string.Create(CultureInfo.InvariantCulture, ...)`（`Samplers/StringSampler.cs` 的 `ToCssColor`），解析百分比/数值用 `float.TryParse(..., NumberStyles.Float, CultureInfo.InvariantCulture, ...)`（`TryParseRgbComponent`）。**坑在用户/demo 把动画值拼进样式串的地方**：
   - demo 范本在 `Examples/Workflow/Blazor/Demo/Demo/Components/Workflow/TemplateLinkView.razor.cs`：`CanvasWidthCss` 上方约定「数值一律走不变文化：Razor 按当前区域写裸 `double`，逗号小数点会让浏览器读不出这个属性」；`N(double)` 用 `ToString("0.####", CultureInfo.InvariantCulture)`；`ToCss` 用 `FormattableString.Invariant`。
   - 被动画的是 `Phase`（`double`，`.Property(v => v.Phase, 1d)`），经这些 helper 拼进 CSS 串。动画产物一旦是串，格式化写法就是正确性问题而不是显示问题。
   - `WorkflowSystem/adapters/razor.md` 有适配器侧与视图侧的全量清单。

2. **动画由 `CoreExecute`（`async void`）驱动，而 circuit 会在导航时销毁。** 这家 circuit 一导航就没了，动画却还在线程池线程上跑、还在往已死的 `SynchronizationContext` 上投帧，且 `PostCore` 的静默丢弃让你收不到任何抱怨。demo 在 `Home.razor.cs` 的 `OnAfterRenderAsync` 建读表定时器，回调第一行 `if (_disposed) return;`（`_disposed` 字段在同文件），`Dispose` 里置 `_disposed = true` 并对每个目标调用 `Transition.Exit(...)`（`Home.razor.cs` 的 `Dispose`）。

3. **静态状态在 Blazor Server 下跨 circuit 共享。** 一个进程多个用户，`UIThreadInspector` 的 `_uiSyncContext` / `_uiThreadId` 是 static，能成立是因为语义恰好是「首个 circuit 的兜底」；新增 static 之前先分清它是进程级还是 circuit 级（视图侧为同一件事专门用了 `AsyncLocal`，见 `WorkflowSystem/adapters/razor.md`）。

4. **`StringSampler` 的端点语义依赖「写回调用方给的字符串本身」。** 端点精确靠 `t == 0` 写 start 原文、`t == 1` 写 end 原文（`Samplers/StringSampler.cs` 的 `InsertFrame` 开头两个短路）；中间帧才解析颜色。不要在端点做归一化（例如统一成 `rgba(...)`），那会改掉调用方声明的字面文本，在回放/快照路径上可观察。非颜色串直接退化成离散标记（§二.3）。

### 加一个类型的动作（Razor 特有）

写采样器 → 在该家 `Interpolator` 静态构造里注册 → **在这张手写表里补一个重载**（`Transition.cs`）→ 在 `Src/Test/Functional/AutoTest/Samplers/RazorEntries.cs` 补一行（现有条目按 `SamplerRule.Saturate`）→ 跑 `SamplerCoverageTests`。漏第三步的后果与其他家不同：别家漏了是运行期静默，这里是声明期写不出来。
