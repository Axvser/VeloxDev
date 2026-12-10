using VeloxDev.MVVM;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// A compiled-graph segment that carries a general <see cref="GraphPlan"/>.
/// </summary>
/// <remarks>
/// This is the fourth concrete <see cref="CompileSegment"/> type. The structured runtime does not drive it yet;
/// it exists so a general compiler can hand its result through the same compiled-graph container.
/// </remarks>
public sealed partial class PlanSegment : CompileSegment
{
    [VeloxProperty] private GraphPlan? _plan;
}
