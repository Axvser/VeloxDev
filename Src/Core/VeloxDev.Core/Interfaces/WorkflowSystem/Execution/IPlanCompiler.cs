using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Compiles a component tree into a <see cref="CompiledGraph"/> that may carry a general plan.
/// </summary>
/// <remarks>
/// This is the plan-oriented compiler seam. Every mode — including <see cref="GraphMode.Pnfj"/> and
/// <see cref="CompileRole.Terminal"/> — produces a <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.PlanSegment"/>;
/// the legacy structured compilation remains a separate public method during the transition. Implementations must
/// be safe to call once per compilation and may be constructed by an <see cref="IPlanCompilerFactory"/>.
/// </remarks>
public interface IPlanCompiler
{
    /// <summary>Compiles the graph described by <paramref name="request"/>.</summary>
    /// <param name="request">The node, role, options and optional resolvers.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled root graph.</returns>
    Task<CompiledGraph> CompileAsync(CompilePlanRequest request, CancellationToken ct = default);
}
