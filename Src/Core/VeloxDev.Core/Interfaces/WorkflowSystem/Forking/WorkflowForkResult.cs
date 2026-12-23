using System.Collections.Generic;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The components created by a viewport fork: the cloned nodes and the links copied between them.
/// </summary>
/// <remarks>
/// Both lists are in their original tree order (nodes first, then links), and every node and link belongs to the
/// tree the fork was applied to. The fork is one undoable step, so removing it with the tree's undo command removes
/// every returned component together.
/// </remarks>
public sealed class WorkflowForkResult
{
    internal WorkflowForkResult(
        IReadOnlyList<INodeComponent> nodes,
        IReadOnlyList<ILinkComponent> links)
    {
        Nodes = nodes ?? throw new System.ArgumentNullException(nameof(nodes));
        Links = links ?? throw new System.ArgumentNullException(nameof(links));
    }

    /// <summary>The cloned nodes.</summary>
    public IReadOnlyList<INodeComponent> Nodes { get; }

    /// <summary>The links copied between the cloned nodes; links leaving or entering the source selection are not copied.</summary>
    public IReadOnlyList<ILinkComponent> Links { get; }
}
