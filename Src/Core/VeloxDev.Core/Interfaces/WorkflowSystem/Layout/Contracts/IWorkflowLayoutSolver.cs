namespace VeloxDev.WorkflowSystem;


/// <summary>A complete layout solution that can be registered on one tree's helper.</summary>
/// <remarks>
/// <para>The host owns when a layout runs and on which node; the solver owns how the snapshot becomes
/// positions. A solver receives the whole tree and the options (including
/// <see cref="WorkflowLayoutOptions.StartNode"/> for a scoped run) and returns the apply result.</para>
/// <para>The default implementation is <see cref="DefaultWorkflowLayoutSolver"/>: snapshot, run the injected
/// planner/cost through <see cref="WorkflowLayoutPipeline"/>, then apply once. A custom solution can replace
/// the planner, the stages, the cost, the applier or the whole composition without changing callers.</para>
/// </remarks>
public interface IWorkflowLayoutSolver
{
    /// <summary>Arranges <paramref name="tree"/> according to <paramref name="options"/>.</summary>
    /// <param name="tree">The tree to arrange.</param>
    /// <param name="options">Gaps, tolerance, pinning and the optional start node.</param>
    /// <returns>The apply result for the solved layout.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is <see langword="null"/>.</exception>
    WorkflowLayoutResult Arrange(ITreeComponent tree, WorkflowLayoutOptions options);
}
