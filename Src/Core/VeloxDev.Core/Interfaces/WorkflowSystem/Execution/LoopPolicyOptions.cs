namespace VeloxDev.WorkflowSystem;

/// <summary>The knobs a loop region uses to bound and terminate its iterations.</summary>
/// <param name="MaxIterations">
/// The iteration cap; <c>0</c> (the default) means the region uses the graph default from
/// <see cref="VeloxDev.WorkflowSystem.WorkflowCompileOptions.MaxLoopIterations"/>. A negative value is treated the
/// same way.
/// </param>
/// <param name="Kind">The termination behavior.</param>
/// <param name="StrictIterationLimit">
/// When <see langword="true"/>, reaching <paramref name="MaxIterations"/> fails the run; when <see langword="false"/>,
/// the loop exits normally.
/// </param>
public sealed record LoopPolicyOptions(
    int MaxIterations = 0,
    LoopPolicyKind Kind = LoopPolicyKind.While,
    bool StrictIterationLimit = true);
