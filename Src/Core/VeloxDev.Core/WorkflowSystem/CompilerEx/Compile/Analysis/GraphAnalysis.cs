using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One shape analysis: the detected execution class, the topology it was read from, its components and diagnostics.
/// </summary>
/// <remarks>
/// <see cref="Mode"/> is the smallest executable class the analyzer proved; <see cref="GraphMode"/> also carries the
/// host's requested mode in <see cref="WorkflowCompileOptions.RequestedMode"/>, which only decides whether a mismatch is
/// recorded as an error. A host implementing <see cref="IGraphAnalyzer"/> returns this type, so its constructor and
/// members are public.
/// </remarks>
public sealed class GraphAnalysis
{
    /// <summary>Creates an analysis result.</summary>
    /// <param name="topology">The topology the analysis read.</param>
    /// <param name="mode">The detected execution class.</param>
    /// <param name="shape">The detected structural shape.</param>
    /// <param name="components">The strongly connected components, in deterministic order.</param>
    /// <param name="diagnostics">The analysis diagnostics; may be empty.</param>
    /// <param name="seriesParallelReduction">The series-parallel reduction, when the analyzer computed one.</param>
    /// <exception cref="System.ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public GraphAnalysis(
        IGraphTopology topology,
        GraphMode mode,
        GraphShape shape,
        IReadOnlyList<IGraphComponent> components,
        IReadOnlyList<PlanDiagnostic> diagnostics,
        SeriesParallelReduction? seriesParallelReduction = null)
    {
        Topology = topology ?? throw new System.ArgumentNullException(nameof(topology));
        Mode = mode;
        Shape = shape;
        Components = components ?? throw new System.ArgumentNullException(nameof(components));
        Diagnostics = diagnostics ?? throw new System.ArgumentNullException(nameof(diagnostics));
        SeriesParallelReduction = seriesParallelReduction;
    }

    /// <summary>The topology the analysis read.</summary>
    public IGraphTopology Topology { get; }

    /// <summary>The detected execution class.</summary>
    public GraphMode Mode { get; }

    /// <summary>The detected structural shape.</summary>
    public GraphShape Shape { get; }

    /// <summary>The strongly connected components, in deterministic order.</summary>
    public IReadOnlyList<IGraphComponent> Components { get; }

    /// <summary>The analysis diagnostics; may be empty.</summary>
    public IReadOnlyList<PlanDiagnostic> Diagnostics { get; }

    /// <summary>
    /// The two-terminal series-parallel reduction the analyzer computed, or <see langword="null"/> when it was not run
    /// (for example on a cyclic topology).
    /// </summary>
    public SeriesParallelReduction? SeriesParallelReduction { get; }

    /// <summary>Whether any diagnostic is an error.</summary>
    public bool HasErrors
    {
        get
        {
            foreach (var diagnostic in Diagnostics)
                if (diagnostic.Level == WorkflowDiagnosticLevel.Error) return true;
            return false;
        }
    }
}
