using System;
using System.Collections.Generic;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem.Snapshots;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>
/// Forks the contents of one viewport region into another region of the same tree.
/// </summary>
/// <remarks>
/// <para>
/// The source region selects every node whose canvas bounds intersect <c>source</c>, in tree order.
/// A link is copied only when both its endpoint nodes are selected; links crossing the selection boundary stay
/// behind. The nodes keep their relative positions and are translated by the difference between the two viewport
/// origins: <c>destination.Horizontal − source.Horizontal</c> and <c>destination.Vertical − source.Vertical</c>.
/// Both viewports use the same canvas-local frame as <see cref="INodeComponent.Anchor"/>, so the translation is
/// scaled to world anchors when the nodes are written.
/// </para>
/// <para>
/// The fork collects the selected nodes and their internal links into a fragment document, serializes that document
/// with the archive serializer and reads it back into fresh components through <see cref="IComponentFactory"/>.
/// Node, slot and link state therefore travels through the generated archive readers and writers; a component type
/// without an archive writer is rejected instead of being silently dropped. Helpers are recreated by the factory,
/// not restored from state.
/// </para>
/// <para>
/// One fork is submitted as a single undoable tree step: undo removes the copied links and nodes together, and redo
/// restores them. The returned result lists the created nodes and links in tree order.
/// </para>
/// </remarks>
public static class WorkflowForkEx
{
    /// <summary>
    /// Forks the nodes intersecting <paramref name="source"/> into the region described by <paramref name="destination"/>.
    /// </summary>
    /// <param name="tree">The tree to copy from and into.</param>
    /// <param name="source">The source region, in the same canvas-local frame <see cref="INodeComponent.Anchor"/> reads in.</param>
    /// <param name="destination">The destination region; its origin minus the source origin is the translation.</param>
    /// <param name="factory">
    /// The factory used to create the cloned nodes, slots and links; <see langword="null"/> uses
    /// <see cref="DefaultComponentFactory"/>.
    /// </param>
    /// <returns>The cloned nodes and the internal links copied between them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorkflowSnapshotException">
    /// A selected component has no archive writer, cannot be serialized, or the fragment cannot be restored.
    /// </exception>
    public static WorkflowForkResult Fork(
        this ITreeComponent tree,
        Viewport source,
        Viewport destination,
        IComponentFactory? factory = null)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (source.IsEmpty) return new WorkflowForkResult([], []);

        var sourceNodes = new List<INodeComponent>();
        var nodeIndices = new Dictionary<INodeComponent, int>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        foreach (var node in tree.Nodes)
        {
            if (node is null || nodeIndices.ContainsKey(node)) continue;

            var anchor = node.Anchor;
            var size = node.Size;
            if (!IsFinite(anchor.Horizontal) || !IsFinite(anchor.Vertical)
                || !IsFinite(size.Width) || !IsFinite(size.Height))
            {
                continue;
            }

            var bounds = new Viewport(anchor.Horizontal, anchor.Vertical, size.Width, size.Height);
            if (!bounds.IntersectsWith(source)) continue;

            nodeIndices[node] = sourceNodes.Count;
            sourceNodes.Add(node);
        }

        return ForkNodes(tree, sourceNodes, source, destination, factory);
    }

    /// <summary>
    /// Forks the nodes in <paramref name="group"/> translated by <paramref name="offset"/> in the canvas-local frame.
    /// </summary>
    /// <param name="group">The node group to copy.</param>
    /// <param name="offset">The canvas-local translation applied to every copied node.</param>
    /// <param name="factory">
    /// The factory used to create the cloned nodes, slots and links; <see langword="null"/> uses
    /// <see cref="DefaultComponentFactory"/>.
    /// </param>
    /// <returns>The cloned nodes and the internal links copied between them.</returns>
    /// <remarks>
    /// Only nodes in the group that are still attached to its tree and have finite geometry are copied. Links are
    /// copied only when both endpoints are copied. Each copy keeps its relative position and source layer. The
    /// group margin is part of the group bounding box on both sides of the translation, so the copied content moves
    /// by exactly <paramref name="offset"/> and the margin does not add spacing. One fork is one undoable step.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> or <paramref name="offset"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> has a NaN or infinite component.</exception>
    /// <exception cref="WorkflowSnapshotException">
    /// A selected component has no archive writer, cannot be serialized, or the fragment cannot be restored.
    /// </exception>
    public static WorkflowForkResult Fork(
        this NodeGroup group,
        Offset offset,
        IComponentFactory? factory = null)
    {
        if (group is null) throw new ArgumentNullException(nameof(group));
        if (offset is null) throw new ArgumentNullException(nameof(offset));
        if (!IsFinite(offset.Horizontal) || !IsFinite(offset.Vertical))
        {
            throw new ArgumentOutOfRangeException(nameof(offset), offset, "Offset components must be finite.");
        }

        if (!TryCreateGroupSource(group, out var sourceNodes, out var source))
        {
            return new WorkflowForkResult([], []);
        }

        var destination = new Viewport(
            source.Horizontal + offset.Horizontal,
            source.Vertical + offset.Vertical,
            source.Width,
            source.Height);
        return ForkNodes(group.Tree, sourceNodes, source, destination, factory);
    }

    /// <summary>
    /// Forks the nodes in <paramref name="group"/> with the group bounding box top-left corner at <paramref name="topLeft"/>.
    /// </summary>
    /// <param name="group">The node group to copy.</param>
    /// <param name="topLeft">
    /// The canvas-local top-left corner of the copied group's bounds including its margin; <see cref="Anchor.Layer"/> is
    /// ignored.
    /// </param>
    /// <param name="factory">
    /// The factory used to create the cloned nodes, slots and links; <see langword="null"/> uses
    /// <see cref="DefaultComponentFactory"/>.
    /// </param>
    /// <returns>The cloned nodes and the internal links copied between them.</returns>
    /// <remarks>
    /// The top-left corner is the expanded group bounding box, so copied content starts <see cref="NodeGroup.Margin"/>
    /// to the right and below <paramref name="topLeft"/> in canvas-local units. Copied nodes keep their source
    /// layers; <paramref name="topLeft"/> contributes coordinates only. One fork is one undoable step.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> or <paramref name="topLeft"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="topLeft"/> has a NaN or infinite coordinate.</exception>
    /// <exception cref="WorkflowSnapshotException">
    /// A selected component has no archive writer, cannot be serialized, or the fragment cannot be restored.
    /// </exception>
    public static WorkflowForkResult Fork(
        this NodeGroup group,
        Anchor topLeft,
        IComponentFactory? factory = null)
    {
        if (group is null) throw new ArgumentNullException(nameof(group));
        if (topLeft is null) throw new ArgumentNullException(nameof(topLeft));
        if (!IsFinite(topLeft.Horizontal) || !IsFinite(topLeft.Vertical))
        {
            throw new ArgumentOutOfRangeException(nameof(topLeft), topLeft, "Anchor coordinates must be finite.");
        }

        if (!TryCreateGroupSource(group, out var sourceNodes, out var source))
        {
            return new WorkflowForkResult([], []);
        }

        var destination = new Viewport(topLeft.Horizontal, topLeft.Vertical, source.Width, source.Height);
        return ForkNodes(group.Tree, sourceNodes, source, destination, factory);
    }

    private static bool TryCreateGroupSource(
        NodeGroup group,
        out List<INodeComponent> sourceNodes,
        out Viewport source)
    {
        sourceNodes = group.CollectAttachedWithGeometry();
        source = Viewport.Empty;
        if (sourceNodes.Count == 0) return false;
        if (!NodeGroup.TryGetContentBounds(sourceNodes, out var minX, out var minY, out var maxX, out var maxY))
        {
            sourceNodes.Clear();
            return false;
        }

        source = new Viewport(
            minX - group.Margin,
            minY - group.Margin,
            maxX - minX + group.Margin * 2d,
            maxY - minY + group.Margin * 2d);
        return true;
    }

    private static WorkflowForkResult ForkNodes(
        ITreeComponent tree,
        List<INodeComponent> sourceNodes,
        Viewport source,
        Viewport destination,
        IComponentFactory? factory)
    {
        if (sourceNodes.Count == 0) return new WorkflowForkResult([], []);

        var scale = tree.Layout?.Scale;
        var scaleX = scale?.Horizontal ?? 1d;
        var scaleY = scale?.Vertical ?? 1d;

        var document = new WorkflowForkDocument();
        var slotLocations = new Dictionary<ISlotComponent, SlotLocation>(
            WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);

        for (var nodeIndex = 0; nodeIndex < sourceNodes.Count; nodeIndex++)
        {
            var node = sourceNodes[nodeIndex];
            var worldAnchor = node.GetWorldAnchor();
            var worldSize = node.GetWorldSize();
            var descriptor = new WorkflowForkNode
            {
                TypeKey = RequireWireName(node.GetType(), nodeIndex),
                HelperTypeKey = ComponentStateCodec.WireNameOf(node.GetHelper().GetType()),
                StateJson = ComponentStateCodec.Capture(node, ComponentStateCodec.FullExclusions),
                AnchorX = worldAnchor.Horizontal,
                AnchorY = worldAnchor.Vertical,
                AnchorLayer = worldAnchor.Layer,
                SizeWidth = worldSize.Width,
                SizeHeight = worldSize.Height,
            };

            var slotIndex = 0;
            foreach (var slot in node.Slots)
            {
                if (slot is null) continue;

                var anchor = slot.Anchor;
                descriptor.Slots.Add(new WorkflowForkSlot
                {
                    TypeKey = RequireWireName(slot.GetType(), slotIndex),
                    HelperTypeKey = ComponentStateCodec.WireNameOf(slot.GetHelper().GetType()),
                    Channel = slot.Channel,
                    StateJson = ComponentStateCodec.Capture(slot, ComponentStateCodec.FullExclusions),
                    AnchorX = anchor.Horizontal,
                    AnchorY = anchor.Vertical,
                    AnchorLayer = anchor.Layer,
                });
                slotLocations[slot] = new SlotLocation(nodeIndex, slotIndex);
                slotIndex++;
            }

            document.Nodes.Add(descriptor);
        }

        foreach (var link in tree.Links)
        {
            if (link is null || link.Sender is null || link.Receiver is null) continue;
            if (link.Sender.Parent is null || link.Receiver.Parent is null) continue;
            if (!slotLocations.TryGetValue(link.Sender, out var senderLocation)) continue;
            if (!slotLocations.TryGetValue(link.Receiver, out var receiverLocation)) continue;

            document.Links.Add(new WorkflowForkLink
            {
                TypeKey = RequireWireName(link.GetType(), document.Links.Count),
                HelperTypeKey = ComponentStateCodec.WireNameOf(link.GetHelper().GetType()),
                StateJson = ComponentStateCodec.Capture(link, ComponentStateCodec.FullExclusions),
                IsVisible = link.IsVisible,
                SenderNodeIndex = senderLocation.NodeIndex,
                SenderSlotIndex = senderLocation.SlotIndex,
                ReceiverNodeIndex = receiverLocation.NodeIndex,
                ReceiverSlotIndex = receiverLocation.SlotIndex,
            });
        }

        // 先序列化再读回：克隆得到的组件全部来自归档，而不是对具体节点类型的手写拷贝。
        var json = VeloxJsonSerializer.Serialize(document, indented: false);
        var restored = VeloxJsonSerializer.Deserialize<WorkflowForkDocument>(json)
                       ?? throw new WorkflowSnapshotException(
                           WorkflowSnapshotError.InvalidData,
                           "The forked fragment document could not be read back.");

        return Materialize(
            tree,
            restored,
            destination.Horizontal - source.Horizontal,
            destination.Vertical - source.Vertical,
            scaleX,
            scaleY,
            factory ?? new DefaultComponentFactory());
    }

    private static WorkflowForkResult Materialize(
        ITreeComponent tree,
        WorkflowForkDocument document,
        double collapsedOffsetX,
        double collapsedOffsetY,
        double scaleX,
        double scaleY,
        IComponentFactory factory)
    {
        var worldOffsetX = collapsedOffsetX * scaleX;
        var worldOffsetY = collapsedOffsetY * scaleY;

        var nodes = new List<INodeComponent>(document.Nodes.Count);
        var slotsByNode = new List<ISlotComponent[]>(document.Nodes.Count);
        var allSlots = new List<ISlotComponent>();

        for (var nodeIndex = 0; nodeIndex < document.Nodes.Count; nodeIndex++)
        {
            var descriptor = document.Nodes[nodeIndex];
            var clone = factory.CreateNode(descriptor.TypeKey)
                        ?? throw Unknown(descriptor.TypeKey, nodeIndex, "node");
            // 构造函数可能已按默认选择器建过一批插槽；Populate 会换掉枚举器里的条目，但旧条目还留在 Slots。
            var staleProviderSlots = CollectProviderSlots(clone);

            ComponentStateCodec.Populate(clone, descriptor.StateJson);
            DropReplacedProviderSlots(clone, staleProviderSlots);

            var mappedSlots = new ISlotComponent[descriptor.Slots.Count];
            var inlineSlots = new List<ISlotComponent>();
            foreach (var inline in clone.Slots)
            {
                if (inline is not null) inlineSlots.Add(inline);
            }

            var used = new bool[inlineSlots.Count];
            for (var slotIndex = 0; slotIndex < descriptor.Slots.Count; slotIndex++)
            {
                var slotDescriptor = descriptor.Slots[slotIndex];
                var candidate = FindInlineSlot(inlineSlots, used, slotIndex, slotDescriptor.TypeKey);
                ISlotComponent slot;
                if (candidate >= 0)
                {
                    used[candidate] = true;
                    slot = inlineSlots[candidate];
                }
                else
                {
                    slot = factory.CreateSlot(slotDescriptor.TypeKey)
                           ?? throw Unknown(slotDescriptor.TypeKey, slotIndex, "slot");
                }

                ComponentStateCodec.Populate(slot, slotDescriptor.StateJson);
                slot.Parent = clone;
                slot.Channel = slotDescriptor.Channel;
                slot.Anchor = new Anchor(slotDescriptor.AnchorX, slotDescriptor.AnchorY, slotDescriptor.AnchorLayer);
                // 外部连线不随 Fork 过来，状态位等内部连线挂好后再统一重算。
                slot.State = SlotState.StandBy;
                if (!string.IsNullOrEmpty(slotDescriptor.HelperTypeKey))
                {
                    var slotHelper = factory.CreateSlotHelper(slot, slotDescriptor.HelperTypeKey);
                    if (slotHelper is not null) slot.SetHelper(slotHelper);
                }

                mappedSlots[slotIndex] = slot;
                allSlots.Add(slot);
            }

            clone.Slots.Clear();
            foreach (var slot in mappedSlots) clone.Slots.Add(slot);

            clone.Anchor = new Anchor(
                descriptor.AnchorX + worldOffsetX,
                descriptor.AnchorY + worldOffsetY,
                descriptor.AnchorLayer);
            clone.Size = new Size(descriptor.SizeWidth, descriptor.SizeHeight);

            if (!string.IsNullOrEmpty(descriptor.HelperTypeKey))
            {
                var nodeHelper = factory.CreateNodeHelper(clone, descriptor.HelperTypeKey);
                if (nodeHelper is not null) clone.SetHelper(nodeHelper);
            }

            nodes.Add(clone);
            slotsByNode.Add(mappedSlots);
        }

        var links = new List<ILinkComponent>(document.Links.Count);
        var visibility = new List<bool>(document.Links.Count);
        for (var linkIndex = 0; linkIndex < document.Links.Count; linkIndex++)
        {
            var descriptor = document.Links[linkIndex];
            if (descriptor.SenderNodeIndex < 0 || descriptor.SenderNodeIndex >= slotsByNode.Count
                || descriptor.ReceiverNodeIndex < 0 || descriptor.ReceiverNodeIndex >= slotsByNode.Count)
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.EdgeEndpointInvalid,
                    $"Fork link descriptor {linkIndex} names a node that does not exist.");
            }

            var senderSlots = slotsByNode[descriptor.SenderNodeIndex];
            var receiverSlots = slotsByNode[descriptor.ReceiverNodeIndex];
            if (descriptor.SenderSlotIndex < 0 || descriptor.SenderSlotIndex >= senderSlots.Length
                || descriptor.ReceiverSlotIndex < 0 || descriptor.ReceiverSlotIndex >= receiverSlots.Length)
            {
                throw new WorkflowSnapshotException(
                    WorkflowSnapshotError.EdgeEndpointInvalid,
                    $"Fork link descriptor {linkIndex} names a slot that does not exist.");
            }

            var link = factory.CreateLink(descriptor.TypeKey)
                       ?? throw Unknown(descriptor.TypeKey, links.Count, "link");
            ComponentStateCodec.Populate(link, descriptor.StateJson);
            link.Sender = senderSlots[descriptor.SenderSlotIndex];
            link.Receiver = receiverSlots[descriptor.ReceiverSlotIndex];
            if (!string.IsNullOrEmpty(descriptor.HelperTypeKey))
            {
                var linkHelper = factory.CreateLinkHelper(link, descriptor.HelperTypeKey);
                if (linkHelper is not null) link.SetHelper(linkHelper);
            }

            links.Add(link);
            visibility.Add(descriptor.IsVisible);
        }

        var nodeArray = nodes.ToArray();
        var linkArray = links.ToArray();
        var visibilityArray = visibility.ToArray();
        var slotArray = allSlots.ToArray();

        tree.StandardSubmit(new ActionPair(
            () =>
            {
                foreach (var node in nodeArray)
                {
                    node.Parent = tree;
                    tree.Nodes.Add(node);
                }

                for (var i = 0; i < linkArray.Length; i++)
                {
                    WorkflowLinkEx.RestoreLinkToTree(tree, linkArray[i]);
                    linkArray[i].IsVisible = visibilityArray[i];
                }

                foreach (var slot in slotArray) slot.GetHelper().UpdateState();
            },
            () =>
            {
                for (var i = linkArray.Length - 1; i >= 0; i--)
                {
                    WorkflowLinkEx.RemoveLinkFromTree(tree, linkArray[i]);
                }

                for (var i = nodeArray.Length - 1; i >= 0; i--)
                {
                    tree.Nodes.Remove(nodeArray[i]);
                    nodeArray[i].Parent = null;
                }

                foreach (var slot in slotArray) slot.GetHelper().UpdateState();
            }));

        return new WorkflowForkResult(nodeArray, linkArray);
    }

    private static List<ISlotComponent> CollectProviderSlots(INodeComponent node)
    {
        var slots = new List<ISlotComponent>();
        if (node.GetHelper() is not IConditionalSlotRegistry registry) return slots;

        foreach (var provider in registry.Providers)
        {
            if (provider is null) continue;
            foreach (var entry in provider.Slots)
            {
                if (entry?.Slot is { } slot) slots.Add(slot);
            }
        }

        return slots;
    }

    // 枚举器条目在 Populate 时整批重建，但构造函数先建的旧插槽还留在 clone.Slots 里；不清掉就会抢在真条目前面被按位置匹配走。
    private static void DropReplacedProviderSlots(INodeComponent clone, List<ISlotComponent> stale)
    {
        if (stale.Count == 0) return;

        var live = CollectProviderSlots(clone);
        var liveSet = new HashSet<ISlotComponent>(live, WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        var kept = new List<ISlotComponent>();
        var seen = new HashSet<ISlotComponent>(WorkflowReferenceEqualityComparer<ISlotComponent>.Instance);
        foreach (var slot in clone.Slots)
        {
            if (slot is null || !seen.Add(slot)) continue;
            if (ContainsReference(stale, slot) && !liveSet.Contains(slot)) continue;
            kept.Add(slot);
        }

        foreach (var slot in live)
        {
            if (slot is not null && seen.Add(slot)) kept.Add(slot);
        }

        // Clear 只发 Reset，不逐项触发删除命令；重加已入表的实例命中 CreateSlot 的幂等守卫。
        clone.Slots.Clear();
        foreach (var slot in kept) clone.Slots.Add(slot);
    }

    private static bool ContainsReference(IReadOnlyList<ISlotComponent> slots, ISlotComponent slot)
    {
        for (var i = 0; i < slots.Count; i++)
        {
            if (ReferenceEquals(slots[i], slot)) return true;
        }

        return false;
    }

    private static int FindInlineSlot(
        List<ISlotComponent> inlineSlots,
        bool[] used,
        int preferredIndex,
        string typeKey)
    {
        if (preferredIndex >= 0 && preferredIndex < inlineSlots.Count
            && !used[preferredIndex] && MatchesType(inlineSlots[preferredIndex], typeKey))
        {
            return preferredIndex;
        }

        for (var i = 0; i < inlineSlots.Count; i++)
        {
            if (!used[i] && MatchesType(inlineSlots[i], typeKey)) return i;
        }

        return -1;
    }

    private static bool MatchesType(ISlotComponent slot, string typeKey)
        => string.Equals(ComponentStateCodec.WireNameOf(slot.GetType()), typeKey, StringComparison.Ordinal);

    private static string RequireWireName(Type type, int descriptorId)
        => ComponentStateCodec.WireNameOf(type)
           ?? throw new WorkflowSnapshotException(
               WorkflowSnapshotError.ComponentNotArchivable,
               $"'{type.FullName}' has no archive wire name and cannot be forked.",
               descriptorId,
               type.FullName);

    private static WorkflowSnapshotException Unknown(string typeKey, int descriptorId, string category)
        => new(
            WorkflowSnapshotError.UnknownComponentType,
            $"The {category} type key '{typeKey}' names nothing registered in this build.",
            descriptorId,
            typeKey);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private readonly struct SlotLocation(int nodeIndex, int slotIndex)
    {
        public int NodeIndex { get; } = nodeIndex;

        public int SlotIndex { get; } = slotIndex;
    }
}
