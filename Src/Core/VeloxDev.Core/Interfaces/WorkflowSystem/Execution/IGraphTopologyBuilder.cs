using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Builds the read-only topology snapshot an <see cref="IGraphAnalyzer"/> consumes.
/// </summary>
/// <remarks>
/// <para>
/// The built-in implementation is <c>GraphTopologyBuilder.Instance</c>. A compile scope resolves this seam first, so a
/// host registration in <c>WorkflowApp.CompileTimeServices</c> (or <c>AddVeloxDev</c>) replaces it for every compile
/// path that uses the plan channel, including PNFJ shape validation.
/// </para>
/// <para>
/// Implementations must be stateless with respect to one build: every call allocates its own topology, and a returned
/// topology is never mutated. The result is a pure function of the graph, the request and the signal port.
/// </para>
/// </remarks>
public interface IGraphTopologyBuilder
{
    /// <summary>Builds a topology from <paramref name="request"/>.</summary>
    /// <param name="request">The starts, options, restriction, resolvers and services that drive the walk.</param>
    /// <param name="ct">Cancels the walk between nodes.</param>
    /// <returns>The immutable topology snapshot.</returns>
    Task<IGraphTopology> BuildAsync(GraphTopologyRequest request, CancellationToken ct = default);
}
