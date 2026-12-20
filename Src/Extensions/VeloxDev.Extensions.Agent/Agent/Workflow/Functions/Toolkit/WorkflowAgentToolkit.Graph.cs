using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.Serialization;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.AI.Workflow.Functions;

public sealed partial class WorkflowAgentToolkit : IDisposable
{
    // ────────────────────────── Graph Traversal Functions ──────────────────────────

    [Description("Searches downstream (forward) nodes from a starting node via BFS. Returns compact list of reachable nodes. Optionally filter by type name substring and limit depth.")]
    private string SearchForward(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchForwardNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Searches upstream (reverse) nodes from a starting node via BFS. Returns compact list of reachable nodes.")]
    private string SearchReverse(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchReverseNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Searches both upstream and downstream nodes from a starting node via BFS. Returns compact list of all reachable nodes in both directions.")]
    private string SearchAllRelative(
        [Description("Starting node index.")] int nodeIndex,
        [Description("Optional type name substring filter (case-insensitive). null for all.")] string? typeName = null,
        [Description("Max BFS depth. 0 = unlimited.")] int maxDepth = 0)
    {
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        Func<INodeComponent, bool>? predicate = null;
        if (!string.IsNullOrEmpty(typeName))
            predicate = n => n.GetType().Name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0;
        var found = node.SearchAllRelativeNodes(predicate, maxDepth);
        return BuildNodeListResult(found);
    }

    [Description("Checks if two nodes are connected (directly or transitively). Direction: 'forward' (source→target), 'reverse' (target→source), 'any' (either direction).")]
    private string IsConnected(
        [Description("Source node index.")] int sourceNodeIndex,
        [Description("Target node index.")] int targetNodeIndex,
        [Description("Direction: 'forward', 'reverse', or 'any'.")] string direction = "forward")
    {
        if (!TryGetNode(sourceNodeIndex, out var srcNode, out var error)) return error;
        if (!TryGetNode(targetNodeIndex, out var tgtNode, out error)) return error;
        var normalized = (direction ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized is not ("forward" or "reverse" or "any"))
            return Error("direction must be 'forward', 'reverse' or 'any'.");

        bool connected = false;
        if (normalized != "reverse")
            connected = srcNode!.SearchForwardNodes(n => ReferenceEquals(n, tgtNode)).Any();
        if (!connected && normalized != "forward")
            connected = srcNode!.SearchReverseNodes(n => ReferenceEquals(n, tgtNode)).Any();

        return new VeloxJsonObject { ["status"] = "ok", ["connected"] = connected, ["direction"] = normalized }.ToJson();
    }

    [Description("Finds the shortest forward path between two nodes. Returns ordered list of node IDs/indices from source to target, or empty if no path exists.")]
    private string FindPath(
        [Description("Source node index.")] int sourceNodeIndex,
        [Description("Target node index.")] int targetNodeIndex)
    {
        if (!TryGetNode(sourceNodeIndex, out var srcNode, out var error)) return error;
        if (!TryGetNode(targetNodeIndex, out var tgtNode, out error)) return error;

        // BFS to find shortest path
        var visited = new Dictionary<INodeComponent, INodeComponent?>();
        var queue = new Queue<INodeComponent>();
        visited[srcNode!] = null;
        queue.Enqueue(srcNode!);
        bool found = false;

        while (queue.Count > 0 && !found)
        {
            var current = queue.Dequeue();
            foreach (var slot in current.Slots)
            {
                foreach (var target in slot.Targets)
                {
                    if (target.Parent != null && !visited.ContainsKey(target.Parent))
                    {
                        visited[target.Parent] = current;
                        if (ReferenceEquals(target.Parent, tgtNode))
                        {
                            found = true;
                            break;
                        }
                        queue.Enqueue(target.Parent);
                    }
                }
                if (found) break;
            }
        }

        if (!found)
            return new VeloxJsonObject { ["status"] = "ok", ["found"] = false, ["path"] = new VeloxJsonArray() }.ToJson();

        // Reconstruct path
        var path = new List<VeloxJsonValue>();
        var step = tgtNode!;
        while (step != null)
        {
            path.Add(new VeloxJsonObject { ["i"] = IndexOfNode(step), ["id"] = GetComponentId(step), ["t"] = step.GetType().Name });
            visited.TryGetValue(step, out step!);
        }
        path.Reverse();
        return new VeloxJsonObject { ["status"] = "ok", ["found"] = true, ["length"] = path.Count, ["path"] = VeloxJsonValue.From(path) }.ToJson();
    }

    private string BuildNodeListResult(IEnumerable<INodeComponent> nodes)
    {
        var arr = new VeloxJsonArray();
        foreach (var n in nodes)
        {
            arr.Add(new VeloxJsonObject
            {
                ["i"] = IndexOfNode(n),
                ["id"] = GetComponentId(n),
                ["t"] = n.GetType().Name,
            });
        }
        return arr.ToJson();
    }

    // ────────────────────────── Reverse Broadcast ──────────────────────────

    [Description("Executes ReverseBroadcastCommand on a node to trigger ReceiveCommand on upstream (source) nodes, and waits until the reverse-broadcast command completes (upstream dispatch itself is fire-and-forget). Disabled by default: requires WithAllowNodeExecution(true).")]
    private async Task<string> ReverseBroadcastNode(
        [Description("Node index.")] int nodeIndex,
        [Description("Optional parameter.")] string? parameter = null,
        [Description("Optional timeout in milliseconds.")] int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        if (!_scope.AllowNodeExecution)
            return Error("ReverseBroadcastNode is disabled by host policy. The host must enable node execution via WithAllowNodeExecution(true).");
        if (!TryGetNode(nodeIndex, out var node, out var error)) return error;
        try
        {
            await WaitForCommandAsync(node.ReverseBroadcastCommand, parameter, cancellationToken, timeoutMs);
            return Ok($"Reverse broadcast on node {nodeIndex} completed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Error($"Reverse broadcast on node {nodeIndex} failed: {ex.Message}");
        }
    }
}
