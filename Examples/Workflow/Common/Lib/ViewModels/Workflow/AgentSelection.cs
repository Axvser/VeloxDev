using System;
using System.Runtime.CompilerServices;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace Demo.Workflow;

/// <summary>
/// Bridges the Agent's node selection to the demo's node views.
/// </summary>
/// <remarks>
/// Ctrl+click on a node toggles it into the Agent's working set. The extension keeps the selection; this
/// helper only decides what the demo shows. A change is broadcast through <see cref="Changed"/> so a card can
/// repaint itself — the node model is not modified and raises no property notification.
/// </remarks>
public static class AgentSelection
{
    private static readonly ConditionalWeakTable<ITreeComponent, object> ChannelHooks = new();

    /// <summary>Raised after a node enters or leaves the Agent's working set.</summary>
    public static event Action<INodeComponent>? Changed;

    /// <summary>Whether <paramref name="node"/> is in its tree's Agent selection.</summary>
    public static bool IsSelected(INodeComponent? node)
    {
        if (node?.Parent is not { } tree) return false;
        HookChannel(tree);

        foreach (var selected in tree.GetAgentSelection())
            if (ReferenceEquals(selected, node)) return true;

        return false;
    }

    /// <summary>Toggles <paramref name="node"/> and notifies the cards when the set actually changed.</summary>
    public static bool Toggle(INodeComponent? node)
    {
        if (node?.Parent is not { } tree) return false;
        HookChannel(tree);

        return IsSelected(node)
            ? node.DeselectForAgent()
            : node.SelectForAgent();
    }

    /// <summary>Clears the tree's selection and notifies every card that was on it.</summary>
    public static int Clear(ITreeComponent? tree)
    {
        if (tree is null) return 0;
        HookChannel(tree);

        return tree.ClearAgentSelection();
    }

    // Agent selection 与 GUI 组选共用 WorkflowSelection；GUI 替换/清空通道时也要通知卡片重绘。
    private static void HookChannel(ITreeComponent tree)
    {
        if (ChannelHooks.TryGetValue(tree, out _)) return;

        var channel = WorkflowSelection.For(tree);
        channel.MemberRemoved += (_, node) => Changed?.Invoke(node);
        channel.Changed += (_, _) =>
        {
            foreach (var node in channel.Nodes)
                Changed?.Invoke(node);
        };
        ChannelHooks.GetValue(tree, static _ => new object());
    }
}
