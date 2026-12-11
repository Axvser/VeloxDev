namespace VeloxDev.WorkflowSystem;

/// <summary>Why a node's effect is being undone.</summary>
public enum CompensationScope
{
    /// <summary>A redirect reset the subtree the node belongs to; includes a region restart and cluster reset today.</summary>
    RedirectReset = 0,

    /// <summary>A region restarted without a redirect; the same routine runs.</summary>
    RegionRestart = 1,

    /// <summary>The run ended with a failure.</summary>
    RunFailure = 2,

    /// <summary>The host cancelled the run or it timed out; compensation uses a fresh token.</summary>
    RunCancelled = 3,
}
