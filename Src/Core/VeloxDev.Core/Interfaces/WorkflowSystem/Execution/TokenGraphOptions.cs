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
    public int MaxOutstandingTokens { get; set; } = 100_000;

    /// <summary>When <see langword="true"/>, exceeding the bound fails the run; otherwise new tokens are dropped.</summary>
    public bool StrictLimit { get; set; } = true;

    /// <summary>
    /// The maximum number of times one node may be driven in a run; a non-positive value means the loop region's
    /// own cap applies. Exhausting it ends the run with <c>GraphIterationLimitExceeded</c>.
    /// </summary>
    public int MaxIterationsPerNode { get; set; }

    /// <summary>
    /// The maximum number of node drives in a run; a non-positive value means unbounded. Exhausting it ends the run
    /// with <c>GraphIterationLimitExceeded</c>.
    /// </summary>
    public int MaxTotalSteps { get; set; }

    /// <summary>
    /// The maximum number of arrivals one edge buffer may hold; a non-positive value means unbounded. Exceeding it
    /// is reported as <c>TokenOverflow</c>.
    /// </summary>
    public int MaxTokensPerEdge { get; set; } = 1024;
}
