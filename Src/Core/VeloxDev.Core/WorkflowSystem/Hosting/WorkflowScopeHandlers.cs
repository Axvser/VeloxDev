using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The handler sets resolved from one workflow service scope. The tree's container helper owns the graph set and
/// resolves run/compile sets on demand.
/// </summary>
public sealed class WorkflowScopeHandlers
{
    /// <summary>The graph scope's lifecycle handlers.</summary>
    public IReadOnlyList<IWorkflowScopeLifecycleHandler> Lifecycle { get; }

    /// <summary>The graph scope's tree method handlers.</summary>
    public IReadOnlyList<ITreeScopeHandler> Tree { get; }

    /// <summary>The graph scope's tree event handlers.</summary>
    public IReadOnlyList<ITreeScopeEvents> TreeEvents { get; }

    /// <summary>The scope's node method handlers.</summary>
    public IReadOnlyList<INodeScopeHandler> Node { get; }

    /// <summary>The scope's node event handlers.</summary>
    public IReadOnlyList<INodeScopeEvents> NodeEvents { get; }

    /// <summary>The scope's slot method handlers.</summary>
    public IReadOnlyList<ISlotScopeHandler> Slot { get; }

    /// <summary>The scope's slot event handlers.</summary>
    public IReadOnlyList<ISlotScopeEvents> SlotEvents { get; }

    /// <summary>The scope's link method handlers.</summary>
    public IReadOnlyList<ILinkScopeHandler> Link { get; }

    /// <summary>The scope's link event handlers.</summary>
    public IReadOnlyList<ILinkScopeEvents> LinkEvents { get; }

    /// <summary>The scope's routed input handlers.</summary>
    public IReadOnlyList<IInputScopeHandler> Input { get; }

    /// <summary>True when at least one run/compile-specific handler is present for a hot family.</summary>
    public bool HasExecutionHandlers => Node.Count > 0;

    /// <summary>An empty set.</summary>
    public static WorkflowScopeHandlers Empty { get; } = new(
        Array.Empty<IWorkflowScopeLifecycleHandler>(),
        Array.Empty<ITreeScopeHandler>(),
        Array.Empty<ITreeScopeEvents>(),
        Array.Empty<INodeScopeHandler>(),
        Array.Empty<INodeScopeEvents>(),
        Array.Empty<ISlotScopeHandler>(),
        Array.Empty<ISlotScopeEvents>(),
        Array.Empty<ILinkScopeHandler>(),
        Array.Empty<ILinkScopeEvents>(),
        Array.Empty<IInputScopeHandler>());

    internal WorkflowScopeHandlers(
        IReadOnlyList<IWorkflowScopeLifecycleHandler> lifecycle,
        IReadOnlyList<ITreeScopeHandler> tree,
        IReadOnlyList<ITreeScopeEvents> treeEvents,
        IReadOnlyList<INodeScopeHandler> node,
        IReadOnlyList<INodeScopeEvents> nodeEvents,
        IReadOnlyList<ISlotScopeHandler> slot,
        IReadOnlyList<ISlotScopeEvents> slotEvents,
        IReadOnlyList<ILinkScopeHandler> link,
        IReadOnlyList<ILinkScopeEvents> linkEvents,
        IReadOnlyList<IInputScopeHandler> input)
    {
        Lifecycle = lifecycle;
        Tree = tree;
        TreeEvents = treeEvents;
        Node = node;
        NodeEvents = nodeEvents;
        Slot = slot;
        SlotEvents = slotEvents;
        Link = link;
        LinkEvents = linkEvents;
        Input = input;
    }

    internal static WorkflowScopeHandlers Resolve(IWorkflowServiceProvider? provider)
    {
        if (provider is null) return Empty;

        return new WorkflowScopeHandlers(
            ResolveList<IWorkflowScopeLifecycleHandler>(provider),
            ResolveList<ITreeScopeHandler>(provider),
            ResolveList<ITreeScopeEvents>(provider),
            ResolveList<INodeScopeHandler>(provider),
            ResolveList<INodeScopeEvents>(provider),
            ResolveList<ISlotScopeHandler>(provider),
            ResolveList<ISlotScopeEvents>(provider),
            ResolveList<ILinkScopeHandler>(provider),
            ResolveList<ILinkScopeEvents>(provider),
            ResolveList<IInputScopeHandler>(provider));
    }

    private static IReadOnlyList<T> ResolveList<T>(IWorkflowServiceProvider provider) where T : class
    {
        try
        {
            if (!provider.TryGet<IEnumerable<T>>(out var values) || values is null)
                return Array.Empty<T>();

            if (values is IReadOnlyList<T> list) return list;

            var copy = new List<T>();
            foreach (var value in values) copy.Add(value);
            return copy.Count == 0 ? Array.Empty<T>() : copy;
        }
        catch (InvalidOperationException)
        {
            // scope 门禁拒绝时按未注册处理，容器 Helper 退回标准路径。
            return Array.Empty<T>();
        }
    }
}

/// <summary>The tree helper's scope facade: graph provider plus the handlers resolved from it.</summary>
public interface IWorkflowScopeHost : IGraphServiceHost
{
    /// <summary>The handler sets resolved from the graph scope.</summary>
    WorkflowScopeHandlers Handlers { get; }

    /// <summary>Resolves handler sets from a run/compile provider, cached by provider identity.</summary>
    WorkflowScopeHandlers Resolve(IWorkflowServiceProvider provider);

    /// <summary>Raised after the effective graph scope changed.</summary>
    event EventHandler? Changed;
}

internal static class WorkflowScopeChains
{
    internal static NodeReceiveNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeReceiveNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, context, ct) => handler.ReceiveAsync(node, context, inner, ct);
        }
        return next;
    }

    internal static NodeAccessNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeAccessNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, context, ct) => handler.AccessAsync(node, context, inner, ct);
        }
        return next;
    }

    internal static NodeAsyncNext ComposeBroadcast(
        IReadOnlyList<INodeScopeHandler> handlers, NodeAsyncNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, parameter, ct) => handler.BroadcastAsync(node, parameter, inner, ct);
        }
        return next;
    }

    internal static NodeAsyncNext ComposeReverseBroadcast(
        IReadOnlyList<INodeScopeHandler> handlers, NodeAsyncNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, parameter, ct) => handler.ReverseBroadcastAsync(node, parameter, inner, ct);
        }
        return next;
    }

    internal static NodeSlotNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeSlotNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, slot) => handler.CreateSlot(node, slot, inner);
        }
        return next;
    }

    internal static NodeOffsetNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeOffsetNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, offset) => handler.Move(node, offset, inner);
        }
        return next;
    }

    internal static NodeMoveByNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeMoveByNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, horizontal, vertical) => handler.MoveBy(node, horizontal, vertical, inner);
        }
        return next;
    }

    internal static NodeAnchorNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeAnchorNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, anchor) => handler.SetAnchor(node, anchor, inner);
        }
        return next;
    }

    internal static NodeSizeNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeSizeNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (node, size) => handler.SetSize(node, size, inner);
        }
        return next;
    }

    internal static NodeActionNext Compose(
        IReadOnlyList<INodeScopeHandler> handlers, NodeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = node => handler.Delete(node, inner);
        }
        return next;
    }

    internal static TreeCreateLinkNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeCreateLinkNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, sender, receiver) => handler.CreateLink(tree, sender, receiver, inner);
        }
        return next;
    }

    internal static TreeNodeNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeNodeNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, node) => handler.CreateNode(tree, node, inner);
        }
        return next;
    }

    internal static TreeAnchorNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeAnchorNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, anchor) => handler.SetPointer(tree, anchor, inner);
        }
        return next;
    }

    internal static TreePointerPositionNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreePointerPositionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, horizontal, vertical) => handler.SetPointerPosition(tree, horizontal, vertical, inner);
        }
        return next;
    }

    internal static TreeViewportNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeViewportNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, viewport) => handler.Virtualize(tree, viewport, inner);
        }
        return next;
    }

    internal static TreeValidateNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeValidateNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, sender, receiver) => handler.ValidateConnection(tree, sender, receiver, inner);
        }
        return next;
    }

    internal static TreeSlotNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeSlotNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, slot) => handler.SendConnection(tree, slot, inner);
        }
        return next;
    }

    internal static TreeSlotNext ComposeReceiveConnection(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeSlotNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, slot) => handler.ReceiveConnection(tree, slot, inner);
        }
        return next;
    }

    internal static TreeActionNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = tree => handler.ResetVirtualLink(tree, inner);
        }
        return next;
    }

    internal static TreeActionPairNext Compose(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionPairNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (tree, actionPair) => handler.Submit(tree, actionPair, inner);
        }
        return next;
    }

    internal static TreeActionNext ComposeRedo(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = tree => handler.Redo(tree, inner);
        }
        return next;
    }

    internal static TreeActionNext ComposeUndo(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = tree => handler.Undo(tree, inner);
        }
        return next;
    }

    internal static TreeActionNext ComposeClearHistory(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = tree => handler.ClearHistory(tree, inner);
        }
        return next;
    }

    internal static TreeActionNext ComposeMarkDirty(
        IReadOnlyList<ITreeScopeHandler> handlers, TreeActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = tree => handler.MarkDirty(tree, inner);
        }
        return next;
    }

    internal static SlotChannelNext Compose(
        IReadOnlyList<ISlotScopeHandler> handlers, SlotChannelNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (slot, channel) => handler.SetChannel(slot, channel, inner);
        }
        return next;
    }

    internal static SlotActionNext ComposeUpdateState(
        IReadOnlyList<ISlotScopeHandler> handlers, SlotActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = slot => handler.UpdateState(slot, inner);
        }
        return next;
    }

    internal static SlotActionNext ComposeSendConnection(
        IReadOnlyList<ISlotScopeHandler> handlers, SlotActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = slot => handler.SendConnection(slot, inner);
        }
        return next;
    }

    internal static SlotActionNext ComposeReceiveConnection(
        IReadOnlyList<ISlotScopeHandler> handlers, SlotActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = slot => handler.ReceiveConnection(slot, inner);
        }
        return next;
    }

    internal static SlotActionNext ComposeDelete(
        IReadOnlyList<ISlotScopeHandler> handlers, SlotActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = slot => handler.Delete(slot, inner);
        }
        return next;
    }

    internal static LinkCurveNext Compose(
        IReadOnlyList<ILinkScopeHandler> handlers, LinkCurveNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (link, curve, visual) => handler.SetCurve(link, curve, visual, inner);
        }
        return next;
    }

    internal static LinkHitNext Compose(
        IReadOnlyList<ILinkScopeHandler> handlers, LinkHitNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = (link, x, y, radius) => handler.Contains(link, x, y, radius, inner);
        }
        return next;
    }

    internal static LinkActionNext ComposeDelete(
        IReadOnlyList<ILinkScopeHandler> handlers, LinkActionNext terminal)
    {
        var next = terminal;
        for (var i = handlers.Count - 1; i >= 0; i--)
        {
            var handler = handlers[i];
            var inner = next;
            next = link => handler.Delete(link, inner);
        }
        return next;
    }
}
