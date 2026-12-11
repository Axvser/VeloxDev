namespace VeloxDev.WorkflowSystem.Snapshots;

/// <summary>
/// Creates the components a snapshot names, by archive type key only.
/// </summary>
/// <remarks>
/// <para>
/// The archive's closed world is the security boundary: a type key is a name registered by the source generator in
/// this build, not an arbitrary type name handed to <c>Type.GetType</c>. A host that needs configured components
/// supplies its own factory — the default one consults the DI container first and falls back to the generated
/// reader's constructor.
/// </para>
/// <para>
/// Helpers are recreated, never restored: no helper state is written. A factory returns <see langword="null"/> for
/// a node/slot/link/tree helper key when the component's own default helper is the right one.
/// </para>
/// </remarks>
public interface IComponentFactory
{
    /// <summary>Whether this factory can create the given archive type key.</summary>
    /// <param name="typeKey">The archive wire name.</param>
    /// <returns><see langword="true"/> when the key resolves in this build.</returns>
    bool CanCreate(string typeKey);

    /// <summary>Creates a node for <paramref name="typeKey"/>.</summary>
    /// <param name="typeKey">The archive wire name.</param>
    /// <returns>The node.</returns>
    INodeComponent CreateNode(string typeKey);

    /// <summary>Creates a slot for <paramref name="typeKey"/>.</summary>
    /// <param name="typeKey">The archive wire name.</param>
    /// <returns>The slot.</returns>
    ISlotComponent CreateSlot(string typeKey);

    /// <summary>Creates a link for <paramref name="typeKey"/>.</summary>
    /// <param name="typeKey">The archive wire name.</param>
    /// <returns>The link.</returns>
    ILinkComponent CreateLink(string typeKey);

    /// <summary>Creates a tree for <paramref name="typeKey"/>.</summary>
    /// <param name="typeKey">The archive wire name.</param>
    /// <returns>The tree.</returns>
    ITreeComponent CreateTree(string typeKey);

    /// <summary>Creates the helper for a restored node, or returns <see langword="null"/> to keep its default.</summary>
    /// <param name="node">The restored node.</param>
    /// <param name="helperTypeKey">The helper's archive wire name, or <see langword="null"/>.</param>
    /// <returns>The helper, or <see langword="null"/>.</returns>
    INodeHelper? CreateNodeHelper(INodeComponent node, string? helperTypeKey);

    /// <summary>Creates the helper for a restored slot, or returns <see langword="null"/> to keep its default.</summary>
    /// <param name="slot">The restored slot.</param>
    /// <param name="helperTypeKey">The helper's archive wire name, or <see langword="null"/>.</param>
    /// <returns>The helper, or <see langword="null"/>.</returns>
    ISlotHelper? CreateSlotHelper(ISlotComponent slot, string? helperTypeKey);

    /// <summary>Creates the helper for a restored link, or returns <see langword="null"/> to keep its default.</summary>
    /// <param name="link">The restored link.</param>
    /// <param name="helperTypeKey">The helper's archive wire name, or <see langword="null"/>.</param>
    /// <returns>The helper, or <see langword="null"/>.</returns>
    ILinkHelper? CreateLinkHelper(ILinkComponent link, string? helperTypeKey);

    /// <summary>Creates the helper for a restored tree, or returns <see langword="null"/> to keep its default.</summary>
    /// <param name="tree">The restored tree.</param>
    /// <param name="helperTypeKey">The helper's archive wire name, or <see langword="null"/>.</param>
    /// <returns>The helper, or <see langword="null"/>.</returns>
    ITreeHelper? CreateTreeHelper(ITreeComponent tree, string? helperTypeKey);
}
