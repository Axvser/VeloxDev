namespace VeloxDev.WorkflowSystem;

/// <summary>What a loop policy decides for the next iteration.</summary>
public enum LoopDecisionKind
{
    /// <summary>Run the loop body again.</summary>
    Continue = 0,

    /// <summary>Leave the loop normally.</summary>
    Exit = 1,

    /// <summary>Fail the run because the loop cannot continue safely.</summary>
    Fail = 2,
}
