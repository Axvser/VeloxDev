namespace VeloxDev.WorkflowSystem;


/// <summary>The stage of an in-progress connection drag.</summary>
public enum ConnectionPreviewState
{
    /// <summary>No drag is in progress.</summary>
    None = 0,

    /// <summary>The sender is fixed; the pointer is not over a candidate slot.</summary>
    Started = 1,

    /// <summary>The pointer is over a slot that could receive this connection.</summary>
    ValidTarget = 2,

    /// <summary>The pointer is over a slot, but the connection would be refused.</summary>
    InvalidTarget = 3,
}
