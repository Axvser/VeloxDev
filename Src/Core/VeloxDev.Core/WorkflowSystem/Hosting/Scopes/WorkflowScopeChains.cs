using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;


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
