using System;
using System.Collections.Generic;
using System.Text;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

// Agent 注意力直接使用树唯一的组选通道（WorkflowSelection）；这里只保留 Agent 的 id/类型名渲染。
internal static class WorkflowAgentSelection
{
    internal const int MaxRenderedNodes = 64;

    internal static long RevisionFor(ITreeComponent tree)
        => WorkflowSelection.For(tree).Revision;

    internal static IReadOnlyList<INodeComponent> Get(ITreeComponent tree)
        => WorkflowSelection.For(tree).Nodes;

    internal static int Add(ITreeComponent tree, IReadOnlyList<INodeComponent> nodes)
    {
        var valid = new List<INodeComponent>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node is null) continue;
            if (node is not IRuntimeIdentifiable) continue;
            valid.Add(node);
        }
        return valid.Count == 0 ? 0 : WorkflowSelection.For(tree).Add(valid);
    }

    internal static int Clear(ITreeComponent tree)
        => WorkflowSelection.For(tree).Clear();

    internal static int Remove(IReadOnlyCollection<INodeComponent> nodes)
        => WorkflowSelection.RemoveFromAny(nodes);

    internal static string Render(ITreeComponent tree)
    {
        var nodes = WorkflowSelection.For(tree).Nodes;
        if (nodes.Count == 0) return string.Empty;

        var entries = new List<(string Id, string TypeName)>(nodes.Count);
        foreach (var node in nodes)
        {
            if (node is not IRuntimeIdentifiable identifiable) continue;
            var typeName = AgentTypeNames.SimpleOf(node);
            if (typeName.Length == 0) typeName = node.GetType().Name;
            entries.Add((identifiable.RuntimeId, typeName));
        }

        if (entries.Count == 0) return string.Empty;

        var total = entries.Count;
        var shown = Math.Min(total, MaxRenderedNodes);
        var sb = new StringBuilder(96 + shown * 48);
        sb.AppendLine("## Current Node Selection");
        sb.AppendLine();
        sb.AppendLine($"The user has selected **{total}** {(total == 1 ? "node" : "nodes")} on the canvas. Treat this selection as the working set for this turn: prefer operations on these nodes, and do not modify other nodes unless the user explicitly asks. The list below carries identity only — use `GetNodeDetailById` / `ListNodes` for the current index, geometry, slots and properties.");
        sb.AppendLine();

        for (var i = 0; i < shown; i++)
        {
            sb.Append("- `").Append(entries[i].Id).Append("` · ").AppendLine(entries[i].TypeName);
        }

        if (total > shown)
        {
            sb.AppendLine();
            sb.AppendLine($"> Only the first {MaxRenderedNodes} selected nodes are listed; {total - shown} more are in the selection.");
        }

        sb.AppendLine();
        return sb.ToString();
    }
}
