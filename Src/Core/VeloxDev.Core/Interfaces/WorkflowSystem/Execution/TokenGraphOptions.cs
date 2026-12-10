namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The bounds a token-based execution applies to its token queues.
/// </summary>
/// <remarks>
/// These bounds protect a cyclic run from an accidentally unbounded feedback edge. They are independent of
/// <see cref="LoopPolicyOptions.MaxIterations"/>, which bounds one loop region.
/// </remarks>
public sealed record TokenGraphOptions
{
    /// <summary>The maximum number of outstanding tokens; a non-positive value means unbounded.</summary>
    public int MaxOutstandingTokens { get; init; } = 100_000;

    /// <summary>When <see langword="true"/>, exceeding the bound fails the run; otherwise new tokens are dropped.</summary>
    public bool StrictLimit { get; init; } = true;
}
