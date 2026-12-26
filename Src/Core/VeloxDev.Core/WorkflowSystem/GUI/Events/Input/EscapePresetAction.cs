namespace VeloxDev.WorkflowSystem;

/// <summary>What the Escape default preset did on one key press.</summary>
public enum EscapePresetAction
{
    /// <summary>Nothing was active and the selection was already empty.</summary>
    None = 0,

    /// <summary>The current transient step was cancelled; selection remains.</summary>
    CancelledStep = 1,

    /// <summary>No transient step was active, so the group selection was cleared.</summary>
    ClearedSelection = 2,
}
