namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>One link descriptor; only present in <see cref="SnapshotScope.Full"/> scope.</summary>
public sealed class SnapshotLink
{
    /// <summary>The snapshot-local id every other descriptor refers to.</summary>
    public int Id { get; set; }

    /// <summary>The archive wire name of the link type.</summary>
    public string TypeKey { get; set; } = "";

    /// <summary>The archive wire name of the installed helper type, or <see langword="null"/> when it has none.</summary>
    public string? HelperTypeKey { get; set; }

    /// <summary>The sender slot's descriptor id.</summary>
    public int SenderSlotId { get; set; }

    /// <summary>The receiver slot's descriptor id.</summary>
    public int ReceiverSlotId { get; set; }

    /// <summary>Whether the link is visible.</summary>
    public bool IsVisible { get; set; }

    /// <summary>The link's own state as an archive fragment with every outward reference excluded.</summary>
    public string StateJson { get; set; } = "";
}
