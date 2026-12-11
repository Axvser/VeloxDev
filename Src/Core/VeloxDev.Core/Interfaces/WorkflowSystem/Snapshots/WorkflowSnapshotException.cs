namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>The reason a snapshot could not be captured or restored.</summary>
public enum WorkflowSnapshotError
{
    /// <summary>The document's schema version is newer than this build reads.</summary>
    InvalidVersion = 0,

    /// <summary>The document is self-inconsistent (missing plan, tree or reference).</summary>
    InvalidData = 1,

    /// <summary>A component's type key names nothing registered in this build.</summary>
    UnknownComponentType = 2,

    /// <summary>A helper's type key names nothing registered in this build.</summary>
    UnknownHelperType = 3,

    /// <summary>The component's type has no archive writer and cannot be captured.</summary>
    ComponentNotArchivable = 4,

    /// <summary>The type key is outside the caller's allow-list.</summary>
    TypeNotAllowed = 5,

    /// <summary>An edge names a node or slot that does not exist, or a slot owned by another node.</summary>
    EdgeEndpointInvalid = 6,

    /// <summary>A loop region names a node or edge that does not exist.</summary>
    LoopReferenceInvalid = 7,

    /// <summary>A slot's channel value is not a defined member.</summary>
    InvalidSlotChannel = 8,

    /// <summary>An engine-scope restore was asked for without a plan.</summary>
    PlanMissing = 9,

    /// <summary>The restored checkpoint does not fit the restored graph.</summary>
    CheckpointShapeMismatch = 10,
}

/// <summary>A capture or restore failure that carries a stable error code.</summary>
public sealed class WorkflowSnapshotException : System.InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="error">The stable error code.</param>
    /// <param name="message">The human-readable reason.</param>
    /// <param name="descriptorId">The descriptor the failure concerns, when one is known.</param>
    /// <param name="typeKey">The type key the failure concerns, when one is known.</param>
    /// <param name="innerException">The underlying failure, when any.</param>
    public WorkflowSnapshotException(
        WorkflowSnapshotError error,
        string message,
        int? descriptorId = null,
        string? typeKey = null,
        System.Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
        DescriptorId = descriptorId;
        TypeKey = typeKey;
    }

    /// <summary>The stable error code.</summary>
    public WorkflowSnapshotError Error { get; }

    /// <summary>The descriptor the failure concerns, when one is known.</summary>
    public int? DescriptorId { get; }

    /// <summary>The type key the failure concerns, when one is known.</summary>
    public string? TypeKey { get; }
}
