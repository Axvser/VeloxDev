using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The state a join policy reads when it decides whether a node can be driven.</summary>
/// <param name="Node">The join node's plan, including its inference-time policy.</param>
/// <param name="Token">The token currently flowing into the node.</param>
/// <param name="Incoming">The node's incoming edges, in plan order.</param>
/// <param name="ArrivedMask">The bitset of incoming edges that have arrived.</param>
/// <param name="DeadMask">The bitset of incoming edges that can no longer arrive in this pass.</param>
/// <param name="EdgeValues">Values already received, keyed by <see cref="PlanEdge.Id"/>.</param>
public readonly record struct JoinContext(
    NodePlan Node,
    WorkflowToken Token,
    IReadOnlyList<PlanEdge> Incoming,
    ulong[] ArrivedMask,
    ulong[] DeadMask,
    IReadOnlyDictionary<int, object?> EdgeValues);
