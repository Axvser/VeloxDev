# VeloxDev.Industrial.Tests — 架构

> 代码：`Src/Test/Industrial/VeloxDev.Industrial.Tests/`。在 `VeloxDev.slnx` 中，但以 `dotnet run --project ...` 运行（MTP）。

---

## 一、是什么

串行压力套件，回答四件事：引擎在 10 万节点 / 4096 分支 / 128 并发下是否仍完成；每节点分配、Gen2 与去重结构是否在预算内；失败注入后是否按重试/补偿/取消语义收尾；checkpoint 在并发、截断、版本升级、节流窗口与崩溃窗口下是否仍是完整文档。

它不替代 `Unit/` 的契约断言、`Headless/` 的适配器回归、`Benchmarks/` 的离线测量。压力数字只用于与本机预算比较，不是跨机器绝对基准。

## 二、运行

- 项目启用 `Microsoft.Testing.Platform`（`EnableMSTestRunner` + `OutputType=Exe`）。.NET 10 SDK 的根 `dotnet test` 要求全仓 opt-in，因此用 `dotnet run --project ... -- --filter ...`，CI 同样。
- `[assembly: DoNotParallelize]`：时间预算与 GC 读数是进程级的，两个测试并行会互相污染。测试内部的并发（并发 run、扇出分支）才是被测对象。
- `VELOXDEV_SOAK_SECONDS` 控制长稳时长，默认 15 秒；夜间 CI `soak` job 设 1800。`TestCategory=Soak` 用于分离长稳。

## 三、预算模型

- `MachineProfile` 用固定 1M 次整数乘加校准本机，`SpeedFactor` 夹在 `[0.5, 20]`；`Budget(nominal)` 与 `ParallelBudget(nominal, workers)` 按它缩放，后者再按 `max(1, workers / ProcessorCount)` 计波次。
- 分配量、Gen2 次数、保留堆是绝对量，不随机型缩放。
- `Measure.RunAsync` 先做全收集，再量 `GC.GetTotalAllocatedBytes(precise: true)`、Gen2 与墙钟；同步版 `Measure.Run` 用量当前线程分配（`GC.GetAllocatedBytesForCurrentThread`）。
- 长稳每次取样前设置 `GCLargeObjectHeapCompactionMode.CompactOnce`；断言包括保留量 < 96 MB、后半段增长 < 16 MB、线程增减 ≤ 16、最近 64 个 `WeakReference` 探针中存活 ≤ 2（`Soak/SoakTests.cs`）。

## 四、夹具

- 引擎探针直接链接 `Core.Test` 的 `WorkflowSystem/CompilerEx/ProbeNodes.cs` / `ProbeGraph.cs`，不复制。
- `Scratch.Create` 在测试输出目录的 `test-temp/` 下建目录（`Support/Scratch.cs` → `TestPaths`）；`Scratch.Delete` 收尾。
- 复用同一张 `ProbeGraph` 时，每轮后清 `ProbeNode.Calls` 与 `ProbeNode.ReceivedContexts`；它们会按轮累积，读数看起来像产品泄漏。

## 五、入口

| 要改 | 打开 |
|---|---|
| 引擎规模 / 延迟 / 分配 | `Engine/EngineScaleTests.cs` |
| 10 万节点 / 4096 分支 / 128 并发；`RegisterOutput` 线性度 | `Engine/EngineCeilingTests.cs` |
| 重试、补偿、取消风暴、失败汇 | `Engine/EngineFaultTests.cs` |
| 固定种子的随机故障 + 512 分支取消 | `Engine/EngineChaosTests.cs` |
| 大型混合故障 / fan-out 超时 | `Engine/EngineChaosAdvancedTests.cs` |
| 自定义 `IRuntimeContext` 的能力/状态/策略 | `Engine/CustomRuntimeContextTests.cs` |
| 节点的稳定 idempotency key | `Engine/IdempotencyKeyTests.cs` |
| 运行/节点超时语义 | `Engine/TimeoutSemanticsTests.cs` |
| 观察者聚合指标 | `Engine/ExecutionMetricsTests.cs` |
| checkpoint 原子性、损坏、并发 | `Persistence/CheckpointDurabilityTests.cs` |
| checkpoint 版本拒绝 / 旧文档归一化 | `Persistence/CheckpointVersionTests.cs` |
| 保存失败后的至少一次重驱 | `Persistence/CheckpointRecoveryTests.cs` |
| checkpoint 节流、最终保存、重驱窗口 | `Persistence/CheckpointIntervalTests.cs` |
| checkpoint 的 run 归属、sidecar、跨进程锁 | `Persistence/CheckpointRunIdentityTests.cs` |
| 持久化效果账本 | `Persistence/IdempotencyLedgerTests.cs` |
| 真实 kill 后的进程级恢复 | `Persistence/CheckpointCrashRecoveryTests.cs` + `VeloxDev.Industrial.CrashHost` |
| 2PC 在 prepare/commit 后被 kill 的恢复 | `Persistence/TransactionCrashRecoveryTests.cs` |
| 旧/当前/更高版本 checkpoint 文档矩阵与 Rekey | `Persistence/CheckpointSchemaMatrixTests.cs` |
| 截断文档不得静默变小 | `Persistence/SerializerCorruptionTests.cs` |
| 长稳与保留量 | `Soak/SoakTests.cs` |
| 预算 / 校准 / 测量 | `Support/MachineProfile.cs`、`Support/Measurement.cs` |
| 可写目录选择 | `Support/Scratch.cs` |
