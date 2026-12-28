# VeloxDev.Industrial.Tests — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 压力长稳 | 一万节点线性链在预算内编译并运行一次 | LinearChain_OfTenThousandNodes_CompilesAndRunsOnceWithinBudget | 一万节点 | 预算内完成 |
| 压力长稳 | 256 宽扇出运行全部支路并遵守上限 | WideFanOut_Of256Branches_RunsEveryBranch_AndHonorsTheCap | 256 分支 | 全部运行且上限生效 |
| 并发竞态 | 32 个独立并发运行全部完成且无串扰 | ThirtyTwoIndependentRuns_CompleteConcurrently_WithoutCrossTalk | 32 并发运行 | 完成且无串扰 |
| 性能预算 | 千节点运行的 P95 延迟在预算内 | ThousandNodeRuns_KeepP95LatencyWithinBudget | 一千节点 | P95 达标 |
| 性能预算 | 两千节点运行的分配与 Gen2 在预算内 | TwoThousandNodeRun_StaysWithinAllocationAndGen2Budgets | 两千节点 | 分配与 GC 达标 |
| 状态同步 | 运行结束释放节点根引用 | FinishedRun_DoesNotRootItsNodes | 完成运行 | 节点可被回收 |
| 压力长稳 | 十万节点线性链在预算内运行一次 | LinearChain_OfOneHundredThousandNodes_RunsOnceWithinBudget | 十万节点 | 预算内完成 |
| 压力长稳 | 4096 宽分支受 64 上限约束 | FanOut_Of4096Branches_HonorsACapOf64 | 4096 分支 | 并发上限为 64 |
| 压力长稳 | 128 个并发运行全部完成 | OneHundredTwentyEightConcurrentRuns_AllComplete | 128 并发运行 | 全部完成 |
| 性能预算 | 注册十万个不同输出保持线性复杂度 | RegisteringOneHundredThousandDistinctOutputs_StaysLinear | 十万输出 | 耗时线性 |
| 压力长稳 | 固定种子随机故障终止每个运行并报告失败 | SeededFaults_TerminateEveryRun_AndReportEveryFailure | 固定种子故障 | 全部终止且失败上报 |
| 压力长稳 | 取消宽扇出结束全部分支 | CancellingAWideFanOut_EndsEveryBranch | 取消宽扇出 | 各分支结束 |
| 异常处理 | 抛异常节点精确重试并补偿其前驱 | AThrowingNode_IsRetriedExactlyAndItsPredecessorsAreCompensated | 节点抛异常 | 重试次数准确且前驱补偿 |
| 压力长稳 | 取消风暴结束所有被阻塞运行 | CancellationStorm_EndsEveryBlockedRun | 取消风暴 | 全部结束 |
| 异常处理 | 千节点运行中观察者抛异常不改结果 | AThrowingSink_DuringAThousandNodeRun_DoesNotChangeTheOutcome | 观察者抛异常 | 运行结果不变 |
| 异常处理 | 千节点运行中检查点存储抛异常不停止运行 | AThrowingCheckpointStore_DuringAThousandNodeRun_DoesNotStopTheRun | 存储抛异常 | 运行完成 |
| 状态同步 | 重试共用同一个幂等键 | Retries_ShareOneKey | 重试 | 每次重试同一键 |
| 状态同步 | 恢复运行保持原幂等键 | Resume_KeepsTheKey | 恢复 | 键保持不变 |
| 异常处理 | 运行超时把挂起运行收尾为超时 | RunTimeout_EndsAHangingRun_AsTimedOut | 运行超时 | 状态为超时 |
| 异常处理 | 节点超时重试后失败 | NodeTimeout_IsRetried_ThenFails | 节点超时 | 重试后失败 |
| 异常处理 | 负超时值被拒绝 | NegativeTimeouts_AreRejected | 超时小于零 | 拒绝 |
| 并发竞态 | 并发保存与加载不会暴露撕裂检查点 | ConcurrentSavesAndLoads_NeverExposeATornCheckpoint | 并发读写 | 检查点始终完整 |
| 异常处理 | 截断的检查点文件报告损坏 | TruncatedFile_IsReportedAsCorrupt | 截断文件 | 报告损坏 |
| 异常处理 | 空文件表示未保存内容 | EmptyFile_MeansNothingWasSaved | 空文件 | 报告未保存 |
| 状态同步 | 两种写模式产生相同字节 | BothWriteModes_ProduceTheSameBytes | 两种写模式 | 字节一致 |
| 性能预算 | 大检查点卸载写保持在分配预算内 | OffloadedLargeCheckpoint_StaysWithinAllocationBudget | 大检查点 | 分配达标 |
| 状态同步 | 间隔为十时每完成十个节点保存一次 | IntervalOfTen_SavesEveryTenCompletedNodes | interval=10 | 每十节点保存 |
| 异常处理 | 保存间隔小于一被拒绝 | AnIntervalBelowOne_IsRejected | interval=0 | 拒绝 |
| 状态同步 | 保存失败后恢复只重驱未写入的节点 | AResumeAfterAFailedSave_ReDrivesTheNodeThatWasNotWritten | 失败后恢复 | 只重驱未写节点 |
| 安全权限 | 指定运行标识的存储拒绝其他运行 | AStoreWithAnExpectedRunId_RefusesAnotherRun | 不同运行标识 | 拒绝 |
| 状态同步 | 锁文件被占用使保存在预算内失败 | AHeldLockFile_MakesASaveFailWithinTheConfiguredBudget | 占用锁 | 预算内失败 |
| 兼容性 | 无版本历史文档被接受并归一化为当前版本 | LegacyDocument_IsAcceptedByTextAndFile_AndNormalized | 无版本 JSON | 归一化成功 |
| 异常处理 | 高于当前或负版本被文本与文件入口拒绝 | FutureOrNegativeVersion_IsRejectedByBothEntries | 99 与 -1 | 拒绝 |
| 并发竞态 | 同一键并发 TryBegin 只有一个胜者 | ConcurrentTryBegin_OnOneKey_HasOneWinner | 并发同键 | 唯一胜者 |
| 状态同步 | 文件账本跨实例往返保留 | FileLedger_RoundTripsAcrossInstances | 两个实例 | 数据一致 |
| 异常处理 | 截断文档不会静默生成部分图 | TruncatedDocuments_NeverProduceASilentlyPartialGraph | 截断文档 | 报告损坏 |
| 状态同步 | 被强杀运行从最后耐久检查点恢复 | AKilledRun_ResumesFromTheLastDurableCheckpoint | 强杀 | 从最后检查点继续 |
| 状态同步 | 提交决策前强杀回滚并重驱节点 | KilledBeforeTheCommitDecision_RollsBack_AndRedrivesTheNode | 提交前强杀 | 回滚并重驱 |
| 状态同步 | 提交决策后强杀提交且不重驱 | KilledAfterTheCommitDecision_CommitsWithoutRedriving | 提交后强杀 | 提交不重驱 |
| 压力长稳 | 混合负载下堆不增长且线程不搁浅 | MixedWorkload_DoesNotGrowTheHeapOrStrandThreads | 长稳负载 | 堆与线程稳定 |
