using System.Linq;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Standard operations for a workflow node: commands, slot creation, placement/size hooks, broadcast and traversal.</summary>
public static class WorkflowNodeEx
{
    /// <summary>Returns the standard commands a node helper drives.</summary>
    public static IReadOnlyCollection<IVeloxCommand> GetStandardCommands
        (this INodeComponent component)
        =>
        [
            component.SetAnchorCommand,
            component.SetSizeCommand,
            component.CreateSlotCommand,
            component.DeleteCommand,
            component.ReceiveCommand,
            component.BroadcastCommand,
            component.ReverseBroadcastCommand
        ];

    /// <summary>Adds <paramref name="slot"/> to the node, as one undoable step when the node is attached.</summary>
    public static void StandardCreateSlot(this INodeComponent component, ISlotComponent slot)
    {
        if (component is null) return;

        // Idempotency guard: a slot already registered with this node (same reference) is a
        // re-dispatch of a slot that construction or a prior CreateSlot already created. Without
        // this, a late deferred dispatch would take the attached branch below and push a phantom
        // undo entry whose Undo would then tear the slot out of the node.
        if (component.Slots.Any(s => ReferenceEquals(s, slot)))
            return;

        var oldParent = slot.Parent;
        var newParent = component;
        if (component.Parent is null)
        {
            slot.Parent = newParent;
            // Use reference-equality check instead of EqualityComparer<T>.Default
            // to guarantee no duplicate entries even if slot types override Equals.
            if (!component.Slots.Any(s => ReferenceEquals(s, slot)))
                component.Slots.Add(slot);
            return;
        }
        component.Parent.GetHelper().Submit(new ActionPair(
            () =>
            {
                slot.Parent = newParent;
                if (!component.Slots.Any(s => ReferenceEquals(s, slot)))
                    component.Slots.Add(slot);
            },
            () =>
            {
                component.Slots.Remove(slot);
                slot.Parent = oldParent;
            }));
    }

    // The Anchor/Size getters collapse toward the world origin by Layout.Scale (value / scale), so
    // in-place mutation of the returned value would write to a discarded copy. All mutations must go
    // through the property setters, which store the ORIGINAL world value.

    /// <summary>Returns the node's stored world anchor — the value its setter accepts — undoing the getter's scale collapse.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="component"/> is <see langword="null"/>.</exception>
    public static Anchor GetWorldAnchor(this INodeComponent component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        return component is NodeDefaultViewModel node
            ? node.StoredAnchor
            : component.Anchor.Expand(component.Parent?.Layout?.Scale);
    }

    // 直接读默认节点的世界字段，不在非单位 Scale 下为 Collapse/Expand 创建临时 Anchor/Size。
    internal static void ReadWorldAnchor(
        INodeComponent component, out double horizontal, out double vertical, out int layer)
    {
        if (component is NodeDefaultViewModel node)
        {
            horizontal = node.StoredAnchorX;
            vertical = node.StoredAnchorY;
            layer = node.StoredAnchorLayer;
            return;
        }

        var world = component.GetWorldAnchor();
        horizontal = world.Horizontal;
        vertical = world.Vertical;
        layer = world.Layer;
    }

    // 读出节点在折叠画布局部帧里的位置与尺寸；默认节点按字段值除以 Scale，不分配几何对象。
    internal static void ReadViewGeometry(
        INodeComponent component, out double horizontal, out double vertical, out double width, out double height)
    {
        var scale = component.Parent?.Layout?.Scale;
        var sx = scale is null || scale.Horizontal == 0d ? 1d : 1d / scale.Horizontal;
        var sy = scale is null || scale.Vertical == 0d ? 1d : 1d / scale.Vertical;
        if (component is NodeDefaultViewModel node)
        {
            horizontal = node.StoredAnchorX * sx;
            vertical = node.StoredAnchorY * sy;
            width = node.StoredSizeWidth * sx;
            height = node.StoredSizeHeight * sy;
            return;
        }

        var anchor = component.Anchor;
        var size = component.Size;
        horizontal = anchor.Horizontal;
        vertical = anchor.Vertical;
        width = size.Width;
        height = size.Height;
    }

    /// <summary>Returns the node's stored world size — the value its setter accepts — undoing the getter's scale collapse.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="component"/> is <see langword="null"/>.</exception>
    public static Size GetWorldSize(this INodeComponent component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        return component is NodeDefaultViewModel node
            ? node.StoredSize
            : component.Size.Expand(component.Parent?.Layout?.Scale);
    }

    /// <summary>Sets the node's anchor to <paramref name="anchor"/> and notifies listeners.</summary>
    public static void StandardSetAnchor(this INodeComponent component, Anchor anchor)
    {
        if (component is null) return;
        // `anchor` is already a world coordinate (the frame the getter's collapse divides); store directly.
        // 通知归 setter：Anchor/Size 的实现必须在 setter 里发 PropertyChanged，标准实现与生成器都是这样做的。
        component.Anchor = new Anchor(anchor.Horizontal, anchor.Vertical, anchor.Layer);
    }

    /// <summary>Sets only the node's layer, keeping its world position.</summary>
    public static void StandardSetLayer(this INodeComponent component, int layer)
    {
        if (component is null) return;
        var world = component.GetWorldAnchor();
        component.Anchor = new Anchor(world.Horizontal, world.Vertical, layer);
    }
    /// <summary>Sets the node's size to <paramref name="size"/> once the resizing hooks allow it.</summary>
    public static void StandardSetSize(this INodeComponent component, Size size)
    {
        if (component is null) return;
        var from = component.Size;
        var to = new Size(size.Width, size.Height);

        var events = component.GetHelper() as INodeEvents;
        var handle = events?.RaiseResizing(from, to) ?? new WorkflowEventHandle();
        if (handle.PreventDefault) return;

        component.Size = to;

        events?.RaiseResized(from, to, handle);
    }

    /// <summary>Moves the node by the view-space delta <paramref name="offset"/> once the moving hooks allow it.</summary>
    public static void StandardMove(this INodeComponent component, Offset offset)
    {
        if (component is null) return;
        StandardMove(component, offset.Horizontal, offset.Vertical);
    }

    /// <summary>Moves the node by the view-space delta <paramref name="horizontal"/>/<paramref name="vertical"/> once the moving hooks allow it.</summary>
    /// <remarks>
    /// The two-number form is what an adapter's drag loop calls: the delta is a value, so no <see cref="Offset"/> is
    /// created and no later mutation of the caller's numbers can reach a delayed execution. A helper implementing
    /// <see cref="INodeMoveEvents"/> raises both phases from one <see cref="NodeMoveEventArgs"/>; with no subscribers
    /// the event shape — both anchors, the handle and the argument — is skipped entirely.
    /// </remarks>
    public static void StandardMove(this INodeComponent component, double horizontal, double vertical)
    {
        if (component is null) return;

        if (component.GetHelper() is INodeMoveEvents shared)
        {
            if (!shared.HasMoveSubscribers)
            {
                MoveModel(component, horizontal, vertical);
                return;
            }

            var (from, to) = ComputePlacement(component, horizontal, vertical);
            var handle = new WorkflowEventHandle();
            var args = new NodeMoveEventArgs(component, from, to, handle);
            shared.RaiseMoving(args);
            if (handle.PreventDefault) return;

            component.Anchor = to;
            shared.RaiseMoved(args);
            return;
        }

        var events = component.GetHelper() as INodeEvents;
        if (events is null)
        {
            MoveModel(component, horizontal, vertical);
            return;
        }

        var (legacyFrom, legacyTo) = ComputePlacement(component, horizontal, vertical);
        var legacyHandle = events.RaiseMoving(legacyFrom, legacyTo);
        if (legacyHandle.PreventDefault) return;

        component.Anchor = legacyTo;
        events.RaiseMoved(legacyFrom, legacyTo, legacyHandle);
    }

    // 事件里的两端都写成**世界坐标的完整落位**（含图层）：宿主若拿 `To` 自己落位、或存 `From` 以后撤销，
    // 都不会把节点的图层悄悄抹成 0。`Expand` 在 1 缩放时返回原实例，事件里各拷一份，免得宿主改到模型。
    private static (Anchor From, Anchor To) ComputePlacement(
        INodeComponent component, double horizontal, double vertical)
    {
        // `horizontal`/`vertical` are a view-space (drag) delta: the collapsed anchor moves by them, then convert back
        // to world so the node visual follows the pointer exactly (world' = (collapsed + delta) * scale).
        if (component is NodeDefaultViewModel node)
        {
            var scale = component.Parent?.Layout?.Scale;
            var sx = scale is null || scale.Horizontal == 0d ? 1d : scale.Horizontal;
            var sy = scale is null || scale.Vertical == 0d ? 1d : scale.Vertical;
            var worldX = node.StoredAnchorX;
            var worldY = node.StoredAnchorY;
            var layer = node.StoredAnchorLayer;
            return (
                new Anchor(worldX, worldY, layer),
                new Anchor(worldX + (horizontal * sx), worldY + (vertical * sy), layer));
        }

        var view = component.Anchor;
        var fallbackScale = component.Parent?.Layout?.Scale;
        var world = view.Expand(fallbackScale);
        var from = new Anchor(world.Horizontal, world.Vertical, world.Layer);
        var to = new Anchor(view.Horizontal + horizontal, view.Vertical + vertical, view.Layer).Expand(fallbackScale);
        return (from, to);
    }

    // 没有监听者、Helper 也没有事件能力时只写模型：不造锚点副本、句柄或事件参数。
    private static void MoveModel(INodeComponent component, double horizontal, double vertical)
    {
        if (component is NodeDefaultViewModel node)
        {
            var scale = component.Parent?.Layout?.Scale;
            var sx = scale is null || scale.Horizontal == 0d ? 1d : scale.Horizontal;
            var sy = scale is null || scale.Vertical == 0d ? 1d : scale.Vertical;
            component.Anchor = new Anchor(
                node.StoredAnchorX + (horizontal * sx),
                node.StoredAnchorY + (vertical * sy),
                node.StoredAnchorLayer);
            return;
        }

        var view = component.Anchor;
        var fallbackScale = component.Parent?.Layout?.Scale;
        component.Anchor = new Anchor(view.Horizontal + horizontal, view.Vertical + vertical, view.Layer).Expand(fallbackScale);
    }

    /// <summary>Delivers <paramref name="parameter"/> along every outgoing connection, after access validation.</summary>
    public static async Task StandardBroadcastAsync(this INodeComponent component, object? parameter, CancellationToken ct = default)
    {
        var sourceNode = component ?? throw new ArgumentException($"The component is null.");

        List<(INodeComponent Node, ITaskContext Context)> nodes = [];
        foreach (var sender in component.Slots.ToArray())
        {
            ct.ThrowIfCancellationRequested();

            foreach (var receiver in sender.Targets.ToArray())
            {
                ct.ThrowIfCancellationRequested();

                var receiverNode = receiver.Parent;
                if (receiverNode is null) continue;

                // First build the task context for this delivery, then use it for runtime real-time validation (a failed validation is treated as unconnected).
                var ctx = new TaskContext(NodeInput.Single(new InputArrival(value: parameter)), sender, receiver);
                if (!await ValidateEdgeAsync(sourceNode, sender, receiver, ctx, ct).ConfigureAwait(false))
                    continue;

                nodes.Add((receiverNode, ctx));
            }
        }

        foreach (var (node, ctx) in nodes)
        {
            ct.ThrowIfCancellationRequested();
            node.ReceiveCommand.Execute(ctx);
        }
    }

    /// <summary>Delivers <paramref name="parameter"/> along every incoming connection, after access validation.</summary>
    public static async Task StandardReverseBroadcastAsync(this INodeComponent component, object? parameter, CancellationToken ct = default)
    {
        var sourceNode = component ?? throw new ArgumentException($"The component is null.");

        List<(INodeComponent Node, ITaskContext Context)> nodes = [];
        foreach (var receiver in component.Slots.ToArray())
        {
            ct.ThrowIfCancellationRequested();

            foreach (var sender in receiver.Sources.ToArray())
            {
                ct.ThrowIfCancellationRequested();

                var senderNode = sender.Parent;
                if (senderNode is null) continue;

                // First build the task context for this delivery, then use it for runtime real-time validation (a failed validation is treated as unconnected).
                var ctx = new TaskContext(NodeInput.Single(new InputArrival(value: parameter)), sender, receiver);
                if (!await ValidateEdgeAsync(sourceNode, sender, receiver, ctx, ct).ConfigureAwait(false))
                    continue;

                nodes.Add((senderNode, ctx));
            }
        }

        foreach (var (node, ctx) in nodes)
        {
            ct.ThrowIfCancellationRequested();
            node.ReceiveCommand.Execute(ctx);
        }
    }

    /// <summary>
    /// Search downstream (forward) nodes along the propagation chain starting from the given node.
    /// Uses BFS with depth limiting and an optional predicate filter.
    /// </summary>
    /// <param name="component">The starting node.</param>
    /// <param name="predicate">Optional filter predicate. If null, all reachable nodes are returned.</param>
    /// <param name="maxDepth">Maximum search depth. 0 means unlimited.</param>
    /// <returns>An enumerable of matching downstream nodes (excluding the starting node).</returns>
    public static IEnumerable<INodeComponent> SearchForwardNodes(
        this INodeComponent component,
        Func<INodeComponent, bool>? predicate = null,
        int maxDepth = 0)
    {
        return SearchRelativeNodesCore(component, forward: true, predicate, maxDepth);
    }

    /// <summary>
    /// Search upstream (reverse) nodes along the propagation chain starting from the given node.
    /// Uses BFS with depth limiting and an optional predicate filter.
    /// </summary>
    /// <param name="component">The starting node.</param>
    /// <param name="predicate">Optional filter predicate. If null, all reachable nodes are returned.</param>
    /// <param name="maxDepth">Maximum search depth. 0 means unlimited.</param>
    /// <returns>An enumerable of matching upstream nodes (excluding the starting node).</returns>
    public static IEnumerable<INodeComponent> SearchReverseNodes(
        this INodeComponent component,
        Func<INodeComponent, bool>? predicate = null,
        int maxDepth = 0)
    {
        return SearchRelativeNodesCore(component, forward: false, predicate, maxDepth);
    }

    /// <summary>
    /// Search both forward and reverse nodes simultaneously along the propagation chain.
    /// </summary>
    /// <param name="component">The starting node.</param>
    /// <param name="predicate">Optional filter predicate. If null, all reachable nodes are returned.</param>
    /// <param name="maxDepth">Maximum search depth. 0 means unlimited.</param>
    /// <returns>An enumerable of matching nodes from both directions (excluding the starting node).</returns>
    public static IEnumerable<INodeComponent> SearchAllRelativeNodes(
        this INodeComponent component,
        Func<INodeComponent, bool>? predicate = null,
        int maxDepth = 0)
    {
        var visited = new HashSet<INodeComponent> { component };
        foreach (var node in SearchRelativeNodesCore(component, true, null, maxDepth, visited))
        {
            if (predicate is null || predicate(node)) yield return node;
        }
        foreach (var node in SearchRelativeNodesCore(component, false, null, maxDepth, visited))
        {
            if (predicate is null || predicate(node)) yield return node;
        }
    }

    private static IEnumerable<INodeComponent> SearchRelativeNodesCore(
        INodeComponent start,
        bool forward,
        Func<INodeComponent, bool>? predicate,
        int maxDepth,
        HashSet<INodeComponent>? visited = null)
    {
        visited ??= [start];
        var queue = new Queue<(INodeComponent Node, int Depth)>();
        queue.Enqueue((start, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();

            if (maxDepth > 0 && depth >= maxDepth) continue;

            foreach (var slot in current.Slots)
            {
                var neighbors = forward ? slot.Targets : slot.Sources;
                foreach (var neighbor in neighbors)
                {
                    var neighborNode = neighbor.Parent;
                    if (neighborNode is null || !visited.Add(neighborNode)) continue;

                    if (predicate is null || predicate(neighborNode))
                    {
                        yield return neighborNode;
                    }

                    queue.Enqueue((neighborNode, depth + 1));
                }
            }
        }
    }

    /// <summary>Deletes the node and its connections as one undoable step, once the deleting hooks allow it.</summary>
    public static void StandardDelete(this INodeComponent component)
    {
        if (component is null) return;
        if (component.Parent is null)
        {
            WorkflowGuard.Fail("The node is not attached to a tree; deletion cannot be performed.");
            return;
        }

        var events = component.GetHelper() as INodeEvents;
        var handle = events?.RaiseDeleting() ?? new WorkflowEventHandle();
        if (handle.PreventDefault) return;

        var tree = component.Parent;
        var oldParent = component.Parent;

        // Core change of approach 2: collect only "valid" connections (connections where both endpoint nodes exist)
        var connectionsToRemove = new List<ILinkComponent>();

        foreach (var slot in component.Slots)
        {
            // Only collect connections whose target node exists in the same tree
            foreach (var target in slot.Targets)
            {
                if (target.Parent?.Parent == tree) // key check: ensure the target node exists in the same tree
                {
                    if (tree.LinksMap.TryGetValue(slot, out var dic) && dic.TryGetValue(target, out var link))
                    {
                        connectionsToRemove.Add(link);
                    }
                }
            }

            // Only collect connections whose source node exists in the same tree
            foreach (var source in slot.Sources)
            {
                if (source.Parent?.Parent == tree) // key check: ensure the source node exists in the same tree
                {
                    if (tree.LinksMap.TryGetValue(source, out var dic) && dic.TryGetValue(slot, out var link))
                    {
                        connectionsToRemove.Add(link);
                    }
                }
            }
        }

        // Deduplicate the connections
        var distinctConnections = connectionsToRemove.Distinct().ToList();

        // Handle all deletions with a single atomic operation
        tree.GetHelper().Submit(new ActionPair(
            // Redo: perform the deletion
            () =>
            {
                ExecuteNodeDeletion(tree, component, distinctConnections);
            },
            // Undo: undo the deletion
            () =>
            {
                RestoreNode(tree, component, oldParent, distinctConnections);
            }
        ));

        events?.RaiseDeleted(handle);
    }

    private static void ExecuteNodeDeletion(
        ITreeComponent tree,
        INodeComponent node,
        List<ILinkComponent> connections)
    {
        // Phase 1: break all connection relations
        foreach (var link in connections)
        {
            WorkflowLinkEx.RemoveLinkFromTree(tree, link);
        }

        // Phase 2: break the slots' parent-child relations
        foreach (var slot in node.Slots.ToArray())
        {
            slot.Parent = null;
        }

        // Phase 3: delete the node itself
        tree.Nodes.Remove(node);
        node.Parent = null;

        // Phase 4: batch-update the state of all affected components
        UpdateAllAffectedStates(connections, node.Slots);
    }

    private static void RestoreNode(
        ITreeComponent tree,
        INodeComponent node,
        ITreeComponent oldParent,
        List<ILinkComponent> connections)
    {
        // Phase 1: restore the node itself
        node.Parent = oldParent;
        if (!tree.Nodes.Contains(node))
        {
            tree.Nodes.Add(node);
        }

        // Phase 2: restore the slots' parent-child relations
        foreach (var slot in node.Slots)
        {
            slot.Parent = node;
        }

        // Phase 3: restore all connections (now safe because they are all valid)
        foreach (var link in connections)
        {
            WorkflowLinkEx.RestoreLinkToTree(tree, link);
        }

        // Phase 4: batch-update the state of all affected components
        UpdateAllAffectedStates(connections, node.Slots);

        // Raise property-changed notifications
        node.OnPropertyChanged(nameof(node.Slots));
        foreach (var slot in node.Slots)
        {
            slot.OnPropertyChanged(nameof(slot.Targets));
            slot.OnPropertyChanged(nameof(slot.Sources));
            slot.GetHelper().UpdateState();
        }
    }

    private static void UpdateAllAffectedStates(
        List<ILinkComponent> connections,
        IList<ISlotComponent> slots)
    {
        var allAffectedSlots = new HashSet<ISlotComponent>(slots);

        foreach (var link in connections)
        {
            allAffectedSlots.Add(link.Sender);
            allAffectedSlots.Add(link.Receiver);
        }

        foreach (var slot in allAffectedSlots)
        {
            slot.GetHelper().UpdateState();
        }
    }

    // 运行时边校验走信号；未处理时保持旧默认（允许）。
    private static async Task<bool> ValidateEdgeAsync(
        INodeComponent node,
        ISlotComponent sender,
        ISlotComponent receiver,
        IAccessContext access,
        CancellationToken ct)
    {
        var payload = access.Value;
        var signal = new RuntimeValidateEdgeSignal(sender, receiver, payload);
        var response = await DefaultEngineSignalPort.Instance.SendAsync(
            node,
            signal,
            new EngineSignalContext(
                signal, node, access, null, access as ITaskContext, payload, NoOpEngineSignalPublisher.Instance),
            ct).ConfigureAwait(false);

        return !response.Handled || response.Value;
    }
}
