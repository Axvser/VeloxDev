namespace VeloxDev.WorkflowSystem;


/// <summary>Which links a scoped layout follows from <see cref="WorkflowLayoutOptions.StartNode"/>.</summary>
public enum WorkflowLayoutTraversal
{
    /// <summary>Follow sender-to-receiver links only (the usual workflow direction).</summary>
    Downstream,

    /// <summary>Follow receiver-to-sender links only.</summary>
    Upstream,

    /// <summary>Follow links in both directions.</summary>
    Both,
}
