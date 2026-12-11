namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>How much of a diagram a <see cref="WorkflowSnapshot"/> carries.</summary>
/// <remarks>
/// <see cref="Engine"/> is the headless subset a run needs: the plan-referenced nodes and slots, their
/// topology-free state, the plan and the checkpoint. It carries no tree, links, anchors, sizes or layout.
/// <see cref="Full"/> is the same document widened to the whole tree, so it restores an editable diagram.
/// </remarks>
public enum SnapshotScope
{
    /// <summary>Plan-referenced nodes and slots only; executable, not editable.</summary>
    Engine = 0,

    /// <summary>Every node, slot, link and the tree, with anchors, sizes and layout; editable.</summary>
    Full = 1,
}
