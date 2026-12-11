using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 执行器在 Setup 里为一张 EngineGraph 建一次的运行期组件表：把引擎 id 映射回组件与检查点字符串键，
// 并为公开的 INodeDriver / IJoinPolicy / ILoopPolicy 契约缓存只读适配视图。
// 只缓存结构：handler / compensator / INodeFreeMode 的分辨结果一概不缓存（helper 可被 SetHelper 替换）。
internal sealed class EngineComponentTable
{
    private EngineComponentTable(
        INodeComponent[] nodesByEngineId,
        ISlotComponent?[] slotsByEngineId,
        Dictionary<INodeComponent, int> nodeIdByComponent,
        int[] nodeIdByOrder,
        string[] nodeKeys,
        string[] edgeKeys,
        string[] regionPathKeys,
        string[] entryPathKeys,
        Dictionary<string, int> nodeIdByKey,
        Dictionary<string, int> edgeIdByKey,
        Dictionary<string, int> regionIdByPathKey,
        Dictionary<string, int> entryIdByPathKey,
        Dictionary<INodeComponent, string> nodeKeyByComponent,
        NodePlan[] driverPlans,
        NodePlan[] joinPlans,
        PlanEdge[][] incomingEdgeViews,
        LoopRegion[] regionViews,
        LoopRegion[] entryViews,
        HashSet<int>[] regionBodySets,
        HashSet<int>[] entryBodySets,
        int[] regionMinOrder,
        int edgeCapacity,
        int regionCapacity,
        int entryCapacity)
    {
        NodesByEngineId = nodesByEngineId;
        SlotsByEngineId = slotsByEngineId;
        NodeIdByComponent = nodeIdByComponent;
        NodeIdByOrder = nodeIdByOrder;
        NodeKeys = nodeKeys;
        EdgeKeys = edgeKeys;
        RegionPathKeys = regionPathKeys;
        EntryPathKeys = entryPathKeys;
        NodeIdByKey = nodeIdByKey;
        EdgeIdByKey = edgeIdByKey;
        RegionIdByPathKey = regionIdByPathKey;
        EntryIdByPathKey = entryIdByPathKey;
        NodeKeyByComponent = nodeKeyByComponent;
        DriverPlans = driverPlans;
        JoinPlans = joinPlans;
        IncomingEdgeViews = incomingEdgeViews;
        RegionViews = regionViews;
        EntryViews = entryViews;
        RegionBodySets = regionBodySets;
        EntryBodySets = entryBodySets;
        RegionMinOrder = regionMinOrder;
        EdgeCapacity = edgeCapacity;
        RegionCapacity = regionCapacity;
        EntryCapacity = entryCapacity;
    }

    // 引擎 id → 组件。计划里缺失的节点保持 null。
    public INodeComponent[] NodesByEngineId { get; }

    // 引擎槽 id → 槽组件。槽 id 由边首次出现分配；没有边引用的节点槽保持 null。
    public ISlotComponent?[] SlotsByEngineId { get; }

    // 组件 → 引擎 id，引用相等，建表时使用。
    public Dictionary<INodeComponent, int> NodeIdByComponent { get; }

    // NodePlan.Order → 引擎 id；-1 表示没有节点使用该 Order。
    public int[] NodeIdByOrder { get; }

    public string[] NodeKeys { get; }

    public string[] EdgeKeys { get; }

    // region id → 检查点路径键（headerKey / innerHeaderKey）。
    public string[] RegionPathKeys { get; }

    // entry id → 检查点路径键（regionPath@entryHeaderKey）。
    public string[] EntryPathKeys { get; }

    public Dictionary<string, int> NodeIdByKey { get; }

    public Dictionary<string, int> EdgeIdByKey { get; }

    public Dictionary<string, int> RegionIdByPathKey { get; }

    public Dictionary<string, int> EntryIdByPathKey { get; }

    // 产物归一化只需要这张组件 → 节点键的表。
    public Dictionary<INodeComponent, string> NodeKeyByComponent { get; }

    // INodeDriver 的视图：只带 Order，与迁移前 DriverPlan(plan) 的形状一致。
    public NodePlan[] DriverPlans { get; }

    // IJoinPolicy 的视图：Order + InputNodes（组件），保留策略可读的完整计划形状。
    public NodePlan[] JoinPlans { get; }

    // IJoinPolicy 的入边视图，按引擎节点 id 索引；元素是计划边，Id 即引擎边 id。
    public PlanEdge[][] IncomingEdgeViews { get; }

    // ILoopPolicy 的区域视图，按区域 id 索引。
    public LoopRegion[] RegionViews { get; }

    // ILoopPolicy 的 entry 视图，按 entry id 索引。
    public LoopRegion[] EntryViews { get; }

    // 区域体的引擎节点 id 集合，O(1) 成员判断。
    public HashSet<int>[] RegionBodySets { get; }

    // entry 体的引擎节点 id 集合。
    public HashSet<int>[] EntryBodySets { get; }

    // 区域体内最小 Order，顶层区域按它排序。
    public int[] RegionMinOrder { get; }

    public int EdgeCapacity { get; }

    public int RegionCapacity { get; }

    public int EntryCapacity { get; }

    public string NodeKeyOf(int nodeId)
    {
        if ((uint)nodeId < (uint)NodeKeys.Length && !string.IsNullOrEmpty(NodeKeys[nodeId])) return NodeKeys[nodeId];
        if ((uint)nodeId < (uint)NodesByEngineId.Length && NodesByEngineId[nodeId] is { } node)
            return node.GetType().Name;
        return "#" + nodeId.ToString();
    }

    public static EngineComponentTable Create(EngineGraph engine, IExecutionPlan plan)
    {
        if (engine is null) throw new ArgumentNullException(nameof(engine));
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        var nodeCount = engine.NodeCount;

        var edgeCapacity = 1;
        foreach (var edge in engine.Edges) edgeCapacity = Math.Max(edgeCapacity, edge.Id + 1);

        var regionCapacity = 1;
        foreach (var region in engine.Regions) regionCapacity = Math.Max(regionCapacity, region.Id + 1);

        var entryCapacity = 1;
        foreach (var region in engine.Regions)
            foreach (var entry in region.Entries) entryCapacity = Math.Max(entryCapacity, entry.Id + 1);

        var nodes = new INodeComponent[nodeCount];
        var nodeIdByComponent = new Dictionary<INodeComponent, int>(
            nodeCount, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < nodeCount && i < plan.Nodes.Count; i++)
        {
            var node = plan.Nodes[i];
            nodes[i] = node!;
            if (node is not null && !nodeIdByComponent.ContainsKey(node)) nodeIdByComponent[node] = i;
        }

        // 计划边按引擎边 id 归档；端点槽组件直接来自计划边，这就是边校验需要的全部槽映射。
        var planEdgeById = new PlanEdge?[edgeCapacity];
        foreach (var edge in plan.Edges)
            if ((uint)edge.Id < (uint)edgeCapacity) planEdgeById[edge.Id] = edge;

        var slots = new ISlotComponent?[engine.SlotCount];
        var edgeKeys = new string[edgeCapacity];
        var edgeIdByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var edge in engine.Edges)
        {
            edgeKeys[edge.Id] = edge.Key;
            if (!edgeIdByKey.ContainsKey(edge.Key)) edgeIdByKey[edge.Key] = edge.Id;

            if (planEdgeById[edge.Id] is not { } planEdge) continue;
            if ((uint)edge.SenderSlotId < (uint)slots.Length && planEdge.SenderSlot is { } senderSlot)
                slots[edge.SenderSlotId] = senderSlot;
            if ((uint)edge.ReceiverSlotId < (uint)slots.Length && planEdge.ReceiverSlot is { } receiverSlot)
                slots[edge.ReceiverSlotId] = receiverSlot;
        }

        // 节点键来自计划的规范序；引擎 id 就是 Nodes 下标，所以两种视图一一对应。
        var nodeKeys = new string[nodeCount];
        var nodeIdByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodeKeyByComponent = new Dictionary<INodeComponent, string>(
            nodeCount, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var (node, key) in ExecutionCheckpoint.NodesOf(plan))
        {
            nodeKeyByComponent[node] = key;
            if (!nodeIdByComponent.TryGetValue(node, out var nodeId)) continue;
            nodeKeys[nodeId] = key;
            if (!nodeIdByKey.ContainsKey(key)) nodeIdByKey[key] = nodeId;
        }

        var maxOrder = 0;
        foreach (var node in engine.Nodes)
            if (node.Order > maxOrder) maxOrder = node.Order;

        var nodeIdByOrder = new int[maxOrder + 1];
        for (var i = 0; i < nodeIdByOrder.Length; i++) nodeIdByOrder[i] = -1;
        for (var i = 0; i < nodeCount; i++)
        {
            var order = engine.Nodes[i].Order;
            if (order >= 0 && order < nodeIdByOrder.Length && nodeIdByOrder[order] < 0) nodeIdByOrder[order] = i;
        }

        // 适配套件：驱动只要 Order；汇合保留 InputNodes；区域/entry 缓存只读的 LoopRegion 视图。
        var driverPlans = new NodePlan[nodeCount];
        var joinPlans = new NodePlan[nodeCount];
        var incomingViews = new PlanEdge[nodeCount][];
        for (var i = 0; i < nodeCount; i++)
        {
            var engineNode = engine.Nodes[i];
            var component = nodes[i];
            driverPlans[i] = new NodePlan(component, engineNode.Order);

            var inputNodes = new List<INodeComponent>(engineNode.InputNodes.Count);
            foreach (var inputId in engineNode.InputNodes)
                if ((uint)inputId < (uint)nodes.Length && nodes[inputId] is { } inputNode)
                    inputNodes.Add(inputNode);

            joinPlans[i] = new NodePlan(
                component,
                engineNode.Order,
                inputNodes: inputNodes,
                joinPolicy: engineNode.JoinPolicy,
                activation: engineNode.Activation as ActivationMask,
                isSink: engineNode.IsSink);

            var incoming = new PlanEdge[engineNode.Incoming.Count];
            for (var e = 0; e < incoming.Length; e++) incoming[e] = planEdgeById[engineNode.Incoming[e]]!;
            incomingViews[i] = incoming;
        }

        var planRegionById = new Dictionary<int, LoopRegion>();
        foreach (var region in plan.Loops)
            if (!planRegionById.ContainsKey(region.Id)) planRegionById[region.Id] = region;

        var regionViews = new LoopRegion[regionCapacity];
        var entryViews = new LoopRegion[entryCapacity];
        var regionBodySets = new HashSet<int>[regionCapacity];
        var entryBodySets = new HashSet<int>[entryCapacity];
        var regionMinOrder = new int[regionCapacity];
        for (var i = 0; i < regionMinOrder.Length; i++) regionMinOrder[i] = int.MaxValue;

        foreach (var region in engine.Regions)
        {
            if (planRegionById.TryGetValue(region.Id, out var planRegion)) regionViews[region.Id] = planRegion;

            var body = new HashSet<int>();
            var minOrder = int.MaxValue;
            foreach (var nodeId in region.Body)
            {
                body.Add(nodeId);
                if ((uint)nodeId < (uint)nodeCount) minOrder = Math.Min(minOrder, engine.Nodes[nodeId].Order);
            }

            regionBodySets[region.Id] = body;
            regionMinOrder[region.Id] = minOrder;

            foreach (var entry in region.Entries)
            {
                var entryBody = new HashSet<int>();
                foreach (var nodeId in entry.Body) entryBody.Add(nodeId);
                entryBodySets[entry.Id] = entryBody;

                if (planRegion is not null)
                {
                    LoopEntry? planEntry = null;
                    foreach (var candidate in planRegion.Entries)
                    {
                        if (candidate.Id != entry.Id) continue;
                        planEntry = candidate;
                        break;
                    }

                    if (planEntry is not null)
                    {
                        entryViews[entry.Id] = new LoopRegion(
                            planEntry.Id,
                            planEntry.Header,
                            planEntry.Body,
                            planEntry.BackEdges,
                            planEntry.MaxIterations,
                            planEntry.Policy,
                            planRegion.Id,
                            0);
                    }
                }
            }
        }

        // 区域路径键：外层先算，内层才能拼出 outer/inner；重复路径只认第一次出现。
        var pathKeys = new string[regionCapacity];
        var regionIdByPathKey = new Dictionary<string, int>(StringComparer.Ordinal);
        var orderedRegions = new List<EngineLoopRegion>(engine.Regions.Count);
        foreach (var region in engine.Regions) orderedRegions.Add(region);
        orderedRegions.Sort(static (left, right) =>
        {
            var depth = left.Depth.CompareTo(right.Depth);
            return depth != 0 ? depth : left.Id.CompareTo(right.Id);
        });

        foreach (var region in orderedRegions)
        {
            var headerKey = NodeKeyFor(region.HeaderNodeId, nodes, nodeKeys);
            var pathKey = region.ParentId >= 0 &&
                          (uint)region.ParentId < (uint)pathKeys.Length &&
                          !string.IsNullOrEmpty(pathKeys[region.ParentId])
                ? pathKeys[region.ParentId] + "/" + headerKey
                : headerKey;

            pathKeys[region.Id] = pathKey;
            if (!regionIdByPathKey.ContainsKey(pathKey)) regionIdByPathKey[pathKey] = region.Id;
        }

        // entry 路径键：regionPath@entryHeaderKey；自然区域没有 entry。
        var entryKeys = new string[entryCapacity];
        var entryIdByPathKey = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var region in engine.Regions)
        {
            if (region.Kind == LoopRegionKind.Natural) continue;
            if ((uint)region.Id >= (uint)pathKeys.Length || pathKeys[region.Id] is null) continue;

            foreach (var entry in region.Entries)
            {
                var entryHeaderKey = NodeKeyFor(entry.HeaderNodeId, nodes, nodeKeys);
                var entryKey = pathKeys[region.Id] + "@" + entryHeaderKey;
                entryKeys[entry.Id] = entryKey;
                if (!entryIdByPathKey.ContainsKey(entryKey)) entryIdByPathKey[entryKey] = entry.Id;
            }
        }

        return new EngineComponentTable(
            nodes,
            slots,
            nodeIdByComponent,
            nodeIdByOrder,
            nodeKeys,
            edgeKeys,
            pathKeys,
            entryKeys,
            nodeIdByKey,
            edgeIdByKey,
            regionIdByPathKey,
            entryIdByPathKey,
            nodeKeyByComponent,
            driverPlans,
            joinPlans,
            incomingViews,
            regionViews,
            entryViews,
            regionBodySets,
            entryBodySets,
            regionMinOrder,
            edgeCapacity,
            regionCapacity,
            entryCapacity);
    }

    private static string NodeKeyFor(int nodeId, INodeComponent[] nodes, string[] nodeKeys)
    {
        if ((uint)nodeId < (uint)nodeKeys.Length && !string.IsNullOrEmpty(nodeKeys[nodeId])) return nodeKeys[nodeId];
        if ((uint)nodeId < (uint)nodes.Length && nodes[nodeId] is { } node) return node.GetType().Name;
        return "#" + nodeId.ToString();
    }
}
