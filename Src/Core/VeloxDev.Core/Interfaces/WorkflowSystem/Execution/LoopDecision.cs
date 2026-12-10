namespace VeloxDev.WorkflowSystem;

/// <summary>The decision a loop policy produces for one iteration boundary.</summary>
/// <param name="Kind">Continue, exit or fail.</param>
/// <param name="Reason">An optional explanation used in diagnostics.</param>
public readonly record struct LoopDecision(LoopDecisionKind Kind, string? Reason = null);
