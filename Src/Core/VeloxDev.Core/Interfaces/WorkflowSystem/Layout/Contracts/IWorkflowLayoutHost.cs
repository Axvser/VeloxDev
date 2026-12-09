namespace VeloxDev.WorkflowSystem;


/// <summary>
/// A tree helper that can host one layout solution per tree (one node editor).
/// </summary>
/// <remarks>
/// <para>The helper is the registration point because its lifetime matches the editor. Register a custom
/// <see cref="IWorkflowLayoutSolver"/> once; every <see cref="WorkflowLayoutEx.Arrange(INodeComponent, WorkflowLayoutOptions?)"/>
/// call on a node of that tree reaches it through the node's parent.</para>
/// <para>The start node is only a scope: when it is supplied the solver should set
/// <see cref="WorkflowLayoutOptions.StartNode"/> (the helper does this) and leave everything outside its
/// reachable set untouched.</para>
/// </remarks>
public interface IWorkflowLayoutHost
{
    /// <summary>The solution used by this tree; the default when never replaced.</summary>
    IWorkflowLayoutSolver LayoutSolver { get; set; }

    /// <summary>Arranges this tree, optionally scoped to <paramref name="start"/>.</summary>
    /// <param name="start">The node to start from, or <see langword="null"/> for the whole tree.</param>
    /// <param name="options">Layout options; a default set when omitted.</param>
    /// <returns>The apply result.</returns>
    WorkflowLayoutResult Arrange(
        INodeComponent? start, WorkflowLayoutOptions? options = null);
}
