# VeloxDev.Industrial.Tests — 扩展

> 加一个压力维度、或改预算模型时先读。

---

## 一、加一个维度

1. 在对应主题文件加 `[TestMethod]`，类保持 `public sealed` 并带 `TestContext`。
2. 时间断言用 `MachineProfile.Budget` / `ParallelBudget`；分配与 Gen2 用绝对预算。
3. 用 `Measure.RunAsync` / `Measure.Run` 包被测工作负载，先做全收集。
4. 需要文件系统时用 `Scratch.Create`，测试结束 `Scratch.Delete`。
5. 复用 `ProbeGraph` 时在每轮后清 `Calls` 与 `ReceivedContexts`。
6. 长稳用例加 `[TestCategory("Soak")]`，并读 `VELOXDEV_SOAK_SECONDS`。

## 二、官方做法 vs 捷径

| 场景 | 官方做法 | 看着能过、但错的捷径 |
|---|---|---|
| 时间阈值 | `MachineProfile.Budget(nominal)`，失败消息带 `Describe()` | 写死 `Assert.IsTrue(elapsed < 1000)`：慢机必红，快机抓不到回归 |
| 并发测量 | 测试内部 `Task.WhenAll` / `MaxParallelBranches`，整个程序集 `DoNotParallelize` | 给测试类加 `[Parallelize]`：两个工作负载互抢 CPU/GC，读数失真 |
| 吞吐 | 报节点/秒，断言用预算 | 断言精确吞吐数字：JIT、调试构建、后台进程都会改它 |
| 分配 | `GC.GetTotalAllocatedBytes` / `GC.GetAllocatedBytesForCurrentThread`，每单位预算 | 用总内存或 `GC.GetTotalMemory` 当分配量：保留堆不等于本次分配 |
| 复用探针图 | 每轮清 `Calls` / `ReceivedContexts` | 直接跑：探针自身的记录会伪装成产品泄漏 |
| 临时文件 | `Scratch.Create` | 直接 `Path.GetTempPath()`：部分沙箱拒绝测试进程写临时目录 |
| 文件并发 | 两个 `FileCheckpointStore` 实例各开各的，读方单独实例 | 读写共用一个实例：实例级 `SemaphoreSlim` 会把竞态串行掉，测不到原子替换 |
| 替换窗口 | 自己以 `FileShare.None` 打开 `<path>.lock`、删掉目标，再发起 `LoadAsync`：固定住「保存方持锁且目标短暂不可见」 | 只靠自然并发：难以稳定命中该窗口 |
| 损坏文件 | 非空且解析失败断言 `InvalidDataException` | 把损坏当成 `null`：静默丢恢复点，生产上会从头重跑 |
| 规模 | 10k 与 100k 两档，或直接测 per-node 操作 | 只测 2k：O(n²) 在小图上仍像线性 |
| checkpoint 新字段 | 先判断能否不提 `FormatVersion` 读旧文档；提版本就加拒绝测试 | 直接加成员：缺字段读成默认值，旧文档被当成合法 |
| 大图 checkpoint | 设 `CheckpointInterval`（越大写入越少、重驱窗口最多间隔个节点） | 默认每节点保存：全量快照 O(n²)，文件 store 还每节点 fsync |
| 多 run 同路径 | 给每个 run 独立的 `FileCheckpointStore` 路径或用 expected run id；跨进程由 `.lock` 串行化 | 默认无 run id 的 store 接受任意 run：同路径仍是 last-writer-wins |
| 进程级恢复 | 崩在别处后用 `CheckpointCrashRecoveryTests` 的 CrashHost 模式复现：ready 文件 + `Kill(entireProcessTree)` | 只在测试进程内取消/抛异常，不证明磁盘上的恢复点 |
| netstandard2.0 行为 | 用 `VeloxDev.Core.NetStandard.Tests`（`SetTargetFramework=netstandard2.0`，按路径跑） | 只编译不执行：测试仍加载 net10 资产 |

## 三、联动

- 新测试要进 CI：`.github/workflows/test.yml` 的 `unit` job 直接 `dotnet run` 该工程；`TestCategory!=Soak` 是快速档，Windows 另跑一遍 server GC。
- 改 `FileCheckpointStore` 的落盘语义时，同时更新 `memory/modules/WorkflowSystem/compiler-execution.md` §十一与 `memory/modules/Serialization/architecture.md` 的对应条目。
- 新增预算常量时，放进 `MachineProfile` 或测试文件顶部，不散落在断言里。
