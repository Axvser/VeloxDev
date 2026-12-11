using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 崩溃恢复把已提交事务的产物补回检查点：节点不重驱，产物以「未投递」状态补投一次。
// 合并只加记录、不改拓扑指纹；同一四元组已有 Completed/Skipped 记录时以检查点为准。
internal static class TransactionRecovery
{
    // resumeFrom 为空时按计划合成一份只有指纹与已提交记录的检查点；否则把缺的记录补进现有检查点。
    internal static ExecutionCheckpoint MergeIntoCheckpoint(
        GraphPlan plan,
        string runId,
        ExecutionCheckpoint? resumeFrom,
        IReadOnlyList<TransactionRecord> committed,
        int attempt)
    {
        var nodes = ExecutionCheckpoint.NodesOf(plan);

        ExecutionCheckpoint checkpoint;
        if (resumeFrom is null)
        {
            // 没有检查点时按计划合成指纹。趟次取「新运行的第 1 趟」与已提交记录里最高的 PassEpoch：
            // 崩溃可能发生在重定向之后，按低趟次合成会让那些记录通不过执行器的同趟过滤。
            var epoch = attempt;
            foreach (var transaction in committed)
                if (transaction is not null && transaction.PassEpoch > epoch) epoch = transaction.PassEpoch;

            var shape = new List<string>(nodes.Count);
            var types = new List<string>(nodes.Count);
            foreach (var entry in nodes)
            {
                shape.Add(entry.Key);
                types.Add(entry.Node.GetType().Name);
            }

            var edgeShape = new List<string>(plan.Edges.Count);
            foreach (var edge in plan.Edges) edgeShape.Add(edge.Key);

            checkpoint = new ExecutionCheckpoint
            {
                FormatVersion = ExecutionCheckpoint.CurrentFormatVersion,
                RunId = runId,
                Attempt = epoch,
                PassEpoch = epoch,
                Mode = (int)plan.Mode,
                Shape = shape,
                Types = types,
                EdgeShape = edgeShape,
            };
        }
        else
        {
            checkpoint = resumeFrom;

            // 旧 v3 文档没有执行记录：先合成，否则下面一加记录，执行器的迁移就会整段跳过。
            if (checkpoint.NodeExecutions.Count == 0 &&
                (checkpoint.Outputs.Count > 0 || checkpoint.ActivationStates.Count > 0))
            {
                ExecutionCheckpoint.UpgradeToV3(checkpoint, CoordinatesResolver(plan, checkpoint));
            }
        }

        var settled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in checkpoint.NodeExecutions)
        {
            if (record.State != (int)NodeExecutionState.Completed &&
                record.State != (int)NodeExecutionState.Skipped)
            {
                continue;
            }

            settled.Add(NodeExecutionRecord.KeyOf(
                record.NodeKey, record.RegionPath, record.Iteration, record.PassEpoch));
        }

        foreach (var transaction in committed)
        {
            if (transaction is null) continue;

            var key = NodeExecutionRecord.KeyOf(
                transaction.NodeKey, transaction.RegionPath, transaction.Iteration, transaction.PassEpoch);
            if (!settled.Add(key)) continue;   // 检查点已有的记录优先

            checkpoint.NodeExecutions.Add(new NodeExecutionCheckpoint
            {
                NodeKey = transaction.NodeKey,
                RegionPath = transaction.RegionPath,
                Iteration = transaction.Iteration,
                PassEpoch = transaction.PassEpoch,
                State = (int)NodeExecutionState.Completed,
                Output = transaction.HasResult ? transaction.Result : null,
                // 未投递：执行器把产物补投到出边，但不重驱节点。
                Published = false,
                TransactionId = transaction.TransactionId,
            });
        }

        return checkpoint;
    }

    // 旧文档合成执行记录时补坐标：节点键 → 计划 → 最内层区域 → 路径键与已保存轮次。
    private static Func<string, (string RegionPath, int Iteration)> CoordinatesResolver(
        GraphPlan plan, ExecutionCheckpoint checkpoint)
    {
        var keyByNode = new Dictionary<INodeComponent, string>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        var nodePlans = new Dictionary<string, NodePlan>(StringComparer.Ordinal);
        foreach (var entry in ExecutionCheckpoint.NodesOf(plan))
        {
            keyByNode[entry.Node] = entry.Key;
            if (plan.TryGetNodePlan(entry.Node, out var nodePlan) && nodePlan is not null)
                nodePlans[entry.Key] = nodePlan;
        }

        var regionById = new Dictionary<int, LoopRegion>();
        foreach (var region in plan.Loops)
            if (!regionById.ContainsKey(region.Id)) regionById[region.Id] = region;

        var pathCache = new Dictionary<int, string>();
        string PathKeyOf(LoopRegion region)
        {
            if (pathCache.TryGetValue(region.Id, out var cached)) return cached;

            var headerKey = region.Header is not null && keyByNode.TryGetValue(region.Header, out var key)
                ? key
                : region.Header?.GetType().Name ?? "#" + region.Id;
            var path = region.ParentId >= 0 && regionById.TryGetValue(region.ParentId, out var parent)
                ? PathKeyOf(parent) + "/" + headerKey
                : headerKey;
            pathCache[region.Id] = path;
            return path;
        }

        return key =>
        {
            if (!nodePlans.TryGetValue(key, out var nodePlan) || nodePlan.LoopPath.Count == 0)
                return (string.Empty, 0);

            var regionId = nodePlan.LoopPath[nodePlan.LoopPath.Count - 1];
            if (!regionById.TryGetValue(regionId, out var region)) return (string.Empty, 0);

            var path = PathKeyOf(region);
            var iteration = checkpoint.RegionIterations.TryGetValue(path, out var saved) ? saved : 0;
            return (path, iteration);
        };
    }
}
