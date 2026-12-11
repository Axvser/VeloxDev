using System;
using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// Restores a <see cref="WorkflowSnapshot"/> into live components through an <see cref="IComponentFactory"/>.
/// </summary>
/// <remarks>
/// <para>
/// Restore is atomic: every component is created, populated and wired into a staging graph, then every reference and
/// the derived engine topology are validated. Nothing is returned unless all of it succeeded.
/// </para>
/// <para>
/// Components are resolved by archive type key only — no <c>Type.GetType</c>, no <c>Activator</c>, no JSON
/// type-name activation. A key outside this build's closed world is an explicit failure.
/// </para>
/// <para>
/// Wiring is two-pass, so a cycle is harmless: the first pass attaches parents and slot collections, the second
/// adds links, the link map and the reverse slot edges. Full-scope restore resets the undo stack by construction —
/// it writes collections directly instead of replaying commands.
/// </para>
/// </remarks>
public static class WorkflowSnapshotRestorer
{
    /// <summary>Restores a snapshot.</summary>
    /// <param name="snapshot">The document.</param>
    /// <param name="factory">The component factory.</param>
    /// <param name="options">Restore options; <see langword="null"/> uses the document's scope and type set.</param>
    /// <returns>The restored graph, tree and checkpoint.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="WorkflowSnapshotException">The document is invalid or a type cannot be created.</exception>
    public static WorkflowSnapshotRestoreResult Restore(
        WorkflowSnapshot snapshot,
        IComponentFactory factory,
        SnapshotRestoreOptions? options = null)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        if (factory is null) throw new ArgumentNullException(nameof(factory));

        options ??= new SnapshotRestoreOptions();
        ValidateVersion(snapshot);

        var scope = ResolveScope(snapshot, options);
        ValidateTypeKeys(snapshot, options, scope);

        var diagnostics = new List<WorkflowSnapshotDiagnostic>();

        // ── 1. Create every component. A failure here returns nothing; no partially wired object escapes. ──
        var nodes = new Dictionary<int, INodeComponent>();
        var slots = new Dictionary<int, ISlotComponent>();
        var links = new Dictionary<int, ILinkComponent>();
        ITreeComponent? tree = null;

        if (scope == SnapshotScope.Full)
        {
            if (snapshot.Tree is not { } treeDescriptor)
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.InvalidData,
                    "A full-scope restore needs a tree descriptor.");
            }

            tree = factory.CreateTree(treeDescriptor.TypeKey);
            if (tree is null)
            {
                throw Unknown(treeDescriptor.TypeKey, treeDescriptor.Id, "tree");
            }
        }

        try
        {
            foreach (var descriptor in snapshot.Components)
            {
                var node = factory.CreateNode(descriptor.TypeKey)
                           ?? throw Unknown(descriptor.TypeKey, descriptor.Id, "node");
                nodes[descriptor.Id] = node;
            }

            foreach (var descriptor in snapshot.Slots)
            {
                var slot = factory.CreateSlot(descriptor.TypeKey)
                           ?? throw Unknown(descriptor.TypeKey, descriptor.Id, "slot");
                slots[descriptor.Id] = slot;
            }

            if (scope == SnapshotScope.Full)
            {
                foreach (var descriptor in snapshot.Links)
                {
                    var link = factory.CreateLink(descriptor.TypeKey)
                               ?? throw Unknown(descriptor.TypeKey, descriptor.Id, "link");
                    links[descriptor.Id] = link;
                }
            }
        }
        catch (WorkflowSnapshotException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidData,
                $"A component could not be created: {exception.Message}",
                innerException: exception);
        }

        // ── 2. Apply each component's own state. ──
        if (tree is not null && snapshot.Tree is { } capturedTree)
            ComponentStateCodec.Populate(tree, capturedTree.StateJson);
        foreach (var descriptor in snapshot.Components)
            ComponentStateCodec.Populate(nodes[descriptor.Id], descriptor.StateJson);
        foreach (var descriptor in snapshot.Slots)
            ComponentStateCodec.Populate(slots[descriptor.Id], descriptor.StateJson);
        foreach (var descriptor in snapshot.Links)
            if (links.TryGetValue(descriptor.Id, out var link))
                ComponentStateCodec.Populate(link, descriptor.StateJson);

        // ── 3. Clear the constructor defaults before wiring. ──
        foreach (var node in nodes.Values)
            node.Slots?.Clear();
        foreach (var slot in slots.Values)
        {
            slot.Parent = null;
            slot.Targets?.Clear();
            slot.Sources?.Clear();
        }
        if (tree is not null)
        {
            tree.Nodes.Clear();
            tree.Links.Clear();
            tree.LinksMap.Clear();
        }

        // ── 4. Pass 1: parents, nodes, slots, link endpoints. ──
        foreach (var descriptor in snapshot.Components)
        {
            var node = nodes[descriptor.Id];
            node.Parent = tree;
            if (tree is not null) tree.Nodes.Add(node);

            foreach (var slotId in descriptor.SlotIds)
            {
                if (!slots.TryGetValue(slotId, out var slot))
                {
                    throw new WorkflowSnapshotException(
                        WorkflowSnapshotError.InvalidData,
                        $"Node descriptor {descriptor.Id} names slot {slotId}, which does not exist.",
                        descriptor.Id);
                }

                slot.Parent = node;
                node.Slots.Add(slot);
            }
        }

        foreach (var descriptor in snapshot.Slots)
        {
            var slot = slots[descriptor.Id];
            if (slot.Parent is null && descriptor.ParentNodeId is { } parentId &&
                nodes.TryGetValue(parentId, out var parent))
            {
                slot.Parent = parent;
            }

            slot.Channel = ParseChannel(descriptor.Channel, descriptor.Id);
            slot.State = ParseState(descriptor.State, descriptor.Id);
        }

        // 边端点槽没有 Parent 时按端点补齐归属（引擎图编译器也是这么回落的），边校验随后才成立。
        if (snapshot.Plan is { } planForSlots)
        {
            foreach (var edge in planForSlots.Edges)
            {
                AdoptEdgeSlot(edge.SenderSlotId, edge.SenderNodeId);
                AdoptEdgeSlot(edge.ReceiverSlotId, edge.ReceiverNodeId);
            }
        }

        foreach (var descriptor in snapshot.Links)
        {
            if (!links.TryGetValue(descriptor.Id, out var link)) continue;
            if (!slots.TryGetValue(descriptor.SenderSlotId, out var sender) ||
                !slots.TryGetValue(descriptor.ReceiverSlotId, out var receiver))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.EdgeEndpointInvalid,
                    $"Link descriptor {descriptor.Id} names a sender or receiver slot that does not exist.",
                    descriptor.Id);
            }

            link.Sender = sender;
            link.Receiver = receiver;
        }

        // ── 5. Pass 2: links, link map, reverse slot edges, geometry and layout. ──
        if (scope == SnapshotScope.Full && tree is not null)
        {
            foreach (var descriptor in snapshot.Links)
            {
                if (!links.TryGetValue(descriptor.Id, out var link)) continue;

                link.IsVisible = descriptor.IsVisible;
                tree.Links.Add(link);

                var sender = link.Sender;
                var receiver = link.Receiver;
                if (!tree.LinksMap.TryGetValue(sender, out var outgoing))
                {
                    outgoing = new Dictionary<ISlotComponent, ILinkComponent>(
                        WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
                    tree.LinksMap[sender] = outgoing;
                }
                outgoing[receiver] = link;

                if (!sender.Targets.Contains(receiver)) sender.Targets.Add(receiver);
                if (!receiver.Sources.Contains(sender)) receiver.Sources.Add(sender);
            }

            foreach (var descriptor in snapshot.Components)
            {
                var node = nodes[descriptor.Id];
                node.Anchor = new Anchor(descriptor.AnchorX, descriptor.AnchorY, descriptor.AnchorLayer);
                node.Size = new Size(descriptor.SizeWidth, descriptor.SizeHeight);
            }

            foreach (var descriptor in snapshot.Slots)
            {
                var slot = slots[descriptor.Id];
                slot.Anchor = new Anchor(descriptor.AnchorX, descriptor.AnchorY, descriptor.AnchorLayer);
            }

            ApplyLayout(tree, snapshot.Tree);
        }

        // ── 6. Helpers: resolved by type, installed after wiring; no helper state is restored. ──
        foreach (var descriptor in snapshot.Components)
            InstallNodeHelper(nodes[descriptor.Id], descriptor, factory);
        foreach (var descriptor in snapshot.Slots)
            InstallSlotHelper(slots[descriptor.Id], descriptor, factory);
        foreach (var descriptor in snapshot.Links)
            if (links.TryGetValue(descriptor.Id, out var link))
                InstallLinkHelper(link, descriptor, factory);
        if (tree is not null && snapshot.Tree is { } helperTreeDescriptor)
            InstallTreeHelper(tree, helperTreeDescriptor, factory);

        // ── 7. Rebuild the plan and its derived engine topology. ──
        CompiledGraph? graph = null;
        ExecutionCheckpoint? checkpoint = snapshot.Checkpoint;
        if (snapshot.Plan is { } planDescriptor)
        {
            var plan = BuildPlan(planDescriptor, nodes, slots);
            graph = CompiledGraph.Create(plan);

            try
            {
                EngineGraphCompiler.Build(plan);
            }
            catch (Exception exception)
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.InvalidData,
                    $"The restored plan could not be compiled into an engine topology: {exception.Message}",
                    innerException: exception);
            }

            ValidatePlan(planDescriptor, nodes, slots, graph);

            if (checkpoint is not null)
            {
                try
                {
                    checkpoint = ExecutionCheckpoint.Rekey(checkpoint, graph);
                }
                catch (InvalidOperationException exception)
                {
                    throw new WorkflowSnapshotException(
                        WorkflowSnapshotError.CheckpointShapeMismatch,
                        $"The checkpoint does not fit the restored graph: {exception.Message}",
                        innerException: exception);
                }
            }
        }
        else if (scope == SnapshotScope.Engine)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.PlanMissing,
                "An engine-scope restore needs a plan.");
        }

        return new WorkflowSnapshotRestoreResult(
            graph,
            scope == SnapshotScope.Full ? tree : null,
            checkpoint,
            [.. InDescriptorOrder(snapshot.Components, nodes)],
            [.. InDescriptorOrder(snapshot.Slots, slots)],
            scope == SnapshotScope.Full ? [.. InDescriptorOrder(snapshot.Links, links)] : [],
            diagnostics);

        void AdoptEdgeSlot(int slotId, int nodeId)
        {
            if (slotId < 0) return;
            if (!slots.TryGetValue(slotId, out var slot)) return;
            if (slot.Parent is not null) return;
            if (nodes.TryGetValue(nodeId, out var node)) slot.Parent = node;
        }
    }

    private static void ValidateVersion(WorkflowSnapshot snapshot)
    {
        if (snapshot.Version > WorkflowSnapshot.CurrentVersion)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidVersion,
                $"The snapshot uses schema version {snapshot.Version}; this build reads version " +
                $"{WorkflowSnapshot.CurrentVersion} and older.");
        }

        if (snapshot.Version < 1)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidVersion,
                $"The snapshot schema version {snapshot.Version} is not a valid version.");
        }
    }

    private static SnapshotScope ResolveScope(WorkflowSnapshot snapshot, SnapshotRestoreOptions options)
    {
        if (snapshot.Scope == SnapshotScope.Engine &&
            (snapshot.Tree is not null || snapshot.Links.Count > 0))
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidData,
                "An engine-scope snapshot must not carry a tree or links.");
        }

        var scope = options.ScopeOverride ?? snapshot.Scope;
        if (scope == SnapshotScope.Full && snapshot.Scope == SnapshotScope.Engine)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidData,
                "A full-scope restore cannot be built from an engine-scope snapshot.");
        }

        return scope;
    }

    private static void ValidateTypeKeys(WorkflowSnapshot snapshot, SnapshotRestoreOptions options, SnapshotScope scope)
    {
        if (options.AllowedTypeKeys is not { } allowed) return;

        var set = new HashSet<string>(allowed, StringComparer.Ordinal);
        foreach (var descriptor in snapshot.Components) Check(descriptor.TypeKey, descriptor.HelperTypeKey, descriptor.Id);
        foreach (var descriptor in snapshot.Slots) Check(descriptor.TypeKey, descriptor.HelperTypeKey, descriptor.Id);
        if (scope == SnapshotScope.Full)
        {
            foreach (var descriptor in snapshot.Links) Check(descriptor.TypeKey, descriptor.HelperTypeKey, descriptor.Id);
            if (snapshot.Tree is { } tree) Check(tree.TypeKey, tree.HelperTypeKey, tree.Id);
        }

        void Check(string typeKey, string? helperTypeKey, int id)
        {
            if (!set.Contains(typeKey))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.TypeNotAllowed,
                    $"The type key '{typeKey}' is not in the restore allow-list.",
                    id,
                    typeKey);
            }

            if (helperTypeKey is { Length: > 0 } helper && !set.Contains(helper))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.TypeNotAllowed,
                    $"The helper type key '{helper}' is not in the restore allow-list.",
                    id,
                    helper);
            }
        }
    }

    private static void InstallNodeHelper(INodeComponent node, SnapshotComponent descriptor, IComponentFactory factory)
    {
        if (string.IsNullOrEmpty(descriptor.HelperTypeKey)) return;

        var helper = factory.CreateNodeHelper(node, descriptor.HelperTypeKey);
        if (helper is not null) node.SetHelper(helper);
    }

    private static void InstallSlotHelper(ISlotComponent slot, SnapshotSlot descriptor, IComponentFactory factory)
    {
        if (string.IsNullOrEmpty(descriptor.HelperTypeKey)) return;

        var helper = factory.CreateSlotHelper(slot, descriptor.HelperTypeKey);
        if (helper is not null) slot.SetHelper(helper);
    }

    private static void InstallLinkHelper(ILinkComponent link, SnapshotLink descriptor, IComponentFactory factory)
    {
        if (string.IsNullOrEmpty(descriptor.HelperTypeKey)) return;

        var helper = factory.CreateLinkHelper(link, descriptor.HelperTypeKey);
        if (helper is not null) link.SetHelper(helper);
    }

    private static void InstallTreeHelper(ITreeComponent tree, SnapshotTree descriptor, IComponentFactory factory)
    {
        if (string.IsNullOrEmpty(descriptor.HelperTypeKey)) return;

        var helper = factory.CreateTreeHelper(tree, descriptor.HelperTypeKey);
        if (helper is not null) tree.SetHelper(helper);
    }

    private static GraphPlan BuildPlan(
        SnapshotPlan descriptor,
        IReadOnlyDictionary<int, INodeComponent> nodes,
        IReadOnlyDictionary<int, ISlotComponent> slots)
    {
        var edges = new List<PlanEdge>(descriptor.Edges.Count);
        var edgeById = new Dictionary<int, PlanEdge>();
        var incoming = new Dictionary<int, List<PlanEdge>>();
        var outgoing = new Dictionary<int, List<PlanEdge>>();

        foreach (var edgeDescriptor in descriptor.Edges)
        {
            if (!nodes.TryGetValue(edgeDescriptor.SenderNodeId, out var sender) ||
                !nodes.TryGetValue(edgeDescriptor.ReceiverNodeId, out var receiver))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.EdgeEndpointInvalid,
                    $"Edge '{edgeDescriptor.Key}' names a node that does not exist.",
                    edgeDescriptor.Id);
            }

            var senderSlot = edgeDescriptor.SenderSlotId >= 0 && slots.TryGetValue(edgeDescriptor.SenderSlotId, out var ss)
                ? ss
                : null;
            var receiverSlot = edgeDescriptor.ReceiverSlotId >= 0 && slots.TryGetValue(edgeDescriptor.ReceiverSlotId, out var rs)
                ? rs
                : null;

            var edge = new PlanEdge(
                edgeDescriptor.Id,
                edgeDescriptor.Key,
                sender,
                receiver,
                senderSlot,
                receiverSlot,
                // 枚举键在 JSON 里退化成数字；计划已有的侧信道恢复它。快照只是把这套规则原样带过来。
                CompileKeyNormalizer.Normalize(edgeDescriptor.RouteKey, edgeDescriptor.RouteKeyTypeName),
                edgeDescriptor.IsConditional,
                edgeDescriptor.IsBackEdge,
                edgeDescriptor.RequiresRuntimeValidation,
                edgeDescriptor.LoopRegionId);

            edges.Add(edge);
            edgeById[edge.Id] = edge;
            Add(incoming, edgeDescriptor.ReceiverNodeId, edge);
            Add(outgoing, edgeDescriptor.SenderNodeId, edge);
        }

        var nodePlans = new List<NodePlan>(descriptor.NodePlans.Count);
        foreach (var nodePlan in descriptor.NodePlans)
        {
            if (!nodes.TryGetValue(nodePlan.NodeId, out var node))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.InvalidData,
                    $"The plan names node descriptor {nodePlan.NodeId}, which does not exist.",
                    nodePlan.NodeId);
            }

            var inputs = new List<INodeComponent>(nodePlan.InputNodeIds.Count);
            foreach (var inputId in nodePlan.InputNodeIds)
                if (nodes.TryGetValue(inputId, out var input)) inputs.Add(input);

            var activation = new ActivationMask(nodePlan.ActivationBits.Length);
            for (var i = 0; i < nodePlan.ActivationBits.Length; i++)
                if (nodePlan.ActivationBits[i] != 0 && i < activation.Capacity) activation.Set(i);

            nodePlans.Add(new NodePlan(
                node,
                nodePlan.Order,
                inputs,
                incoming.TryGetValue(nodePlan.NodeId, out var edgesIn) ? edgesIn : [],
                outgoing.TryGetValue(nodePlan.NodeId, out var edgesOut) ? edgesOut : [],
                (JoinPolicyKind)nodePlan.JoinPolicy,
                activation,
                nodePlan.SccId,
                nodePlan.IsLoopHeader,
                nodePlan.LoopPath.Count,
                nodePlan.IsSink,
                nodePlan.LoopPath,
                nodePlan.InnermostLoopRegionId,
                nodePlan.LoopHeaderRegionId,
                nodePlan.LoopEntryIds));
        }

        var loops = new List<LoopRegion>(descriptor.Loops.Count);
        foreach (var loop in descriptor.Loops)
        {
            if (!nodes.TryGetValue(loop.HeaderNodeId, out var header))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.LoopReferenceInvalid,
                    $"Loop region {loop.Id} names a header node that does not exist.",
                    loop.Id);
            }

            var body = new List<INodeComponent>(loop.BodyNodeIds.Count);
            foreach (var bodyId in loop.BodyNodeIds)
                if (nodes.TryGetValue(bodyId, out var bodyNode)) body.Add(bodyNode);

            var backEdges = new List<PlanEdge>(loop.BackEdgeIds.Count);
            foreach (var edgeId in loop.BackEdgeIds)
                if (edgeById.TryGetValue(edgeId, out var backEdge)) backEdges.Add(backEdge);

            var entries = new List<LoopEntry>(loop.Entries.Count);
            foreach (var entry in loop.Entries)
            {
                if (!nodes.TryGetValue(entry.HeaderNodeId, out var entryHeader))
                {
                    throw new WorkflowSnapshotException(
                        WorkflowSnapshotError.LoopReferenceInvalid,
                        $"Loop entry {entry.Id} names a header node that does not exist.",
                        entry.Id);
                }

                var entryBody = new List<INodeComponent>(entry.BodyNodeIds.Count);
                foreach (var bodyId in entry.BodyNodeIds)
                    if (nodes.TryGetValue(bodyId, out var entryBodyNode)) entryBody.Add(entryBodyNode);

                var entryBackEdges = new List<PlanEdge>(entry.BackEdgeIds.Count);
                foreach (var edgeId in entry.BackEdgeIds)
                    if (edgeById.TryGetValue(edgeId, out var entryBackEdge)) entryBackEdges.Add(entryBackEdge);

                entries.Add(new LoopEntry(
                    entry.Id,
                    entryHeader,
                    entryBody,
                    entryBackEdges,
                    entry.MaxIterations,
                    (LoopPolicyKind)entry.Policy,
                    entry.ParentEntryIds));
            }

            loops.Add(new LoopRegion(
                loop.Id,
                header,
                body,
                backEdges,
                loop.MaxIterations,
                (LoopPolicyKind)loop.Policy,
                loop.ParentId,
                loop.Depth,
                (LoopRegionKind)loop.Kind,
                entries));
        }

        return new GraphPlan(
            (GraphMode)descriptor.Mode,
            (GraphCapabilities)descriptor.Capabilities,
            nodePlans,
            edges,
            loops);
    }

    private static void Add(Dictionary<int, List<PlanEdge>> map, int key, PlanEdge edge)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<PlanEdge>();
        list.Add(edge);
    }

    private static void ValidatePlan(
        SnapshotPlan descriptor,
        IReadOnlyDictionary<int, INodeComponent> nodes,
        IReadOnlyDictionary<int, ISlotComponent> slots,
        CompiledGraph graph)
    {
        foreach (var edge in descriptor.Edges)
        {
            if (!nodes.ContainsKey(edge.SenderNodeId) || !nodes.ContainsKey(edge.ReceiverNodeId))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.EdgeEndpointInvalid,
                    $"Edge '{edge.Key}' names a node that does not exist.",
                    edge.Id);
            }

            ValidateSlotEndpoint(edge.SenderSlotId, edge.SenderNodeId, nodes, slots, edge.Id);
            ValidateSlotEndpoint(edge.ReceiverSlotId, edge.ReceiverNodeId, nodes, slots, edge.Id);
        }

        foreach (var loop in descriptor.Loops)
        {
            if (!nodes.ContainsKey(loop.HeaderNodeId))
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.LoopReferenceInvalid,
                    $"Loop region {loop.Id} names a header node that does not exist.",
                    loop.Id);
            }

            foreach (var bodyId in loop.BodyNodeIds)
                if (!nodes.ContainsKey(bodyId))
                {
                    throw new WorkflowSnapshotException(
                        WorkflowSnapshotError.LoopReferenceInvalid,
                        $"Loop region {loop.Id} names node descriptor {bodyId}, which does not exist.",
                        loop.Id);
                }
        }

        if (graph.Plan is null)
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.InvalidData,
                "The restored graph carries no plan.");
        }
    }

    private static void ValidateSlotEndpoint(
        int slotId,
        int nodeId,
        IReadOnlyDictionary<int, INodeComponent> nodes,
        IReadOnlyDictionary<int, ISlotComponent> slots,
        int edgeId)
    {
        if (slotId < 0) return;
        if (!slots.TryGetValue(slotId, out var slot))
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.EdgeEndpointInvalid,
                $"Edge {edgeId} names slot descriptor {slotId}, which does not exist.",
                edgeId);
        }

        // 槽的归属必须与边的端点一致；否则引擎会把边挂到错误的节点上。
        if (slot.Parent is not { } parent ||
            !nodes.TryGetValue(nodeId, out var endpoint) ||
            !ReferenceEquals(parent, endpoint))
        {
            throw new WorkflowSnapshotException(
                WorkflowSnapshotError.EdgeEndpointInvalid,
                $"Edge {edgeId} names slot descriptor {slotId}, whose owner is not the edge's node {nodeId}.",
                edgeId);
        }
    }

    private static SlotChannel ParseChannel(string value, int descriptorId)
    {
        if (string.IsNullOrEmpty(value)) return SlotChannel.OneBoth;

        if (Enum.TryParse(value, ignoreCase: true, out SlotChannel channel))
        {
            if (channel is >= SlotChannel.None and <= (SlotChannel.OneBoth | SlotChannel.MultipleBoth)) return channel;
        }
        if (int.TryParse(value, out var numeric) && numeric is >= 0 and <= 15) return (SlotChannel)numeric;

        throw new WorkflowSnapshotException(
            WorkflowSnapshotError.InvalidSlotChannel,
            $"Slot descriptor {descriptorId} has an unreadable channel '{value}'.",
            descriptorId);
    }

    private static SlotState ParseState(string value, int descriptorId)
    {
        if (string.IsNullOrEmpty(value)) return SlotState.StandBy;

        if (Enum.TryParse(value, ignoreCase: true, out SlotState state)) return state;
        if (int.TryParse(value, out var numeric)) return (SlotState)numeric;

        throw new WorkflowSnapshotException(
            WorkflowSnapshotError.InvalidSlotChannel,
            $"Slot descriptor {descriptorId} has an unreadable state '{value}'.",
            descriptorId);
    }

    private static void ApplyLayout(ITreeComponent tree, SnapshotTree? descriptor)
    {
        if (descriptor is null || tree.Layout is not { } layout) return;

        layout.OriginSize = new Size(descriptor.LayoutWidth, descriptor.LayoutHeight);
        layout.NegativeOffset = new Offset(descriptor.LayoutOffsetX, descriptor.LayoutOffsetY);
        layout.Scale = new Scale(descriptor.LayoutScale, descriptor.LayoutScale);
    }

    private static IEnumerable<T> InDescriptorOrder<T>(
        IReadOnlyList<SnapshotComponent> descriptors, IReadOnlyDictionary<int, T> byId)
        where T : class
    {
        foreach (var descriptor in descriptors)
            if (byId.TryGetValue(descriptor.Id, out var value)) yield return value;
    }

    private static IEnumerable<T> InDescriptorOrder<T>(
        IReadOnlyList<SnapshotSlot> descriptors, IReadOnlyDictionary<int, T> byId)
        where T : class
    {
        foreach (var descriptor in descriptors)
            if (byId.TryGetValue(descriptor.Id, out var value)) yield return value;
    }

    private static IEnumerable<T> InDescriptorOrder<T>(
        IReadOnlyList<SnapshotLink> descriptors, IReadOnlyDictionary<int, T> byId)
        where T : class
    {
        foreach (var descriptor in descriptors)
            if (byId.TryGetValue(descriptor.Id, out var value)) yield return value;
    }

    private static WorkflowSnapshotException Unknown(string typeKey, int descriptorId, string category)
        => new(
            WorkflowSnapshotError.UnknownComponentType,
            $"The {category} type key '{typeKey}' names nothing registered in this build.",
            descriptorId,
            typeKey);
}
