namespace VeloxDev.WorkflowSystem;


/// <summary>The data computed from a problem: final positions, cost and diagnostics.</summary>
/// <remarks>
/// A solution owns no model reference beyond <see cref="WorkflowLayoutProblem.Sources"/>; it is safe to inspect
/// or discard without touching the tree. <see cref="IWorkflowLayoutApplier"/> is the only component that writes
/// it back.
/// </remarks>
public sealed class WorkflowLayoutSolution
{
    /// <summary>Creates a solution.</summary>
    /// <param name="problem">The snapshot that was solved.</param>
    /// <param name="options">The options used for the solve.</param>
    /// <param name="placements">One placement per problem node.</param>
    /// <param name="cost">The measured cost.</param>
    /// <param name="diagnostics">Human-readable notes about the solve.</param>
    /// <exception cref="ArgumentNullException">Any reference argument is <see langword="null"/>.</exception>
    public WorkflowLayoutSolution(
        WorkflowLayoutProblem problem,
        WorkflowLayoutOptions options,
        IReadOnlyList<WorkflowLayoutPlacement> placements,
        WorkflowLayoutCostBreakdown cost,
        IReadOnlyList<string> diagnostics)
    {
        Problem = problem ?? throw new ArgumentNullException(nameof(problem));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Placements = placements ?? throw new ArgumentNullException(nameof(placements));
        Cost = cost;
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    /// <summary>The snapshot that was solved.</summary>
    public WorkflowLayoutProblem Problem { get; }

    /// <summary>The options used for the solve.</summary>
    public WorkflowLayoutOptions Options { get; }

    /// <summary>One placement per problem node, in problem order.</summary>
    public IReadOnlyList<WorkflowLayoutPlacement> Placements { get; }

    /// <summary>The measured cost of the solution.</summary>
    public WorkflowLayoutCostBreakdown Cost { get; }

    /// <summary>Human-readable notes about the solve.</summary>
    public IReadOnlyList<string> Diagnostics { get; }

    /// <summary>Whether the problem contains no nodes.</summary>
    public bool IsEmpty => Placements.Count == 0;

    /// <summary>Whether at least one placement asks to move its node.</summary>
    public bool HasMoves
    {
        get
        {
            for (var i = 0; i < Placements.Count; i++)
            {
                if (Placements[i].Moved) return true;
            }
            return false;
        }
    }
}
