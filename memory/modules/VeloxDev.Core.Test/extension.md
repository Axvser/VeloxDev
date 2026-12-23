# VeloxDev.Core.Test — 扩展

面向两件事：**往这个项目里加一条测试**，和**加完之后别忘了动哪里**。

---

## 一、新增一条测试放哪

按目录镜像，不要新建顶层目录：

| 被测的东西在 | 测试写到 | 命名空间 |
|---|---|---|
| `TransitionSystem/Xxx`（Core 内） | `TransitionSystem/XxxTests.cs` | `VeloxDev.Core.Test.TransitionSystem` |
| `Timing/Xxx`（Core 内） | `Timing/XxxTests.cs` | `VeloxDev.Core.Test.Timing` |
| `WorkflowSystem/Xxx`（Core 内） | `WorkflowSystem/XxxTests.cs` | `VeloxDev.Core.Test.WorkflowSystem` |
| `WorkflowSystem/CompilerEx/Xxx`（Core 内） | `WorkflowSystem/CompilerEx/XxxTests.cs` | `VeloxDev.Core.Test.WorkflowSystem.CompilerEx` |
| …… | …… | …… |

- 文件名与类名 = `<被测类型>Tests`。
- 不写 `using Microsoft.VisualStudio.TestTools.UnitTesting;` —— csproj 的 `<Using Include=…>` 已全局注入。
- `VeloxDev.Threading` / `VeloxDev.TimeLine` 也不用写（`GlobalUsings.cs` 有）；其余命名空间显式 `using`。
- `[TestClass]` + `[TestMethod]`；参数化只用 `[DataRow]`。
- 只被一个文件用的桩写成文件内 `private sealed class`（`ChainRepeatTests` 的 `RecordingSampler`、`TestInterpolator`、`TestInterpreter` 是范例）；**被第二个文件用到时**才上提到 `TestHosts.cs` 或 `WorkflowSystem/Support/WorkflowTestKit.cs`。
- 要覆盖非 `net10.0` 资产，测试写进 `Src/Test/Compatibility/*` 并共享 `Src/Test/Compatibility/Shared/`，不在 Core.Test 里写。

---

## 二、确定性 rig：按这个顺序挑

**优先序：手驱时钟 > 零时长 > 真实 `Task.Delay`（最后一档默认禁用）。**

| 我要测 | 用 | 在哪 |
|---|---|---|
| 采样器的计数 / 单位换算算术 | `FakeTimeSource` + `Advance` / `AdvanceSteps`（`Pause`/`Resume`、`Stall`/`Feed` 控制 `IsAdvancing`） | `Timing/FakeTimeSource.cs` |
| 动画的一趟循环（写了几帧、顺序、完成/取消） | `Duration = TimeSpan.Zero` —— 每趟恰好采样一次、无真实等待 | `TransitionSystem/SamplingLoopTests.cs` 的 `RunAsync` |
| 编组 / priority / 迟到的帧 | `ImmediateHost` / `InlinePostHost<T>` / `DeferredHost` | `TestHosts.cs` |
| 帧集复用、端点捕获 | 自写 `RecordingSampler` | 形态见 `ChainRepeatTests` 的 `RecordingSampler` |
| 纯数据几何 / 数学（缩放、可达性） | 不用时钟也不用宿主，直接算 | 形态见 `WorkflowSystem/DeepZoomReachabilitySimTests.cs` |
| 「真的非等不可」 | 见 §四；用 `[DoNotParallelize]` 并写明理由 | —— |

---

## 三、官方做法 vs 看着能编译、但错的捷径

| 错的捷径 | 为什么错 | 官方做法 |
|---|---|---|
| 断言里读 `DateTime.Now` / `Stopwatch` / `Environment.TickCount64` | 方法级并行下别的测试抢 CPU，测出的值没有上界 | `FakeTimeSource` 手推 |
| 用 `GC.GetTotalAllocatedBytes` 量分配 | 进程级计数，并行时会把别的测试分配算进来 | 用 `GC.GetAllocatedBytesForCurrentThread()`；`TransitionSystem/FramePathAllocationTests.cs` 的 `OneFrameOfTheSamplingLoopDoesNotAllocate` / `QueryingATargetWithNothingRunningDoesNotAllocate` 这么写；`CommandAllocationTests` 等用进程级计数时必须 `[DoNotParallelize]` |
| 覆盖 `ITimeSourceControl` 来造时钟 | 让每个并发动画拿到冻结时钟，冻结时钟上的动画挂起不报错（`Timing/TimerCoreRegistryTests` 类 remarks） | 用 `FakeTimeSource` 作参数注入源；不要改进程级注册表 |
| 「反正是单项目，`Thread.Sleep` 更真实」 | 真实时钟断言 + 方法级并行 = 偶发失败 | 见 §二；必须用真实时钟就 `[DoNotParallelize]` |
| 自己 `new` 平台件（`DispatcherTimer` 之类） | 测试项目根本没有适配器引用 | 手写替身；跨项目范本是姊妹模块的 `SingleThreadContext` |
| 为测一个 `internal` 放宽访问性 | 不必要 | `InternalsVisibleTo` 已给 `VeloxDev.Core.Test`（`Src/Core/VeloxDev.Core/Properties/AssemblyInfo.cs`） |
| 用 `[DataRow]` 去覆盖 netstandard2.0 / net5.0 / netcoreapp3.0 / net461 分支 | Core.Test 只加载 net10.0 资产 | 写进 `Src/Test/Compatibility/*`（`SetTargetFramework` 绑定资产） |
| 断言「两个匹配的接口按反射顺序取第一个」 | 反射顺序无保证；`TransitionSystem/InterpolatorCoreTests.cs` 的 `TryGetInterpolator_WithTwoMatchingInterfaces_IsDeterministic` 注释写明 | 断言同一次选择可复现（`AreSame(first, second)`）与显式规则（名字序） |

断言在「CPU 被别的类占满」时必须仍成立；不成立就换 §二 rig 或加 `[DoNotParallelize]` 并在类注释里写明（`TimerCoreRegistryTests`、`ReusableTimerWaitTests`、`TimelineControlTests` 写了；`MVVM/CommandArityTests` 没写）。

---

## 四、写不出来的测试（只能靠 `Examples/` 手验）

本模块不引用任何 GUI 适配器：

| 验不了的东西 | 只能在哪验 |
|---|---|
| 真实渲染输出（WPF 不因 gradient stop 写入而重绘这类） | `Examples/<模块>/<GUI>/Demo` |
| 平台定时器的 tick 时序（`DispatcherTimer`、WinForms `Timer`） | 同上 |
| 平台采样器的覆盖面（`RotationDirection` 由 Core 采样器与适配器消费） | `Src/Test/AutoTest/Samplers` |
| 真实 UI 线程的 `SynchronizationContext` 语义 | 手写替身验逻辑，不验平台一致性 |
| 跨 TFM 行为（netstandard2.0 / net461 / netcoreapp3.0 / net5.0） | `Src/Test/Compatibility/*`（`SetTargetFramework` / exe smoke） |
| AOT / 裁剪下的可达性 | 仓库内无对应测试工程 |

**判据**：一条测试如果需要一个「真实的 X」，而 X 住在 `Src/Adapters/` 或某个平台程序集里 —— 它不属于本模块。

---

## 五、联动清单：改 Core 时要同步动哪里

漏一处这里的后果通常是静默少一条覆盖，构建照样过。

| 你改了 Core 的 | 必须同步 |
|---|---|
| 新增一个内建采样器 | 逐类型手写期望表：`TransitionSystem/NativeSamplersTests.cs`、`NativeSamplersExtendedTests.cs`、`SamplerConformanceTests.cs`（没有反射枚举兜底） |
| 改 `ITimeSourceControl` 的形状 | `Timing/FakeTimeSource.cs` 编译不过；不要用 `NotImplementedException` 蒙过去 |
| 改 `TransitionHostBase<TPriority>` 的虚方法签名 | `TestHosts.cs` 的三个宿主（`ImmediateHost` / `InlinePostHost<T>` / `DeferredHost`） |
| 改 `I{Tree,Node,Slot,Link}Component` | `WorkflowSystem/Support/WorkflowTestKit.cs` 的四个 Stub + `WorkflowSystem/CompilerEx/ProbeNodes.cs` 的 `TestCommand`/`TestSlot`/`ProbeNode` |
| 改名一个 `internal` 成员 | 本模块直测 internal（`InternalsVisibleTo`）；改名前先 grep 本目录 |
| 改 `TransitionCoreEx` 的扩展方法 | `ChainRepeatTests` 的 `ChainNode` 经 `Then`/`Repeat`；`AwaitThen` / `Await` 目前零测试 |
| 改持久事务存储 / 快照 DI 绑定 | 本 csproj 直接引 `VeloxDev.Extensions.Execution` 与 `VeloxDev.Extensions.DependencyInjection` 并有对应测试 |
| 新增一个 Core 主题目录 | architecture.md §五的「零测试」缺口表一起改 |
| 改核心取消/生命周期时序 | `Timing/TimerCoreRegistryTests.cs`、`TransitionSystem/ReusableTimerWaitTests.cs` 类注释里的理由一起重写 |
| 新增 `#if` TFM 分支 | 检查 `Src/Test/Compatibility/*` 是否需要补绑定/用例 |

---

## 六、给这个模块写记忆 / 复核时的注意

- 依据只能是 `.cs` / `.csproj` 里的路径 + 能准确定位的符号或原文引文，不以行号作依据。`TestResults/` 下产物是 gitignored 本地产物（`.gitignore` 的 `[Tt]est[Rr]esult*/`），不能当依据，只能当线索。
- `dotnet test` 两次结果可能不同（偶发失败），一次绿不代表不存在；真实时钟类见 architecture.md §六。
