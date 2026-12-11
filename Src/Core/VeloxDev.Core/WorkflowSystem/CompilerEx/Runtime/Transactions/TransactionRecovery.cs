namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 恢复（持久化 store + 崩溃重启）由 Part 3 实现。这里只留类型占位，避免调用方在 Part 2 就依赖一个
// 不存在的恢复语义：TransactionCoordinator.RecoverAsync 返回空报告，不读写任何记录。
internal static class TransactionRecovery
{
}
