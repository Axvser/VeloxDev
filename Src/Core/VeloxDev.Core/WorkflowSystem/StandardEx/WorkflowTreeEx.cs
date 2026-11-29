using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using VeloxDev.MVVM;

namespace VeloxDev.WorkflowSystem.StandardEx;

/// <summary>Standard operations for a workflow tree: commands, node and link lifecycle, connection building, undo/redo and degree queries.</summary>
public static class WorkflowTreeEx
{
    private static readonly ConditionalWeakTable<ITreeComponent, TreeCache> _cache = new();

    /// <summary>Returns the standard commands a tree helper drives.</summary>
    public static IReadOnlyCollection<IVeloxCommand> GetStandardCommands(this ITreeComponent component)
        =>
        [
            component.CreateNodeCommand,
            component.SetPointerCommand,
            component.ResetVirtualLinkCommand,
            component.SendConnectionCommand,
            component.ReceiveConnectionCommand,
            component.SubmitCommand,
            component.RedoCommand,
            component.UndoCommand
        ];

    /// <summary>Creates <paramref name="node"/> in the tree, detaching it from any previous tree first.</summary>
    public static void StandardCreateNode(this ITreeComponent component, INodeComponent node)
    {
        var oldParent = node.Parent;
        var newParent = component;
        // Detach the node from its previous tree first. A detached node (first CreateNode)
        // has nothing to detach — skip, otherwise StandardDelete's attachment guard fires.
        if (node.Parent is not null)
        {
            node.GetHelper().Delete();
        }
        component.StandardSubmit(new ActionPair(
            () => CreateNodeRedo(component, node, newParent),
            () => CreateNodeUndo(component, node, oldParent)));
    }

    /// <summary>Moves the virtual link's receiver to <paramref name="anchor"/>, keeping the sender's layer.</summary>
    public static void StandardSetPointer(this ITreeComponent component, Anchor anchor)
    {
        // 指针只带得动位置：这一端落在哪一层，由这条虚拟连线**起点那一端**决定 —— 起点是
        // `StandardSendConnection` 从真实插槽整个拷过来的（含图层）。这样各家适配器交给这里的锚
        // 带不带图层都不影响结果：两端同层，橡皮筋不会一半在源节点的层、一半在第 0 层。
        // VirtualLink 是可写的模型属性；宿主清空它时指针移动只是无目标，不能空引用。
        if (component.VirtualLink is not { Sender: { } sender, Receiver: { } receiver })
        {
            return;
        }

        var start = sender.Anchor;
        receiver.Anchor = new Anchor(anchor.Horizontal, anchor.Vertical, start.Layer);
        component.VirtualLink.OnPropertyChanged(nameof(component.VirtualLink.Receiver));
        component.OnPropertyChanged(nameof(component.VirtualLink));
    }

    /// <summary>Moves the virtual link's receiver to a canvas-local point, keeping the sender's layer.</summary>
    /// <remarks>
    /// The number-based counterpart of <see cref="StandardSetPointer(ITreeComponent, Anchor)"/>: a surface move with
    /// no connection drag stores nothing, so it allocates nothing; only a live receiver port gets a placement.
    /// <para>
    /// A connection drag is exactly when the virtual link is visible: <see cref="StandardSendConnection"/> shows it
    /// and <see cref="StandardResetVirtualLink"/> hides it. While it is hidden its endpoints are never drawn, so a
    /// write there is not observable. The guard is what makes the promise hold for a default tree, whose virtual
    /// link always carries both endpoints — without it every surface move paid for a placement nobody reads.
    /// </para>
    /// </remarks>
    /// <param name="component">The tree whose virtual link is being moved.</param>
    /// <param name="horizontal">Canvas-local x.</param>
    /// <param name="vertical">Canvas-local y.</param>
    public static void StandardSetPointer(this ITreeComponent component, double horizontal, double vertical)
    {
        if (component.VirtualLink is not { IsVisible: true, Sender: { } sender, Receiver: { } receiver })
        {
            return;
        }

        var start = sender.Anchor;
        receiver.Anchor = new Anchor(horizontal, vertical, start.Layer);
        component.VirtualLink.OnPropertyChanged(nameof(component.VirtualLink.Receiver));
        component.OnPropertyChanged(nameof(component.VirtualLink));
    }

    /// <summary>Closes the tree and every node, slot and link under it.</summary>
    public static async Task StandardCloseAsync(this ITreeComponent component)
    {
        component.GetHelper().Closing();

        foreach (var node in component.Nodes)
        {
            node.GetHelper().Closing();
            foreach (var slot in node.Slots)
            {
                slot.GetHelper().Closing();
            }
        }
        foreach (var link in component.Links)
        {
            link.GetHelper().Closing();
        }

        foreach (var node in component.Nodes)
        {
            await node.GetHelper().CloseAsync().ConfigureAwait(false);
            foreach (var slot in node.Slots)
            {
                await slot.GetHelper().CloseAsync().ConfigureAwait(false);
            }
        }
        foreach (var link in component.Links)
        {
            await link.GetHelper().CloseAsync().ConfigureAwait(false);
        }

        foreach (var node in component.Nodes)
        {
            node.GetHelper().Closed();
            foreach (var slot in node.Slots)
            {
                slot.GetHelper().Closed();
            }
        }
        foreach (var link in component.Links)
        {
            link.GetHelper().Closed();
        }

        component.GetHelper().Closed();
    }

    #region Connection Manager Extensions

    /// <summary>Starts building a connection from <paramref name="slot"/>.</summary>
    public static void StandardSendConnection(this ITreeComponent component, ISlotComponent slot)
    {
        if (component.VirtualLink is not { Sender: { } sender, Receiver: { } receiver })
        {
            return;
        }

        if (slot.Parent?.Parent is null)
        {
            WorkflowGuard.Fail("The slot is not attached to a tree; it cannot send a connection.");
            return;
        }

        // 1. Check the sender's capability
        bool canBeSender = slot.StandardCanBeSender();
        if (!canBeSender)
        {
            component.StandardResetVirtualLink();
            return;
        }

        // 2. Clean up connections smartly based on the sender's channel type
        component.StandardSmartCleanupSenderConnections(slot);

        // 3. Set up the virtual link
        sender.Anchor = slot.Anchor;
        receiver.Anchor = slot.Anchor;
        component.VirtualLink.IsVisible = true;

        // 4. Update state
        slot.State = SlotState.PreviewSender;
        slot.GetHelper().UpdateState();
        WorkflowInput.For(component).SetConnectionSender(slot);
    }

    /// <summary>
    /// Reports the slot currently under the pointer during a connection drag. Adapters call this on every pointer
    /// move; it updates the <see cref="SlotState.PreviewReceiver"/> bit and the virtual link's
    /// <see cref="ConnectionPreviewState"/>.
    /// </summary>
    /// <param name="component">The tree the drag belongs to.</param>
    /// <param name="slot">The candidate slot, or <see langword="null"/> when the pointer is not over one.</param>
    /// <remarks>
    /// Repeating the same candidate is cheap: the host's validation is not consulted again until the candidate
    /// changes. Call <see cref="StandardRefreshConnectionPreview"/> to force a re-check of the current candidate.
    /// </remarks>
    public static void StandardSetPreviewReceiver(
        this ITreeComponent component, ISlotComponent? slot)
        => SetPreviewReceiver(component, slot, force: false);

    /// <summary>
    /// Re-runs the check for the candidate currently under the pointer.
    /// </summary>
    /// <param name="component">The tree the drag belongs to.</param>
    /// <remarks>
    /// The entry for asynchronous host validation: start the work from <see cref="WorkflowInput.PreviewValidating"/>,
    /// then call this when the verdict lands. The method is a no-op when no connection drag is in progress.
    /// </remarks>
    public static void StandardRefreshConnectionPreview(this ITreeComponent component)
    {
        if (component is null) return;

        var input = WorkflowInput.For(component);
        if (input.ConnectionSender is null)
        {
            input.ClearConnectionPreview();
            return;
        }

        SetPreviewReceiver(component, input.PreviewReceiver, force: true);
    }

    /// <summary>
    /// Checks whether the framework would accept a connection from <paramref name="sender"/> to
    /// <paramref name="receiver"/>. Pure: no events, no state changes.
    /// </summary>
    /// <param name="component">The tree that owns both slots; its helper's
    /// <see cref="ITreeHelper.ValidateConnection"/> is the final rule.</param>
    /// <param name="sender">The port the connection would leave.</param>
    /// <param name="receiver">The port the connection would enter.</param>
    /// <returns>
    /// A passing check, or a failing one naming the first rule that refused it: direction, same node, or the
    /// helper's own validation.
    /// </returns>
    /// <exception cref="ArgumentNullException">Any argument is <see langword="null"/>.</exception>
    /// <remarks>
    /// This is the same rule set the preview uses, so a caller can ask "would this connect?" before a drag starts.
    /// It deliberately does not raise <see cref="ITreeEvents.Connecting"/>; that event is a per-attempt
    /// veto raised only when a connection is actually completed. The release path assumes the sender was validated
    /// when the drag started, while this method re-checks it so it can also be used outside a drag.
    /// </remarks>
    public static ConnectionCheck StandardCheckConnection(
        this ITreeComponent component,
        ISlotComponent sender,
        ISlotComponent receiver)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (sender is null) throw new ArgumentNullException(nameof(sender));
        if (receiver is null) throw new ArgumentNullException(nameof(receiver));

        return EvaluateConnection(component, sender, receiver, checkSender: true);
    }

    // 预览、显式查询与落手共用的规则；落手不再重查发送端能力（拖拽开始时已经验过），
    // 由 checkSender 控制，避免两处各自维护一套判定。
    private static ConnectionCheck EvaluateConnection(
        ITreeComponent component,
        ISlotComponent sender,
        ISlotComponent receiver,
        bool checkSender)
    {
        if (checkSender && !sender.StandardCanBeSender())
            return ConnectionCheck.Rejected(ConnectionRejectReason.SenderCannotSend);

        if (!receiver.StandardCanBeReceiver())
            return ConnectionCheck.Rejected(ConnectionRejectReason.ReceiverCannotReceive);

        if (ReferenceEquals(sender.Parent, receiver.Parent))
            return ConnectionCheck.Rejected(ConnectionRejectReason.SameNode);

        return component.GetHelper().ValidateConnection(sender, receiver)
            ? ConnectionCheck.Valid
            : ConnectionCheck.Rejected(ConnectionRejectReason.RejectedByRule);
    }

    private static void SetPreviewReceiver(
        ITreeComponent component, ISlotComponent? slot, bool force)
    {
        if (component is null) return;

        var input = WorkflowInput.For(component);
        var sender = input.ConnectionSender;
        if (sender is null)
        {
            input.ClearConnectionPreview();
            return;
        }

        // The pointer starts on the sender, and it is not a candidate for itself: reporting it would paint the
        // just-started drag as invalid before the pointer has moved anywhere.
        if (ReferenceEquals(slot, sender)) slot = null;

        // Moving inside the same candidate must not re-run the host's validation every frame. An explicit refresh
        // bypasses this so an asynchronous verdict can land on the candidate already under the pointer.
        if (!force && ReferenceEquals(input.PreviewReceiver, slot)) return;

        var check = slot is null
            ? ConnectionCheck.Valid
            : component.StandardCheckConnection(sender, slot);

        // A preview may tighten the framework's verdict, never relax it.
        if (slot is not null && check.IsValid)
        {
            check = input.RaisePreviewValidating(sender, slot, check);
        }

        input.SetConnectionPreview(slot, check);
    }

    /// <summary>Completes a connection at <paramref name="slot"/>.</summary>
    public static void StandardReceiveConnection(this ITreeComponent component, ISlotComponent slot)
    {
        var sender = WorkflowInput.For(component).ConnectionSender;
        if (sender is null) return;

        // Check the receiver's capability
        bool canBeReceiver = slot.StandardCanBeReceiver();
        if (!canBeReceiver)
        {
            component.StandardResetVirtualLink();
            return;
        }

        // 事件先问（可逐次否决），校验器再问（Helper 的规则）：两者任一说不，这次连接就不成立。
        var helper = component.GetHelper();
        var events = helper as ITreeEvents;
        var handle = events?.RaiseConnecting(sender, slot) ?? new WorkflowEventHandle();
        if (handle.PreventDefault)
        {
            component.StandardResetVirtualLink();
            return;
        }

        // 落手与预览共用一套规则；发送端能力在拖拽开始时已经验过，这里不重复。
        if (!EvaluateConnection(component, sender, slot, checkSender: false).IsValid)
        {
            component.StandardResetVirtualLink();
            return;
        }

        // Enforce the hard rule: check and clean up same-direction connection conflicts
        component.StandardCleanupSameDirectionConnections(sender, slot);

        // Clean up connections smartly based on the receiver's channel type
        component.StandardSmartCleanupReceiverConnections(slot);

        // Create the new connection
        component.StandardCreateNewConnection(sender, slot);

        events?.RaiseConnected(sender, slot, handle);

        // Reset state
        component.StandardResetVirtualLink();
    }

    /// <summary>Clears the virtual link and its preview state.</summary>
    public static void StandardResetVirtualLink(this ITreeComponent component)
    {
        // Reset to "no value" (NaN) rather than the origin (0,0,0): the virtual-link endpoints have no valid coordinates before a drag.
        if (component.VirtualLink is { } virtualLink)
        {
            if (virtualLink.Sender is { } sender) sender.Anchor = new Anchor(double.NaN, double.NaN, 0);
            if (virtualLink.Receiver is { } receiver) receiver.Anchor = new Anchor(double.NaN, double.NaN, 0);
            virtualLink.IsVisible = false;
        }

        // 拖拽状态只有 WorkflowInput 一份：它同时清掉发送端的 PreviewSender 位。
        WorkflowInput.For(component).ClearConnectionPreview();
    }
    #endregion

    #region Redo & Undo Extensions
    /// <summary>Redoes the last undone action.</summary>
    public static void StandardRedo(this ITreeComponent component)
    {
        var cache = GetCache(component);
        if (cache.RedoStack.TryPop(out var pair))
        {
            try
            {
                pair.Redo.Invoke();
                cache.UndoStack.Push(pair);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
    }

    /// <summary>Applies <paramref name="actionPair"/> and pushes it onto the undo history.</summary>
    public static void StandardSubmit(this ITreeComponent component, IActionPair actionPair)
    {
        var cache = GetCache(component);
        try
        {
            actionPair.Redo.Invoke();
            cache.UndoStack.Push(actionPair);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>Undoes the last action.</summary>
    public static void StandardUndo(this ITreeComponent component)
    {
        var cache = GetCache(component);
        if (cache.UndoStack.TryPop(out var pair))
        {
            try
            {
                pair.Undo.Invoke();
                cache.RedoStack.Push(pair);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }
    }

    /// <summary>Clears the undo and redo histories.</summary>
    public static void StandardClearHistory(this ITreeComponent component)
    {
        var cache = GetCache(component);
        cache.RedoStack.Clear();
        cache.UndoStack.Clear();
    }
    #endregion

    #region Private Helper Methods
    private static void CreateNodeRedo(ITreeComponent component, INodeComponent node, ITreeComponent newParent)
    {
        node.Parent = newParent;
        component.Nodes.Add(node);
    }

    private static void CreateNodeUndo(ITreeComponent component, INodeComponent node, ITreeComponent? oldParent)
    {
        component.Nodes.Remove(node);
        node.Parent = oldParent;
    }

    private static void StandardSmartCleanupSenderConnections(this ITreeComponent component, ISlotComponent sender)
    {
        if (component == null) return;

        // Collect all connections that need to be removed
        var connectionsToRemove = new List<(ISlotComponent, ISlotComponent, ILinkComponent)>();

        // 1. Remove connections where the sender is the source (connections sent to targets)
        if (component.LinksMap.TryGetValue(sender, out var targetLinks))
        {
            foreach (var kvp in targetLinks)
            {
                connectionsToRemove.Add((sender, kvp.Key, kvp.Value));
            }
        }

        // 2. For OneBoth channels, also remove connections where the sender is the target (connections received from other slots)
        if (sender.Channel.HasFlag(SlotChannel.OneBoth))
        {
            // Find all connections targeting this slot
            foreach (var sourceDict in component.LinksMap)
            {
                if (sourceDict.Value.TryGetValue(sender, out var link))
                {
                    connectionsToRemove.Add((sourceDict.Key, sender, link));
                }
            }
        }

        // Decide whether to clean up based on the sender's channel type
        bool shouldCleanup = ShouldCleanupConnections(sender.Channel, isSender: true, existingConnections: connectionsToRemove.Count);

        if (shouldCleanup && connectionsToRemove.Count > 0)
        {
            component.StandardRemoveConnections(connectionsToRemove);
        }
    }

    private static void StandardSmartCleanupReceiverConnections(this ITreeComponent component, ISlotComponent receiver)
    {
        if (component == null) return;

        // Collect all connections that need to be removed
        var connectionsToRemove = new List<(ISlotComponent, ISlotComponent, ILinkComponent)>();

        // 1. Remove connections where the receiver is the target (connections received from other slots)
        foreach (var senderDict in component.LinksMap)
        {
            if (senderDict.Value.TryGetValue(receiver, out var link))
            {
                connectionsToRemove.Add((senderDict.Key, receiver, link));
            }
        }

        // 2. For OneBoth channels, also remove connections where the receiver is the source (connections sent to other slots)
        if (receiver.Channel.HasFlag(SlotChannel.OneBoth))
        {
            // Find all connections originating from this slot
            if (component.LinksMap.TryGetValue(receiver, out var targetLinks))
            {
                foreach (var kvp in targetLinks)
                {
                    connectionsToRemove.Add((receiver, kvp.Key, kvp.Value));
                }
            }
        }

        // Decide whether to clean up based on the receiver's channel type
        bool shouldCleanup = ShouldCleanupConnections(receiver.Channel, isSender: false, existingConnections: connectionsToRemove.Count);

        if (shouldCleanup && connectionsToRemove.Count > 0)
        {
            component.StandardRemoveConnections(connectionsToRemove);
        }
    }

    private static void StandardCleanupSameDirectionConnections(this ITreeComponent component,
        ISlotComponent newSender, ISlotComponent newReceiver)
    {
        if (component == null || newSender.Parent == null || newReceiver.Parent == null) return;

        var senderNode = newSender.Parent;
        var receiverNode = newReceiver.Parent;

        // Collect same-direction connections that need to be removed
        var sameDirectionConnections = new List<(ISlotComponent Sender, ISlotComponent Receiver, ILinkComponent Link)>();

        // Find all connections from senderNode to receiverNode
        foreach (var potentialSender in senderNode.Slots)
        {
            if (component.LinksMap.TryGetValue(potentialSender, out var targetLinks))
            {
                foreach (var potentialReceiver in receiverNode.Slots)
                {
                    if (targetLinks.TryGetValue(potentialReceiver, out var existingLink))
                    {
                        // Exclude the new connection currently being created
                        if (!(potentialSender == newSender && potentialReceiver == newReceiver))
                        {
                            sameDirectionConnections.Add((potentialSender, potentialReceiver, existingLink));
                        }
                    }
                }
            }
        }

        // Perform the cleanup (keeping the newest connection)
        if (sameDirectionConnections.Count > 0)
        {
            component.StandardRemoveConnections(sameDirectionConnections);
        }
    }

    private static void StandardCreateNewConnection(this ITreeComponent component,
        ISlotComponent sender, ISlotComponent receiver)
    {
        if (component is null || sender is null || receiver is null) return;

        // Check whether a connection already exists (should not exist after cleanup)
        bool connectionExists = component.LinksMap.TryGetValue(sender, out var existingLinks) &&
                               existingLinks.ContainsKey(receiver);

        if (connectionExists) return;

        // Create the new connection
        var newLink = component.GetHelper().CreateLink(sender, receiver);

        component.StandardSubmit(new ActionPair(
            () => WorkflowLinkEx.RestoreLinkToTree(component, newLink),
            () => WorkflowLinkEx.RemoveLinkFromTree(component, newLink)));
    }

    private static void StandardRemoveConnections(this ITreeComponent component,
        List<(ISlotComponent Sender, ISlotComponent Receiver, ILinkComponent Link)> connectionsToRemove)
    {
        if (component is null || connectionsToRemove.Count == 0)
            return;

        component.StandardSubmit(new ActionPair(
            () =>
            {
                foreach (var (_, _, link) in connectionsToRemove)
                    WorkflowLinkEx.RemoveLinkFromTree(component, link);
            },
            () =>
            {
                foreach (var (_, _, link) in connectionsToRemove)
                    WorkflowLinkEx.RestoreLinkToTree(component, link);
            }));
    }

    private static bool ShouldCleanupConnections(SlotChannel channel, bool isSender, int existingConnections)
    {
        if (channel == SlotChannel.None)
            return false;

        // Sender logic
        if (isSender)
        {
            if (channel.HasFlag(SlotChannel.OneTarget) && existingConnections > 0)
                return true;

            if (channel.HasFlag(SlotChannel.OneBoth) && existingConnections > 0)
                return true;

            return false;
        }
        // Receiver logic
        else
        {
            if (channel.HasFlag(SlotChannel.OneSource) && existingConnections > 0)
                return true;

            if (channel.HasFlag(SlotChannel.OneBoth) && existingConnections > 0)
                return true;

            return false;
        }
    }
    #endregion

    #region Degree & Topology Queries

    /// <summary>
    /// Returns the in-degree (number of incoming connections) for the node at the given index.
    /// </summary>
    public static int GetNodeInDegree(this ITreeComponent tree, int nodeIndex)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (nodeIndex < 0 || nodeIndex >= tree.Nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(nodeIndex));

        var node = tree.Nodes[nodeIndex];
        int degree = 0;
        foreach (var slot in node.Slots)
            degree += slot.Sources.Count;
        return degree;
    }

    /// <summary>
    /// Returns the out-degree (number of outgoing connections) for the node at the given index.
    /// </summary>
    public static int GetNodeOutDegree(this ITreeComponent tree, int nodeIndex)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (nodeIndex < 0 || nodeIndex >= tree.Nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(nodeIndex));

        var node = tree.Nodes[nodeIndex];
        int degree = 0;
        foreach (var slot in node.Slots)
            degree += slot.Targets.Count;
        return degree;
    }

    /// <summary>
    /// Finds all entry nodes (in-degree = 0) in the tree. These are natural starting
    /// points for forward traversal.
    /// </summary>
    public static IReadOnlyList<int> FindEntryNodeIndices(this ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var entries = new List<int>();
        for (int i = 0; i < tree.Nodes.Count; i++)
            if (GetNodeInDegree(tree, i) == 0)
                entries.Add(i);
        return entries;
    }

    /// <summary>
    /// Finds all exit nodes (out-degree = 0) in the tree. These are natural ending
    /// points for forward traversal, or starting points for reverse traversal.
    /// </summary>
    public static IReadOnlyList<int> FindExitNodeIndices(this ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var exits = new List<int>();
        for (int i = 0; i < tree.Nodes.Count; i++)
            if (GetNodeOutDegree(tree, i) == 0)
                exits.Add(i);
        return exits;
    }

    /// <summary>
    /// Finds all nodes whose in-degree equals the specified value.
    /// </summary>
    public static IReadOnlyList<int> FindNodesByInDegree(this ITreeComponent tree, int degree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var result = new List<int>();
        for (int i = 0; i < tree.Nodes.Count; i++)
            if (GetNodeInDegree(tree, i) == degree)
                result.Add(i);
        return result;
    }

    /// <summary>
    /// Finds all nodes whose out-degree equals the specified value.
    /// </summary>
    public static IReadOnlyList<int> FindNodesByOutDegree(this ITreeComponent tree, int degree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var result = new List<int>();
        for (int i = 0; i < tree.Nodes.Count; i++)
            if (GetNodeOutDegree(tree, i) == degree)
                result.Add(i);
        return result;
    }

    #endregion

    #region Cache Management
    private class TreeCache
    {
        public ConcurrentStack<IActionPair> RedoStack { get; } = new();
        public ConcurrentStack<IActionPair> UndoStack { get; } = new();
    }

    private static TreeCache GetCache(ITreeComponent component)
    {
        return _cache.GetValue(component, _ => new TreeCache());
    }
    #endregion
}
