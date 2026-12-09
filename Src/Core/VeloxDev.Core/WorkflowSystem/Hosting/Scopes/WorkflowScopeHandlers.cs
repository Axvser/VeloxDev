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
