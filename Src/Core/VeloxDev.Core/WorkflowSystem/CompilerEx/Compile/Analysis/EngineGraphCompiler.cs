using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 把 IExecutionPlan 的组件拓扑压成不可变的引擎图：节点/边两趟线性遍历，槽 id 按边顺序再按节点槽分配，
// 缺失的 NodePlan 只合成一次，归档计划缺 LoopPath 时从区域体反推。结果只读，不入归档、不进检查点。
internal static class EngineGraphCompiler
{
    // 测试用：一趟构建里两趟边遍历与一趟节点计划遍历的实际次数，用来钉住是线性而不是每节点扫边。
    // 线程静态：方法级并行下，别的测试的构建不能覆盖本线程刚测出的计数。
    [ThreadStatic] private static int lastNodeVisits;

    [ThreadStatic] private static int lastEdgeVisits;

    internal static int LastNodeVisits => lastNodeVisits;

    internal static int LastEdgeVisits => lastEdgeVisits;

    // 已挂好引擎图的计划直接复用；外部计划交给它自己的 IEngineGraphPlan，否则当场构建。
    internal static EngineGraph Build(IExecutionPlan plan)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        if (plan is GraphPlan graphPlan)
        {
            if (graphPlan.EngineGraphOrNull is { } cached) return cached;
            var built = BuildCore(graphPlan);
            graphPlan.AttachEngineGraph(built);
            return built;
        }

        if (plan is IEngineGraphPlan external) return external.EngineGraph;

        return BuildCore(plan);
    }

    internal static EngineGraph BuildCore(IExecutionPlan plan)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        lastNodeVisits = 0;
        lastEdgeVisits = 0;

        var nodes = plan.Nodes;
        var nodeCount = nodes.Count;
        var nodeIndex = new Dictionary<INodeComponent, int>(
            nodeCount, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        for (var i = 0; i < nodeCount; i++)
        {
            var node = nodes[i];
            if (node is not null && !nodeIndex.ContainsKey(node)) nodeIndex[node] = i;
        }

        var planEdges = plan.Edges;
        var edgeCount = planEdges.Count;
        var edgeIds = new int[edgeCount];
        var senderNodes = new int[edgeCount];
        var receiverNodes = new int[edgeCount];
        var incomingCount = new int[nodeCount];
        var outgoingCount = new int[nodeCount];
        var edgeCapacity = edgeCount;

        // 第一趟：解析端点、统计度数。端点不在节点表里的边保留但不出现在邻接表（防御损坏计划）。
        for (var ei = 0; ei < edgeCount; ei++)
        {
            lastEdgeVisits++;
            var edge = planEdges[ei];
            var edgeId = edge.Id;
            edgeIds[ei] = edgeId;
            if (edgeId + 1 > edgeCapacity) edgeCapacity = edgeId + 1;

            var sender = edge.Sender is { } senderNode && nodeIndex.TryGetValue(senderNode, out var senderId)
                ? senderId
                : -1;
            var receiver = edge.Receiver is { } receiverNode && nodeIndex.TryGetValue(receiverNode, out var receiverId)
                ? receiverId
                : -1;
            senderNodes[ei] = sender;
            receiverNodes[ei] = receiver;

            if (sender >= 0) outgoingCount[sender]++;
            if (receiver >= 0) incomingCount[receiver]++;
        }

        var incomingEdges = new int[nodeCount][];
        var outgoingEdges = new int[nodeCount][];
        for (var i = 0; i < nodeCount; i++)
        {
            incomingEdges[i] = incomingCount[i] == 0 ? Array.Empty<int>() : new int[incomingCount[i]];
            outgoingEdges[i] = outgoingCount[i] == 0 ? Array.Empty<int>() : new int[outgoingCount[i]];
        }

        var incomingCursor = new int[nodeCount];
        var outgoingCursor = new int[nodeCount];

        var slotIndex = new Dictionary<ISlotComponent, int>(
            WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        var slotBuilders = new List<SlotBuilder>();
        var senderOfEdge = new int[edgeCapacity];
        var conditionalOfEdge = new bool[edgeCapacity];
        var orderedEdges = new EngineEdge[edgeCount];
        var edgesById = new EngineEdge?[edgeCapacity];
        for (var i = 0; i < edgeCapacity; i++) senderOfEdge[i] = -1;

        // 第二趟：填邻接表、按首次出现分配槽 id、发射引擎边。
        for (var ei = 0; ei < edgeCount; ei++)
        {
            lastEdgeVisits++;
            var edge = planEdges[ei];
            var edgeId = edgeIds[ei];
            var sender = senderNodes[ei];
            var receiver = receiverNodes[ei];

            if ((uint)edgeId < (uint)edgeCapacity)
            {
                senderOfEdge[edgeId] = sender;
                conditionalOfEdge[edgeId] = edge.IsConditional;
            }

            if (sender >= 0) outgoingEdges[sender][outgoingCursor[sender]++] = edgeId;
            if (receiver >= 0) incomingEdges[receiver][incomingCursor[receiver]++] = edgeId;

            var senderSlotId = edge.SenderSlot is { } senderSlot
                ? ResolveSlot(senderSlot, sender, isSource: true, edgeId, nodeIndex, slotIndex, slotBuilders)
                : -1;
            var receiverSlotId = edge.ReceiverSlot is { } receiverSlot
                ? ResolveSlot(receiverSlot, receiver, isSource: false, edgeId, nodeIndex, slotIndex, slotBuilders)
                : -1;

            var engineEdge = new EngineEdge(
                edgeId,
                edge.Key,
                sender,
                receiver,
                senderSlotId,
                receiverSlotId,
                edge.RouteKey,
                edge.IsConditional,
                edge.IsBackEdge,
                edge.RequiresRuntimeValidation,
                edge.LoopRegionId);

            orderedEdges[ei] = engineEdge;
            if ((uint)edgeId < (uint)edgeCapacity) edgesById[edgeId] = engineEdge;
        }

        // 节点自带的槽在边之后分配 id；节点槽列表是归属的权威来源。
        for (var i = 0; i < nodeCount; i++)
        {
            var slots = nodes[i]?.Slots;
            if (slots is null) continue;

            foreach (var slot in slots)
            {
                if (slot is null) continue;
                if (!slotIndex.TryGetValue(slot, out var slotId))
                {
                    slotId = slotBuilders.Count;
                    slotIndex[slot] = slotId;
                    slotBuilders.Add(new SlotBuilder { Channel = slot.Channel });
                }

                slotBuilders[slotId].OwnerNodeId = i;
            }
        }

        var engineSlots = new EngineSlot[slotBuilders.Count];
        var slotsByNode = new List<int>[nodeCount];
        for (var i = 0; i < nodeCount; i++) slotsByNode[i] = new List<int>();

        for (var slotId = 0; slotId < slotBuilders.Count; slotId++)
        {
            var builder = slotBuilders[slotId];
            var role = EngineSlotRole.None;
            if (builder.IsSource) role |= EngineSlotRole.Source;
            if (builder.IsTarget) role |= EngineSlotRole.Target;

            engineSlots[slotId] = new EngineSlot(
                slotId,
                builder.OwnerNodeId,
                role,
                builder.Channel,
                builder.IncomingEdges.ToArray(),
                builder.OutgoingEdges.ToArray());

            if (builder.OwnerNodeId >= 0 && builder.OwnerNodeId < nodeCount)
                slotsByNode[builder.OwnerNodeId].Add(slotId);
        }

        // 区域成员与 entry 成员一次建好，节点计划缺失/归档计划缺路径时都能直接反推。
        var loops = plan.Loops;
        var regionCount = loops.Count;
        var regionIdsByNode = new List<int>[nodeCount];
        var entriesByNode = new HashSet<int>[nodeCount];
        var regionDepthById = new Dictionary<int, int>(regionCount);
        var headerRegionOfNode = new int[nodeCount];
        var regionCapacity = regionCount;
        for (var i = 0; i < nodeCount; i++) headerRegionOfNode[i] = -1;

        for (var ri = 0; ri < regionCount; ri++)
        {
            var region = loops[ri];
            regionDepthById[region.Id] = region.Depth;
            if (region.Id + 1 > regionCapacity) regionCapacity = region.Id + 1;

            if (region.Header is { } header &&
                nodeIndex.TryGetValue(header, out var headerId) &&
                headerRegionOfNode[headerId] < 0)
            {
                headerRegionOfNode[headerId] = region.Id;
            }

            foreach (var bodyNode in region.Body)
            {
                if (bodyNode is null || !nodeIndex.TryGetValue(bodyNode, out var bodyId)) continue;
                (regionIdsByNode[bodyId] ??= new List<int>()).Add(region.Id);
            }

            foreach (var entry in region.Entries)
            {
                foreach (var bodyNode in entry.Body)
                {
                    if (bodyNode is null || !nodeIndex.TryGetValue(bodyNode, out var bodyId)) continue;
                    (entriesByNode[bodyId] ??= new HashSet<int>()).Add(entry.Id);
                }
            }
        }

        var engineNodes = new EngineNode[nodeCount];
        for (var i = 0; i < nodeCount; i++)
        {
            lastNodeVisits++;
            var node = nodes[i];
            NodePlan? nodePlan = null;
            if (node is not null) plan.TryGetNodePlan(node, out nodePlan);

            var incoming = incomingEdges[i];
            var outgoing = outgoingEdges[i];

            var joinPolicy = nodePlan?.JoinPolicy
                ?? (incoming.Length > 1 ? JoinPolicyKind.WaitAll : JoinPolicyKind.Single);
            var activation = nodePlan?.Activation ?? BuildActivation(incoming, conditionalOfEdge);
            var isSink = nodePlan?.IsSink ?? (outgoing.Length == 0);
            var order = nodePlan?.Order ?? i;

            var inputNodes = ResolveInputNodes(nodePlan, incoming, senderOfEdge, nodeIndex);
            var loopPath = ResolveLoopPath(nodePlan, i, regionIdsByNode, regionDepthById);
            var loopEntryIds = ResolveLoopEntryIds(nodePlan, i, entriesByNode);
            var innermost = loopPath.Length > 0 ? loopPath[loopPath.Length - 1] : -1;
            var headerRegion = nodePlan is { LoopHeaderRegionId: >= 0 }
                ? nodePlan.LoopHeaderRegionId
                : headerRegionOfNode[i];

            engineNodes[i] = new EngineNode(
                i,
                order,
                incoming,
                outgoing,
                inputNodes,
                slotsByNode[i].ToArray(),
                loopPath,
                innermost,
                headerRegion,
                loopEntryIds,
                joinPolicy,
                activation,
                isSink);
        }

        var childRegions = new List<int>[regionCount];
        var regionListIndexById = new Dictionary<int, int>(regionCount);
        for (var ri = 0; ri < regionCount; ri++)
        {
            childRegions[ri] = new List<int>();
            regionListIndexById[loops[ri].Id] = ri;
        }

        for (var ri = 0; ri < regionCount; ri++)
        {
            var parentId = loops[ri].ParentId;
            if (parentId >= 0 && regionListIndexById.TryGetValue(parentId, out var parentIndex))
                childRegions[parentIndex].Add(loops[ri].Id);
        }

        var engineRegions = new EngineLoopRegion[regionCount];
        var regionsById = new EngineLoopRegion?[regionCapacity];

        for (var ri = 0; ri < regionCount; ri++)
        {
            var region = loops[ri];
            var entries = new EngineLoopEntry[region.Entries.Count];
            for (var ei = 0; ei < entries.Length; ei++)
            {
                var entry = region.Entries[ei];
                entries[ei] = new EngineLoopEntry(
                    entry.Id,
                    NodeIdOf(entry.Header, nodeIndex),
                    MapNodes(entry.Body, nodeIndex),
                    EdgeIdsOf(entry.BackEdges),
                    CopyIds(entry.ParentEntryIds),
                    entry.MaxIterations,
                    entry.Policy);
            }

            var engineRegion = new EngineLoopRegion(
                region.Id,
                NodeIdOf(region.Header, nodeIndex),
                region.ParentId,
                region.Depth,
                region.Kind,
                MapNodes(region.Body, nodeIndex),
                EdgeIdsOf(region.BackEdges),
                childRegions[ri].ToArray(),
                entries,
                region.MaxIterations,
                region.Policy);

            engineRegions[ri] = engineRegion;
            if ((uint)region.Id < (uint)regionCapacity) regionsById[region.Id] = engineRegion;
        }

        return new EngineGraph(
            plan.Mode,
            plan.Capabilities,
            engineNodes,
            engineSlots,
            orderedEdges,
            engineRegions,
            edgesById,
            regionsById);
    }

    // 槽 id 首次在边里出现时分配；归属先取 Parent，取不到再用边端点。
    private static int ResolveSlot(
        ISlotComponent slot,
        int fallbackNodeId,
        bool isSource,
        int edgeId,
        Dictionary<INodeComponent, int> nodeIndex,
        Dictionary<ISlotComponent, int> slotIndex,
        List<SlotBuilder> slotBuilders)
    {
        if (!slotIndex.TryGetValue(slot, out var slotId))
        {
            slotId = slotBuilders.Count;
            slotIndex[slot] = slotId;
            slotBuilders.Add(new SlotBuilder { Channel = slot.Channel });
        }

        var builder = slotBuilders[slotId];
        if (isSource)
        {
            builder.IsSource = true;
            builder.OutgoingEdges.Add(edgeId);
        }
        else
        {
            builder.IsTarget = true;
            builder.IncomingEdges.Add(edgeId);
        }

        if (builder.OwnerNodeId < 0)
        {
            if (slot.Parent is { } parent && nodeIndex.TryGetValue(parent, out var ownerId))
                builder.OwnerNodeId = ownerId;
            else if (fallbackNodeId >= 0)
                builder.OwnerNodeId = fallbackNodeId;
        }

        return slotId;
    }

    // 计划自带输入节点时按它映射；否则按入边首次出现顺序取去重后的发送端。
    private static int[] ResolveInputNodes(
        NodePlan? nodePlan,
        int[] incomingEdgeIds,
        int[] senderOfEdge,
        Dictionary<INodeComponent, int> nodeIndex)
    {
        if (nodePlan is not null && nodePlan.InputNodes.Count > 0)
        {
            var mapped = new List<int>(nodePlan.InputNodes.Count);
            var seen = new HashSet<int>();
            foreach (var inputNode in nodePlan.InputNodes)
            {
                if (inputNode is null || !nodeIndex.TryGetValue(inputNode, out var inputId)) continue;
                if (seen.Add(inputId)) mapped.Add(inputId);
            }

            if (mapped.Count > 0) return mapped.ToArray();
        }

        var result = new List<int>(incomingEdgeIds.Length);
        var distinct = new HashSet<int>();
        foreach (var edgeId in incomingEdgeIds)
        {
            if ((uint)edgeId >= (uint)senderOfEdge.Length) continue;
            var senderId = senderOfEdge[edgeId];
            if (senderId >= 0 && distinct.Add(senderId)) result.Add(senderId);
        }

        return result.ToArray();
    }

    // 计划路径优先；归档计划没带路径时按包含该节点的区域体深度反推，外层在前。
    private static int[] ResolveLoopPath(
        NodePlan? nodePlan,
        int nodeId,
        List<int>[] regionIdsByNode,
        Dictionary<int, int> regionDepthById)
    {
        if (nodePlan is not null && nodePlan.LoopPath.Count > 0) return CopyIds(nodePlan.LoopPath);

        var memberships = regionIdsByNode[nodeId];
        if (memberships is null || memberships.Count == 0) return Array.Empty<int>();

        var distinct = new List<int>(memberships.Count);
        var seen = new HashSet<int>();
        foreach (var regionId in memberships)
            if (seen.Add(regionId)) distinct.Add(regionId);

        distinct.Sort((left, right) =>
        {
            var leftDepth = regionDepthById.TryGetValue(left, out var ld) ? ld : -1;
            var rightDepth = regionDepthById.TryGetValue(right, out var rd) ? rd : -1;
            return leftDepth != rightDepth ? leftDepth.CompareTo(rightDepth) : left.CompareTo(right);
        });

        return distinct.ToArray();
    }

    private static int[] ResolveLoopEntryIds(
        NodePlan? nodePlan,
        int nodeId,
        HashSet<int>[] entriesByNode)
    {
        if (nodePlan is not null && nodePlan.LoopEntryIds.Count > 0) return CopyIds(nodePlan.LoopEntryIds);

        var entries = entriesByNode[nodeId];
        if (entries is null || entries.Count == 0) return Array.Empty<int>();

        var ids = new int[entries.Count];
        entries.CopyTo(ids);
        Array.Sort(ids);
        return ids;
    }

    // 合成节点计划时的激活掩码：按入边计划序标记条件边，与执行器的旧回落一致。
    private static ActivationMask BuildActivation(int[] incomingEdgeIds, bool[] conditionalOfEdge)
    {
        var mask = new ActivationMask(incomingEdgeIds.Length);
        for (var i = 0; i < incomingEdgeIds.Length; i++)
        {
            var edgeId = incomingEdgeIds[i];
            if ((uint)edgeId < (uint)conditionalOfEdge.Length && conditionalOfEdge[edgeId]) mask.Set(i);
        }

        return mask;
    }

    private static int NodeIdOf(INodeComponent? node, Dictionary<INodeComponent, int> nodeIndex)
        => node is not null && nodeIndex.TryGetValue(node, out var id) ? id : -1;

    private static int[] MapNodes(IReadOnlyList<INodeComponent> nodes, Dictionary<INodeComponent, int> nodeIndex)
    {
        if (nodes is null || nodes.Count == 0) return Array.Empty<int>();

        var result = new List<int>(nodes.Count);
        foreach (var node in nodes)
            if (node is not null && nodeIndex.TryGetValue(node, out var id)) result.Add(id);

        return result.ToArray();
    }

    private static int[] EdgeIdsOf(IReadOnlyList<PlanEdge> edges)
    {
        if (edges is null || edges.Count == 0) return Array.Empty<int>();

        var result = new int[edges.Count];
        for (var i = 0; i < edges.Count; i++) result[i] = edges[i].Id;
        return result;
    }

    private static int[] CopyIds(IReadOnlyList<int> values)
    {
        if (values is null || values.Count == 0) return Array.Empty<int>();

        var result = new int[values.Count];
        for (var i = 0; i < values.Count; i++) result[i] = values[i];
        return result;
    }

    private sealed class SlotBuilder
    {
        public int OwnerNodeId = -1;
        public SlotChannel Channel;
        public bool IsSource;
        public bool IsTarget;
        public readonly List<int> IncomingEdges = [];
        public readonly List<int> OutgoingEdges = [];
    }
}
