using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>The state a loop policy reads when it decides whether a loop region continues.</summary>
/// <param name="Region">The loop region being evaluated.</param>
/// <param name="Token">The current token of the region.</param>
/// <param name="Iteration">The iteration that just completed, starting at <c>0</c>.</param>
/// <param name="BackEdgeActive">Whether the region's back edge produced another token.</param>
public readonly record struct LoopContext(
    LoopRegion Region,
    WorkflowToken Token,
    int Iteration,
    bool BackEdgeActive);
