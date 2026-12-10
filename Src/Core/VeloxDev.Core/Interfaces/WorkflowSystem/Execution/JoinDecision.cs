using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>The result of evaluating a join.</summary>
/// <param name="Outcome">Whether to wait, drive, skip or report a deadlock.</param>
/// <param name="ReadyEdgeIds">The edge ids whose values feed the node, when <paramref name="Outcome"/> is ready.</param>
/// <param name="Reason">An optional human-readable explanation, used in diagnostics.</param>
public readonly record struct JoinDecision(
    JoinOutcome Outcome,
    IReadOnlyList<int>? ReadyEdgeIds = null,
    string? Reason = null);
