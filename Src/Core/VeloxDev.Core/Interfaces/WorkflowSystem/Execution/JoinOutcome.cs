namespace VeloxDev.WorkflowSystem;

/// <summary>The decision a join evaluation can produce.</summary>
public enum JoinOutcome
{
    /// <summary>At least one required edge has not arrived; wait.</summary>
    Wait = 0,

    /// <summary>The join is satisfied and the node should be driven.</summary>
    Ready = 1,

    /// <summary>The join can never be satisfied for this token; skip the node.</summary>
    Skip = 2,

    /// <summary>The join is stuck; report a deadlock.</summary>
    Deadlock = 3,
}
