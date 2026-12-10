namespace VeloxDev.WorkflowSystem;

/// <summary>The knobs a loop region uses to bound and terminate its iterations.</summary>
/// <param name="MaxIterations">The iteration cap; a non-positive value means the region uses the graph default.</param>
/// <param name="Kind">The termination behavior.</param>
/// <param name="StrictIterationLimit">
/// When <see langword="true"/>, reaching <paramref name="MaxIterations"/> fails the run; when <see langword="false"/>,
/// the loop exits normally.
/// </param>
public sealed record LoopPolicyOptions(
    int MaxIterations = 1000,
    LoopPolicyKind Kind = LoopPolicyKind.While,
    bool StrictIterationLimit = true);
