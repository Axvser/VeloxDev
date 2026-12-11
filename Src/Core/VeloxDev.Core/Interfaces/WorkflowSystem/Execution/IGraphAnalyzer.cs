using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Detects the execution class of a compiled graph's topology.
/// </summary>
/// <remarks>
/// This is the compile-time shape seam. The workflow facade resolves an implementation from the compile scope — a
/// host registration wins over the built-in <c>GraphAnalyzer</c> — and uses the returned
/// <see cref="GraphAnalysis.Mode"/> to choose the plan or the structured fast path. Implementations must be
/// stateless with respect to one analysis: every input is the topology and the options.
/// </remarks>
public interface IGraphAnalyzer
{
    /// <summary>Analyzes <paramref name="topology"/> and returns the execution class and its components.</summary>
    /// <param name="topology">The read-only topology snapshot.</param>
    /// <param name="options">The compilation options; <see langword="null"/> analyzes with the defaults.</param>
    /// <returns>The analysis, including diagnostics for a rejected requested mode.</returns>
    GraphAnalysis Analyze(IGraphTopology topology, WorkflowCompileOptions? options = null);
}
