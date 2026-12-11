using System;
using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// Captures a compiled graph or a whole tree as a <see cref="WorkflowSnapshot"/>.
/// </summary>
/// <remarks>
/// Capture is linear in what it writes: <see cref="CaptureEngine"/> walks the plan's nodes and slots once, and
/// <see cref="CaptureFull"/> walks the tree once. Nothing follows a component reference, so a cyclic diagram is
/// captured in the same time as an acyclic one.
/// </remarks>
public static class WorkflowSnapshotBuilder
{
    /// <summary>
    /// Captures the executable subset of <paramref name="graph"/>: plan-referenced nodes and slots, their
    /// topology-free state, the plan and the checkpoint.
    /// </summary>
    /// <param name="graph">The compiled graph to capture.</param>
    /// <param name="checkpoint">The run's checkpoint, or <see langword="null"/> when there is none.</param>
    /// <param name="options">What to include; <see langword="null"/> includes everything.</param>
    /// <returns>The engine-scope snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="graph"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorkflowSnapshotException">The graph has no plan, or a component cannot be captured.</exception>
    public static WorkflowSnapshot CaptureEngine(
        CompiledGraph graph,
        ExecutionCheckpoint? checkpoint = null,
        SnapshotCaptureOptions? options = null)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));

        options ??= new SnapshotCaptureOptions();
        if (graph.Plan is not { } plan)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.PlanMissing,
                "The compiled graph carries no plan; an engine snapshot needs one.");
        }

        var nodes = plan.Nodes;
        var nodeIds = new Dictionary<INodeComponent, int>(
            nodes.Count, WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is not null && !nodeIds.ContainsKey(nodes[i])) nodeIds[nodes[i]] = i;
        }

        var slotIds = new Dictionary<ISlotComponent, int>(
            WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        var slotOrder = new List<ISlotComponent>();

        // 槽 id 先按边首次出现分配（引擎图是这么编号的），再按节点槽顺序补齐 —— 两个编号规则一致，
        // 同一个拓扑还原后引擎槽 id 不变。
        foreach (var edge in plan.Edges)
        {
            Take(edge.SenderSlot);
            Take(edge.ReceiverSlot);
        }
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node?.Slots is null) continue;
            foreach (var slot in node.Slots) Take(slot);
        }

        var snapshot = new WorkflowSnapshot
        {
            Scope = SnapshotScope.Engine,
            RunId = checkpoint?.RunId,
            Checkpoint = options.IncludeCheckpoint ? checkpoint : null,
            Plan = CapturePlan(plan, nodeIds, slotIds),
        };

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (node is null) continue;

            var typeKey = RequireWireName(node.GetType(), i);
            var helperKey = ComponentStateCodec.WireNameOf(node.GetHelper().GetType());
            var planEntry = plan.TryGetNodePlan(node, out var nodePlan) ? nodePlan : null;

            var descriptor = new SnapshotComponent
            {
                Id = i,
                TypeKey = typeKey,
                HelperTypeKey = helperKey,
                RuntimeId = node is IRuntimeIdentifiable identifiable ? identifiable.RuntimeId : null,
                Order = planEntry?.Order ?? i,
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(node, ComponentStateCodec.EngineExclusions) : "",
            };
            snapshot.Components.Add(descriptor);

            var ids = new List<int>();
            if (node.Slots is not null)
            {
                foreach (var slot in node.Slots)
                {
                    if (slot is null) continue;
                    ids.Add(slotIds[slot]);
                }
            }
            descriptor.SlotIds = ids;

            snapshot.Bindings.Add(new SnapshotBinding
            {
                NodeId = i,
                NodeKey = ExecutionCheckpoint.NodeKeyOf(node, i),
                Order = descriptor.Order,
                InputNodeIds = MapNodes(nodePlan?.InputNodes, nodeIds),
            });
        }

        foreach (var slot in slotOrder)
        {
            var parentId = slot.Parent is { } parent && nodeIds.TryGetValue(parent, out var id) ? id : (int?)null;
            snapshot.Slots.Add(new SnapshotSlot
            {
                Id = slotIds[slot],
                TypeKey = RequireWireName(slot.GetType(), slotIds[slot]),
                HelperTypeKey = ComponentStateCodec.WireNameOf(slot.GetHelper().GetType()),
                ParentNodeId = parentId,
                Channel = slot.Channel.ToString(),
                State = slot.State.ToString(),
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(slot, ComponentStateCodec.EngineExclusions) : "",
            });
        }

        return snapshot;

        void Take(ISlotComponent? slot)
        {
            if (slot is null || slotIds.ContainsKey(slot)) return;
            slotIds[slot] = slotOrder.Count;
            slotOrder.Add(slot);
        }
    }

    /// <summary>
    /// Captures the whole tree, plus the plan when a compiled graph is supplied, so the restored diagram is
    /// editable.
    /// </summary>
    /// <param name="tree">The tree to capture.</param>
    /// <param name="graph">The compiled graph of the tree, when one exists.</param>
    /// <param name="checkpoint">The run's checkpoint, when one exists.</param>
    /// <param name="options">What to include; <see langword="null"/> includes everything.</param>
    /// <returns>The full-scope snapshot.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorkflowSnapshotException">A component cannot be captured.</exception>
    public static WorkflowSnapshot CaptureFull(
        ITreeComponent tree,
        CompiledGraph? graph = null,
        ExecutionCheckpoint? checkpoint = null,
        SnapshotCaptureOptions? options = null)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        options ??= new SnapshotCaptureOptions();

        var nodeIds = new Dictionary<INodeComponent, int>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        var nodes = new List<INodeComponent>();
        foreach (var node in tree.Nodes)
        {
            if (node is null || nodeIds.ContainsKey(node)) continue;
            nodeIds[node] = nodes.Count;
            nodes.Add(node);
        }

        var slotIds = new Dictionary<ISlotComponent, int>(
            WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        var slots = new List<ISlotComponent>();
        void TakeSlot(ISlotComponent? slot)
        {
            if (slot is null || slotIds.ContainsKey(slot)) return;
            slotIds[slot] = slots.Count;
            slots.Add(slot);
        }

        foreach (var node in nodes)
            if (node.Slots is not null)
                foreach (var slot in node.Slots) TakeSlot(slot);

        var links = new List<ILinkComponent>();
        var linkIds = new Dictionary<ILinkComponent, int>(
            WorkflowReferenceEqualityComparer<ILinkComponent>.Instance);
        foreach (var link in tree.Links)
        {
            if (link is null || linkIds.ContainsKey(link)) continue;
            linkIds[link] = links.Count;
            links.Add(link);
            TakeSlot(link.Sender);
            TakeSlot(link.Receiver);
        }

        // 链接端点可能属于不在树里的槽（防御损坏树）：先补齐 id，再建描述符。
        var plan = graph?.Plan;
        var snapshot = new WorkflowSnapshot
        {
            Scope = SnapshotScope.Full,
            RunId = checkpoint?.RunId,
            Checkpoint = options.IncludeCheckpoint ? checkpoint : null,
            Tree = new SnapshotTree
            {
                Id = 0,
                TypeKey = RequireWireName(tree.GetType(), 0),
                HelperTypeKey = ComponentStateCodec.WireNameOf(tree.GetHelper().GetType()),
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(tree, ComponentStateCodec.FullExclusions) : "",
                LayoutWidth = tree.Layout?.OriginSize?.Width ?? 0,
                LayoutHeight = tree.Layout?.OriginSize?.Height ?? 0,
                LayoutOffsetX = tree.Layout?.NegativeOffset?.Horizontal ?? 0,
                LayoutOffsetY = tree.Layout?.NegativeOffset?.Vertical ?? 0,
                LayoutScale = tree.Layout?.Scale?.Horizontal ?? 1,
                NodeIds = [.. nodes.Select(node => nodeIds[node])],
                LinkIds = [.. links.Select(link => linkIds[link])],
            },
        };

        if (plan is not null) snapshot.Plan = CapturePlan(plan, nodeIds, slotIds);

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var anchor = node.Anchor;
            var size = node.Size;
            var slotList = new List<int>();
            if (node.Slots is not null)
                foreach (var slot in node.Slots)
                    if (slot is not null && slotIds.TryGetValue(slot, out var id)) slotList.Add(id);

            snapshot.Components.Add(new SnapshotComponent
            {
                Id = i,
                TypeKey = RequireWireName(node.GetType(), i),
                HelperTypeKey = ComponentStateCodec.WireNameOf(node.GetHelper().GetType()),
                RuntimeId = node is IRuntimeIdentifiable identifiable ? identifiable.RuntimeId : null,
                Order = plan is not null && plan.TryGetNodePlan(node, out var nodePlan) ? nodePlan!.Order : i,
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(node, ComponentStateCodec.FullExclusions) : "",
                TreeId = 0,
                ParentId = null,
                AnchorX = anchor?.Horizontal ?? 0,
                AnchorY = anchor?.Vertical ?? 0,
                AnchorLayer = anchor?.Layer ?? 0,
                SizeWidth = size?.Width ?? 0,
                SizeHeight = size?.Height ?? 0,
                SlotIds = slotList,
            });
        }

        foreach (var slot in slots)
        {
            var anchor = slot.Anchor;
            var parentId = slot.Parent is { } parent && nodeIds.TryGetValue(parent, out var id) ? id : (int?)null;
            snapshot.Slots.Add(new SnapshotSlot
            {
                Id = slotIds[slot],
                TypeKey = RequireWireName(slot.GetType(), slotIds[slot]),
                HelperTypeKey = ComponentStateCodec.WireNameOf(slot.GetHelper().GetType()),
                ParentNodeId = parentId,
                Channel = slot.Channel.ToString(),
                State = slot.State.ToString(),
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(slot, ComponentStateCodec.FullExclusions) : "",
                AnchorX = anchor?.Horizontal ?? 0,
                AnchorY = anchor?.Vertical ?? 0,
                AnchorLayer = anchor?.Layer ?? 0,
                TargetSlotIds = MapSlots(slot.Targets, slotIds),
                SourceSlotIds = MapSlots(slot.Sources, slotIds),
            });
        }

        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            snapshot.Links.Add(new SnapshotLink
            {
                Id = i,
                TypeKey = RequireWireName(link.GetType(), i),
                HelperTypeKey = ComponentStateCodec.WireNameOf(link.GetHelper().GetType()),
                SenderSlotId = link.Sender is { } sender && slotIds.TryGetValue(sender, out var senderId) ? senderId : -1,
                ReceiverSlotId = link.Receiver is { } receiver && slotIds.TryGetValue(receiver, out var receiverId) ? receiverId : -1,
                IsVisible = link.IsVisible,
                StateJson = options.IncludeState ? ComponentStateCodec.Capture(link, ComponentStateCodec.FullExclusions) : "",
            });
        }

        if (plan is not null)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var nodePlan = plan.TryGetNodePlan(node, out var entry) ? entry : null;
                snapshot.Bindings.Add(new SnapshotBinding
                {
                    NodeId = i,
                    NodeKey = ExecutionCheckpoint.NodeKeyOf(node, i),
                    Order = nodePlan?.Order ?? i,
                    InputNodeIds = MapNodes(nodePlan?.InputNodes, nodeIds),
                });
            }
        }

        return snapshot;
    }

    private static SnapshotPlan CapturePlan(
        GraphPlan plan,
        IReadOnlyDictionary<INodeComponent, int> nodeIds,
        IReadOnlyDictionary<ISlotComponent, int> slotIds)
    {
        var snapshot = new SnapshotPlan
        {
            Mode = (int)plan.Mode,
            Capabilities = (int)plan.Capabilities,
        };

        foreach (var node in plan.Nodes)
        {
            if (node is null) continue;
            if (!nodeIds.TryGetValue(node, out var id))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.InvalidData,
                    $"The plan names '{node.GetType().FullName}' but the snapshot has no descriptor for it.");
            }

            snapshot.NodeIds.Add(id);
            var nodePlan = plan.TryGetNodePlan(node, out var entry) ? entry : null;
            var planEntry = new SnapshotNodePlan
            {
                NodeId = id,
                Order = nodePlan?.Order ?? id,
                InputNodeIds = MapNodes(nodePlan?.InputNodes, nodeIds),
                JoinPolicy = (int)(nodePlan?.JoinPolicy ?? JoinPolicyKind.Single),
                ActivationBits = ActivationBitsOf(nodePlan),
                SccId = nodePlan?.SccId ?? -1,
                LoopPath = nodePlan is not null ? [.. nodePlan.LoopPath] : [],
                InnermostLoopRegionId = nodePlan?.InnermostLoopRegionId ?? -1,
                LoopHeaderRegionId = nodePlan?.LoopHeaderRegionId ?? -1,
                IsSink = nodePlan?.IsSink ?? false,
                IsLoopHeader = nodePlan?.IsLoopHeader ?? false,
                LoopEntryIds = nodePlan is not null ? [.. nodePlan.LoopEntryIds] : [],
            };
            snapshot.NodePlans.Add(planEntry);
        }

        foreach (var edge in plan.Edges)
        {
            if (!nodeIds.TryGetValue(edge.Sender, out var senderId) ||
                !nodeIds.TryGetValue(edge.Receiver, out var receiverId))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.InvalidData,
                    $"Edge '{edge.Key}' names a node that is not part of this snapshot.");
            }

            snapshot.Edges.Add(new SnapshotEdge
            {
                Id = edge.Id,
                Key = edge.Key,
                SenderNodeId = senderId,
                ReceiverNodeId = receiverId,
                SenderSlotId = edge.SenderSlot is { } ss && slotIds.TryGetValue(ss, out var ssId) ? ssId : -1,
                ReceiverSlotId = edge.ReceiverSlot is { } rs && slotIds.TryGetValue(rs, out var rsId) ? rsId : -1,
                RouteKey = edge.RouteKey,
                RouteKeyTypeName = edge.RouteKeyTypeName,
                IsConditional = edge.IsConditional,
                IsBackEdge = edge.IsBackEdge,
                RequiresRuntimeValidation = edge.RequiresRuntimeValidation,
                LoopRegionId = edge.LoopRegionId,
            });
        }

        foreach (var region in plan.Loops)
        {
            var loop = new SnapshotLoop
            {
                Id = region.Id,
                HeaderNodeId = MapNode(region.Header, nodeIds),
                BodyNodeIds = MapNodes(region.Body, nodeIds),
                BackEdgeIds = MapEdgeIds(region.BackEdges),
                ParentId = region.ParentId,
                Depth = region.Depth,
                MaxIterations = region.MaxIterations,
                Policy = (int)region.Policy,
                Kind = (int)region.Kind,
            };

            foreach (var entry in region.Entries)
            {
                loop.Entries.Add(new SnapshotLoopEntry
                {
                    Id = entry.Id,
                    HeaderNodeId = MapNode(entry.Header, nodeIds),
                    BodyNodeIds = MapNodes(entry.Body, nodeIds),
                    BackEdgeIds = MapEdgeIds(entry.BackEdges),
                    ParentEntryIds = entry.ParentEntryIds is not null ? [.. entry.ParentEntryIds] : [],
                    MaxIterations = entry.MaxIterations,
                    Policy = (int)entry.Policy,
                });
            }

            snapshot.Loops.Add(loop);
        }

        return snapshot;
    }

    private static int MapNode(INodeComponent? node, IReadOnlyDictionary<INodeComponent, int> nodeIds)
        => node is not null && nodeIds.TryGetValue(node, out var id) ? id : -1;

    private static List<int> MapNodes(
        IReadOnlyList<INodeComponent>? nodes, IReadOnlyDictionary<INodeComponent, int> nodeIds)
    {
        var result = new List<int>();
        if (nodes is null) return result;
        foreach (var node in nodes)
            if (node is not null && nodeIds.TryGetValue(node, out var id)) result.Add(id);
        return result;
    }

    private static List<int> MapSlots(
        IEnumerable<ISlotComponent>? slots, IReadOnlyDictionary<ISlotComponent, int> slotIds)
    {
        var result = new List<int>();
        if (slots is null) return result;
        foreach (var slot in slots)
            if (slot is not null && slotIds.TryGetValue(slot, out var id)) result.Add(id);
        return result;
    }

    private static List<int> MapEdgeIds(IReadOnlyList<PlanEdge>? edges)
    {
        var result = new List<int>();
        if (edges is null) return result;
        foreach (var edge in edges) result.Add(edge.Id);
        return result;
    }

    private static int[] ActivationBitsOf(NodePlan? nodePlan)
    {
        if (nodePlan?.Activation is null) return [];
        var mask = nodePlan.Activation;
        var capacity = mask.Capacity;
        var bits = new int[capacity];
        for (var i = 0; i < capacity; i++) bits[i] = mask.IsSet(i) ? 1 : 0;
        return bits;
    }

    private static string RequireWireName(Type type, int descriptorId)
        => ComponentStateCodec.WireNameOf(type)
           ?? throw new WorkflowSnapshotException(
               WorkflowSnapshotError.ComponentNotArchivable,
               $"'{type.FullName}' has no archive wire name and cannot be captured.",
               descriptorId,
               type.FullName);
}
