using System.Collections.Generic;
using System.Linq;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// Reverse (sink-driven) compilation — reached from CompileRole.Terminal: compile the minimal producer subgraph
// needed to compute a target node's output — no controller / start node required.
//
// The plan compiler builds the topology restricted to the target's ancestor cone: all nodes that can reach the
// target through valid output edges, entered from the cone's own frontier (nodes with no in-cone input). Routers on
// the cone keep their real branch semantics, so a router that actually decides on a sibling branch at runtime
// simply does not reach the target — the flow ends there, exactly like forward semantics. The target is never
// fabricated; reachability is reported by the caller (see RuntimeContext.Target / TargetReached).

/// <summary>Reverse (sink-driven) compilation: the partial that computes the producer cone a target node needs.</summary>
public sealed partial class CompilerViewModel
{
    private sealed class ConeInfo(
        ISet<INodeComponent> nodes,
        IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> inConePredecessors)
    {
        public ISet<INodeComponent> Nodes { get; } = nodes;
        public IReadOnlyDictionary<INodeComponent, IReadOnlyList<INodeComponent>> InConePredecessors { get; } = inConePredecessors;
    }

    /// <summary>
    /// Reverse BFS from the target over slot.Sources edges, keeping only edges whose owner's CompileValidateEdge gate
    /// accepts them (same "unconnected when rejected" rule the forward compiler applies). Returns the ancestor cone
    /// plus, per node, its in-cone predecessors (distinct source nodes).
    /// </summary>
    private async Task<ConeInfo> BuildAncestorConeAsync(INodeComponent target, CancellationToken ct)
    {
        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var cone = new HashSet<INodeComponent>(comparer);
        var predecessors = new Dictionary<INodeComponent, IReadOnlyList<INodeComponent>>(comparer);
        var predSets = new Dictionary<INodeComponent, List<INodeComponent>>(comparer);
        var queue = new Queue<INodeComponent>();
        cone.Add(target);
        queue.Enqueue(target);

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var node = queue.Dequeue();
            foreach (var slot in node.Slots.Where(s => s is not null))
            {
                foreach (var source in slot!.Sources ?? [])
                {
                    ct.ThrowIfCancellationRequested();
                    if (source.Parent is not INodeComponent sender) continue;

                    if (sender.GetHelper() is null) continue;   // mirrors the forward walk: no helper ⇒ treated as unconnected
                    var accessCtx = new CompileContext { Sender = source, Receiver = slot, Services = compileServices };
                    compileContextConfigurator?.Invoke(accessCtx);
                    if (!await ValidateEdgeAsync(sender, source, slot, accessCtx, ct).ConfigureAwait(false))
                        continue;                   // rejected edge ⇒ not an ancestor dependency

                    if (!predSets.TryGetValue(node, out var list))
                        predSets[node] = list = [];
                    if (!list.Any(p => ReferenceEquals(p, sender)))
                        list.Add(sender);

                    if (cone.Add(sender))
                        queue.Enqueue(sender);
                }
            }
        }

        foreach (var entry in predSets)
            predecessors[entry.Key] = entry.Value;
        return new ConeInfo(cone, predecessors);
    }
}
