# VeloxDev.Core.Test — 架构

> 代码：`Src/Test/Unit/Core/VeloxDev.Core.Test/`（不含 `bin/`、`obj/`、`TestResults/`）。`WorkflowSystem/Layout` 下有独立的布局测试与 `LayoutTestKit`；布局规范与坑见 [WorkflowSystem/layout.md](../WorkflowSystem/layout.md)。
> 被测：`Src/Core/VeloxDev.Core/`（`VeloxDev.Core.csproj` 的 `TargetFrameworks` 是 `netstandard2.0;netframework4.6.1;netcoreapp3.0;net5.0;net10.0;net11.0`）。
> 姊妹模块：`memory/modules/VeloxDev.Extensions.Test/`（引 `Lib`、测 AI 工具面）。两者共享的只有并行设置。

---

## 一、是什么、不解决什么

**零 GUI 契约测试宿主**：`VeloxDev.Core.Test.csproj` 引 `VeloxDev.Core`、`VeloxDev.Extensions.Execution`（持久事务存储/租约测试）、`VeloxDev.Extensions.DependencyInjection`（快照编辑经 DI 绑定测试）与生成器本身（`OutputItemType="Analyzer"` 同时保留程序集引用，不分 Debug/Release，并引 `Microsoft.CodeAnalysis.CSharp` / `.Workspaces` 4.8.0）；所有平台能力用下面的手写替身顶替。

| 你以为在这里 | 其实在哪 |
|---|---|
| 验 GUI / 渲染 / 命中测试 | 不在这里：Core.Test 与 `VeloxDev.Extensions.Test` 都不引用任何 `Src/Adapters/VeloxDev.*`；渲染靠 `Examples/<模块>/<GUI>/Demo` |
| 验适配器采样器覆盖 | `Src/Test/AutoTest/Samplers`（独立工程，不在 `VeloxDev.slnx`） |
| 验 AOT / 裁剪 | 仓库内无 AOT/裁剪测试工程；`Src/Test/Compatibility` 只覆盖 TFM 资产 |
| 验 CLI 入口 | `Src/Cli/`，独立模块 |
| 跨 TFM 行为 | Core.Test 只执行 `net10.0` 资产；其余 TFM 由 `Src/Test/Compatibility/*` 绑定（§二） |

## 二、多目标与「测的是哪一份 Core」

Core 是六目标项目，测试项目单目标 `net10.0`；ProjectReference 从六份资产里挑最近兼容的一份 = `net10.0`。`VeloxDev.Core.Test` 里的 `AspectOriented/`（`#if NET`）被编译进来并有测试，`#if !NETSTANDARD2_0` 的采样器路径也被执行；其余 `#if` 分支由兼容测试绑定对应资产：

| Core 资产 | 谁在测 | 绑定方式 |
|---|---|---|
| `net10.0` | Core.Test 本身 | 普通 `ProjectReference` |
| `netstandard2.0` | `Src/Test/Compatibility/VeloxDev.Core.NetStandard.Tests` | `ProjectReference SetTargetFramework="TargetFramework=netstandard2.0"` |
| `net5.0` / `netcoreapp3.0` | `Src/Test/Compatibility/VeloxDev.Core.Net5.Tests` / `VeloxDev.Core.NetCoreApp30.Tests`（net10 宿主进程加载旧资产） | `SetTargetFramework` + `NET5_ASSET`/`NETCOREAPP30_ASSET` |
| `netframework4.6.1` | `Src/Test/Compatibility/VeloxDev.Core.Net461.Smoke`（.NET Framework 4.8 上运行的 exe） | `SetTargetFramework="TargetFramework=netframework4.6.1"` |

兼容测试共享 `Src/Test/Compatibility/Shared/CoreTfmSmokeTests.cs`、`TimingFallbackTests.cs`、`TimingFallbackProbe.cs`（`TfmMSTestSettings.cs` 关闭并行）与 Core.Test 里的 `ProbeNodes.cs`/`ProbeGraph.cs`。

## 三、框架与测试替身

| 项 | 值 | 依据 |
|---|---|---|
| 测试框架 | MSTest 4.0.2（framework + assertions + adapter 单包） | `VeloxDev.Core.Test.csproj` 的 `PackageReference Include="MSTest"` |
| mock 库 | 没有；手写替身即基础设施 | csproj 无 mock 包 |
| 断言命名空间 | 全局注入 `Microsoft.VisualStudio.TestTools.UnitTesting` | csproj `<Using Include=…>` |
| 全局 using | `VeloxDev.Threading`、`VeloxDev.TimeLine` | `GlobalUsings.cs` |
| 生成器 | `OutputItemType="Analyzer"` + 程序集引用；`VeloxDev.Generators.MVVM()` / `new Command()` 可直驱 | csproj 生成器 `ProjectReference` 与 Roslyn 引用 |

| 替身 | 在哪 | 顶替什么 |
|---|---|---|
| `ImmediateHost` | `TestHosts.cs` | 「永远在对的线程上」：`PostCore` 直接 `action()` |
| `InlinePostHost<TPriority>` | `TestHosts.cs` | 永远不在目标线程 → 逼写入走 post 通道、逼断言看 priority |
| `DeferredHost` | `TestHosts.cs` | 写入排队，`Pump()` 才落地（模拟动画已取消但消息还在队列） |
| `FakeTimeSource` | `Timing/FakeTimeSource.cs` | 手驱 `ITimeSourceControl`：`Advance`/`AdvanceSteps` 不移 epoch；`Pause`/`Resume`、`Stall`/`Feed` 控 `IsAdvancing`；模拟宿主停止供时的停摆 |
| `StubCommand` / `StubSlot` / `StubNode` / `StubTree` | `WorkflowSystem/Support/WorkflowTestKit.cs` | 工作流四组件空实现（跨文件共享；`SlotEnumeratorTests` 有自己的特化局部桩） |
| `TestCommand` / `TestSlot` / `ProbeNode` / `ProbeGraph` | `WorkflowSystem/CompilerEx/ProbeNodes.cs`、`ProbeGraph.cs` | 编译/运行最小图件，不需要树/撤销栈 |

`InternalsVisibleTo`：Core 用特性（`Src/Core/VeloxDev.Core/Properties/AssemblyInfo.cs` 的 `[assembly: InternalsVisibleTo("VeloxDev.Core.Test")]`）；Extensions 各项目用 csproj 项（Agent/Execution → `VeloxDev.Extensions.Test`，DependencyInjection → `VeloxDev.Extensions.DependencyInjection.Test`，Telemetry → `VeloxDev.Extensions.Telemetry.Test`）。本模块可直接测 `internal` 类型（如 `TransitionRun`）。

## 四、跑起来

| 命令 | 说明 |
|---|---|
| `dotnet test Src/Test/Unit/Core/VeloxDev.Core.Test/VeloxDev.Core.Test.csproj` | 单项目 |
| `dotnet test Src/Test/Unit/Core/VeloxDev.Core.Test --filter "FullyQualifiedName~CompilerEx"` | 按命名空间定位目录 |

`TestResults/` 被 `.gitignore` 的 `[Tt]est[Rr]esult*/` 排除，其下的测试结果文件是本地产物，不可作为依据。受限令牌下 testhost 打不开父进程句柄的绕法见 csproj 注释（`VeloxDevMtpRunner=true` 切 MTP 需 `-t:Rebuild`）。

## 五、组织方式

目录镜像被测目录；命名空间 = `VeloxDev.Core.Test.<目录路径>`（`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/` → `VeloxDev.Core.Test.WorkflowSystem.CompilerEx`）；类名 `<被测类型>Tests`；参数化只用 `[DataRow]`。

| 测试目录 | 覆盖 |
|---|---|
| `TransitionSystem/` | 采样循环、调度器、帧集、pacer、链与 `Repeat`、内建采样器、缓动、路径/状态 |
| `WorkflowSystem/` | 树/节点/slot 枚举/虚拟化/输入模型/布局/信号/编译运行/快照；`CompilerEx/` 与 `Support/` 另有蓝图与共享桩 |
| `AI/` | 工具调用、上下文拼装、AIContextTree 生成与锁定 |
| `Timing/` | 时钟、两类采样器、回退 |
| `TimeLine/` | Tickable 总线、TickManager |
| `WeakTypes/` | WeakCache/Delegate/Queue/Stack |
| `DynamicTheme/` | 主题切换与缓存隔离 |
| `AspectOriented/` | AOP 代理与钩子 |
| `MVVM/` | `VeloxCommand` 全语义（并发/排队/锁/中断/取消/事件时序/异常/CTS/忙碌/编组/分配）+ 生成器签名与诊断 + `ObservableCollectionTracker` + `CommandEventArgs`；`CommandTestKit.cs`、各 `*ViewModel.cs`、`GeneratorProbe.cs` 是共享夹具 |
| `Serialization/` | 归档序列化：金样本、读写器/序列化器边界、注册表所有权、`[Archive]` 诊断与 code fix |

**没有对应测试目录的 Core 目录**：`Interfaces/`（行为由实现侧测试覆盖）、`Lifetime/`（零测试目录）、`Threading/`（零直接测试，经 `TestHosts.cs` 间接走到）、`Assets/`（资源）。`Properties/` 只有一个 `AssemblyInfo.cs`。

**已知无直接测试的入口**：

| 符号 | 情况 |
|---|---|
| `RotationDirection`（`Interfaces/TransitionSystem/Enums/`） | Core 的 `DoubleSampler`/`QuaternionSampler` 消费它，但两个测试工程零引用；适配器采样器与 `Examples/` 也消费 |
| `TransitionCoreEx.AwaitThen` / `.Await`（`Src/Core/VeloxDev.Core/TransitionSystem/Effects/TransitionEx.cs`） | 测试零调用；`Then`/`Repeat` 经 `ChainRepeatTests` 间接覆盖 |
| `VeloxCommandAttribute`、`VeloxPropertyAttribute` | 纯声明特性，效果全在生成器产物里 |
| `AI/` 的部分源文件 | 只有一部分源文件有对应测试文件 |

## 六、并行与真实时钟

并行设置只有一行，全仓没有 `.runsettings`：

```
Src/Test/Unit/Core/VeloxDev.Core.Test/MSTestSettings.cs
[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]
```

方法级 = 同一个类的两个方法可以同时跑。用 `[DoNotParallelize]` 摘出去的类分几档：进程级静态状态/注册表/总线/事件（`TimeLine/*`、`DynamicTheme/ThemeTransitionTests`、`Timing/TimerCoreRegistryTests`、`MVVM/VeloxCommandDiagnosticsTests`、`AI/AIContextTreeLockingTests`、`AI/AIContextTreePathForTests` 等）、进程级分配测量（`MVVM/{CommandAllocation,CommandBoxing,CommandPipelineAllocation,CommandLaneStress}Tests`）、实时动画/时钟（`Timing/TimeSourceContractTests`、`TransitionSystem/{FramePacer,TimelineControl,TransitionPrecision,TransitionScheduler*,TransitionRunThreadAffinity,DispatchedFramePacer,ReusableTimerWait}Tests` 等）、纵深防御（`TransitionSystem/InterpolatorCoreTests` 注释写明断言与并行无关）、未注明理由（`MVVM/CommandArityTests`）。

`TimerCoreRegistryTests` 的类 remarks：覆盖 `ITimeSourceControl` 会把「时钟永不动」的源交给每个并发动画，而停在冻结时钟上的动画**挂起不报错**。`AIContextTreeLockingTests`/`AIContextTreePathForTests` 注册探针分片并探测 `AIContextTreeRegistry` 索引重建，结束时收回探针并断言分片集合恢复。

**用真实时钟但没摘出去的类（偶发失败来源）**：

| 类 | 真实时钟用法 | `[DoNotParallelize]` |
|---|---|---|
| `Timing/CompensatingTimeSamplerTests.cs` | `AgainstTheDefaultSourceTheStepsTrackItsOwnClock` 里 `Thread.Sleep(60)`，断言余数 `< 11ms` | ✗ |
| `Timing/UncompensatedTimeSamplerTests.cs` | `ResumingDoesNotHandOverThePausedInterval` 的 `Thread.Sleep(60)`、`AgainstTheDefaultSourceTheDeltaTracksItsOwnClock` 的 `Thread.Sleep(30)`（断言 20–200ms） | ✗ |
| `TransitionSystem/ChainRepeatTests.cs` | `Repeat_*` 的 `Task.Delay(80)` 稳定窗；`Repeat_Forever_RunsUntilExit` 的 `Task.Delay(40)` 与 `Task.Delay(150)` 并断言精确顺序 | ✗ |

`CompensatingTimeSamplerTests` 类备注声称断言全是对手驱时钟的精确整数比较，与上面那条真实时钟测试不符；`UncompensatedTimeSamplerTests` 备注与代码一致。

## 七、入口：我要改 X，先打开哪个文件

| 我想改 | 打开 |
|---|---|
| 并行度 / 让某个类串行 | `MSTestSettings.cs` 的 `Parallelize`；类的 `[DoNotParallelize]` |
| 加宿主替身（新编组时序） | `TestHosts.cs` |
| 加手驱时钟 | `Timing/FakeTimeSource.cs` |
| 工作流四组件空实现 | `WorkflowSystem/Support/WorkflowTestKit.cs` |
| 编译/运行的最小图件 | `WorkflowSystem/CompilerEx/ProbeNodes.cs`、`ProbeGraph.cs` |
| 全局 using | `GlobalUsings.cs` |
| 跨 TFM 兼容测试 | `Src/Test/Compatibility/`（§二） |
