using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Compiles a component tree into a <see cref="CompiledGraph"/> that may carry a general plan.
/// </summary>
/// <remarks>
/// This is the plan-oriented compiler seam. The existing <c>CompileAsync</c> facade remains the PNFJ entry point and
/// is not replaced by this interface. Implementations must be safe to call once per compilation and may be
/// constructed by an <see cref="IPlanCompilerFactory"/>.
/// </remarks>
public interface IPlanCompiler
{
    /// <summary>Compiles the graph described by <paramref name="request"/>.</summary>
    /// <param name="request">The node, role, options and optional resolvers.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled root graph.</returns>
    Task<CompiledGraph> CompileAsync(CompilePlanRequest request, CancellationToken ct = default);
}
