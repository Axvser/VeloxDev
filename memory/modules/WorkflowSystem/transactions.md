# WorkflowSystem — 外部副作用的两阶段提交

> 契约：`Src/Core/VeloxDev.Core/Interfaces/WorkflowSystem/Execution/Transactions/`
> 实现：`Src/Core/VeloxDev.Core/WorkflowSystem/CompilerEx/Runtime/Transactions/`
> 持久化：`Src/Extensions/VeloxDev.Extensions.Execution/Transactions/FileTransactionStore.cs`

## 边界：只覆盖显式登记的资源

引擎不扫描 helper、不推断副作用。节点要 2PC 就在节点体里显式 `WorkflowTransaction.Enlist(resource)`（没有事务作用域时抛错），或 `TryEnlist`（没有时返回 false）。没有匹配的 `IEnlistableResource` 就没有恰一次承诺；那就是默认的至少一次语义。

`IEnlistableResource.RollbackAsync` 必须容忍「还没 prepare」并幂等；`PrepareAsync` / `CommitAsync` 也必须幂等，恢复会重放它们。

## 状态机与写前日志

`TransactionRecord`（`[Archivable]`）一笔记一次尝试，`IdempotencyKey` 在重试间不变，`TransactionId` 每次尝试新生成（`IdempotencyKey:attempt:Guid`）。`ITransactionStore.SaveAsync` 是原子替换。

```text
Open → Preparing → Prepared → Committing → Committed
  └──────────────┴──────────────┴→ RollbackRequested → RolledBack
```

- `Committing` 是**持久决定点**：写进 store 之后永不回滚。
- commit 顺序：preparing 写盘 → 逐个 `PrepareAsync`（登记顺序）→ prepared 写盘 → committing 写盘 → 逐个 `CommitAsync` → committed 写盘。
- rollback 逆登记顺序，且对尚未 prepare 的资源也调用。
- 决定点之前超时/失败 = 回滚并抛 `TransactionPrepareException`；决定点之后失败 = 记录留在 `Committing`，抛 `TransactionCommitException(DecisionRecorded = true)`，节点重试策略**不得**重试，恢复会重试 commit。
- 决定点之后取消仍用 `CancellationToken.None` 提交。

## 驱动顺序

`DefaultNodeDriver.DriveCoreAsync`：算幂等键 → `BeginAsync`（已提交则 `IsReplay` 直接返回存储产物，不驱节点）→ 压入环境作用域 → gate/节点体 → 干净驱动先 `SetResult` + `CommitAsync`，再 `RegisterOutput` / 观察 / 检查点；失败驱动 `RollbackAsync`。commit 在 `RegisterOutput` 之前，「已提交但检查点未写」的驱动不会留下 `Completed` 记录。

`ITransactionHost` 由 `RuntimeContext` 实现、`BranchRuntimeContext` 转发；`CurrentTransactionId` 是分支本地。

## 恢复与租约

`RuntimeEngine.RunAsync` 在执行器之前调 `ITransactionCoordinator.RecoverAsync(runId)`：

| 载入状态 | 动作 |
|---|---|
| `Open` / `Preparing` / `Prepared` | 逆序回滚 |
| `Committing` | 重试 commit，完成后 `Committed` |
| `Committed` | 保留并进报告 |
| `RollbackRequested` | 重试回滚 |
| `RolledBack` / `Failed` / `Abandoned` | 终态，忽略 |

已提交记录经 `TransactionRecovery.MergeIntoCheckpoint` 补成 `Completed` + `Published = false` 的执行记录：节点不重驱，产物向出边补投一次。检查点已有同四元组记录时以检查点为准。恢复受 `TryAcquireRecoveryLeaseAsync(runId, lease)` 保护；拿不到租约整趟拒绝启动。

## 与补偿的分界

- 提交前失败：当前事务回滚，重定向看不到已立住的效果。
- 提交后又被更晚的失败/重定向撤销：2PC 不能反悔，走 `ICompensator`；`CompensationRecord` / `CompensationCheckpoint` / `NodeExecutionCheckpoint` 都带 `TransactionId`，补偿器可用它调资源的 `RollbackAsync`。
- 运行失败/取消的收尾只调 `ICompensator`（逆完成序），**不对 `Committed` 记录调** `ITransactionCoordinator.RollbackAsync`。

## 持久化与 DI

`FileTransactionStore` 一事务一文件（`<root>/<run>/<hash>.txn`，临时文件 + 刷盘 + 原子替换），按 run 的 `.lock` 串行化，恢复租约是持有中的独占文件句柄。测试用 `InMemoryTransactionStore`。

`WorkflowRunContext.Create` 在 run scope 同时解析 `TransactionOptions { Enabled, CallTimeout, RecoveryLease, MaxCommitRetries }` 与 `ITransactionStore`；两者齐备才创建 `TransactionCoordinator`，缺一个就保持无事务的至少一次。`TransactionOptions.Enabled` 是总开关。

## 恰一次到底到哪

- **状态级**：`NodeExecutionCheckpoint` 的 `(NodeKey, RegionPath, Iteration, PassEpoch)` 记录不重驱。
- **效果级**：只对显式登记的 `IEnlistableResource` 成立 —— 崩溃在 `Committing` 之后由恢复提交，在之前由恢复回滚。
- 没登记的效果、`Failed` / `RolledBack` 之后的重试、以及未被资源覆盖的外部写入，仍可能重复。

## 测试

`Src/Test/Unit/Core/VeloxDev.Core.Test/WorkflowSystem/CompilerEx/Plan/Transactions/`：契约、driver 顺序、prepare/commit 失败、决定点前后取消、崩溃恢复、replay、重试 id 稳定性、重定向前后、文件 store 原子性与租约、检查点 `TransactionId` 往返、分支上下文转发、无 store 无作用域。Part 3 的 checkpoint/recovery 测试同时钉住 `Published = false` 记录的保留。
