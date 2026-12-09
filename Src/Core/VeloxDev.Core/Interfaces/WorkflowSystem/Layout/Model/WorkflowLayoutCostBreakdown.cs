namespace VeloxDev.WorkflowSystem;


/// <summary>The cost a solution pays, decomposed so a planner can compare alternatives.</summary>
/// <remarks>
/// Crossings are measured on <b>solved</b> geometry, never on a curve the view published before the solve:
/// each edge becomes the straight segment between its nodes' solved centres, and a shared endpoint does not
/// count. <see cref="CrossingsApproximate"/> therefore records that the count describes the cost model's
/// centre-line approximation, not the eventual drawn curve. Crossings remain diagnostic only in the first
/// pipeline version: no position decision reads them.
/// </remarks>
public readonly struct WorkflowLayoutCostBreakdown
{
    /// <summary>Whether overlaps and crossings were measured; false when disabled by the options.</summary>
    public bool CostMeasured { get; init; }

    /// <summary>The number of crossing pairs of links, measured on solved centre lines.</summary>
    public int Crossings { get; init; }

    /// <summary>Whether crossings were estimated from solved centre lines rather than published view curves.</summary>
    public bool CrossingsApproximate { get; init; }

    /// <summary>The number of node pairs whose rectangles overlap with positive area.</summary>
    public int Overlaps { get; init; }

    /// <summary>The total overlapping area, in squared world units.</summary>
    public double OverlapArea { get; init; }

    /// <summary>The sum of the Euclidean displacement of every moved node.</summary>
    public double Displacement { get; init; }

    /// <summary>The largest Euclidean displacement of any node.</summary>
    public double MaxDisplacement { get; init; }

    /// <summary>The union of the solved node rectangles.</summary>
    public WorkflowBounds Bounds { get; init; }
}
