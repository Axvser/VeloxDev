namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Optional graph-level helper resolution. A container-aware helper asks the graph scope first and the
/// application root second; returning <c>null</c> lets the helper fall back to its behaviour contract.
/// </summary>
public interface IHelperLocator
{
    /// <summary>Returns the tree helper for <paramref name="tree"/>, or <c>null</c> to use the default path.</summary>
    ITreeHelper? LocateTree(ITreeComponent tree);

    /// <summary>Returns the node helper for <paramref name="node"/>, or <c>null</c> to use the default path.</summary>
    INodeHelper? LocateNode(INodeComponent node);

    /// <summary>Returns the slot helper for <paramref name="slot"/>, or <c>null</c> to use the default path.</summary>
    ISlotHelper? LocateSlot(ISlotComponent slot);

    /// <summary>Returns the link helper for <paramref name="link"/>, or <c>null</c> to use the default path.</summary>
    ILinkHelper? LocateLink(ILinkComponent link);
}
