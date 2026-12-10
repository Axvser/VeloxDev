using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// One plan-level diagnostic.
/// </summary>
/// <param name="Level">The severity.</param>
/// <param name="Code">The stable code, from <see cref="PlanDiagnosticCodes"/>.</param>
/// <param name="Message">The human-readable description.</param>
/// <param name="Node">The node the diagnostic belongs to, when known.</param>
/// <param name="Edge">The edge the diagnostic belongs to, when known.</param>
/// <param name="LoopRegionId">The loop region the diagnostic belongs to, or <c>-1</c>.</param>
public sealed record PlanDiagnostic(
    WorkflowDiagnosticLevel Level,
    string Code,
    string Message,
    INodeComponent? Node = null,
    PlanEdge? Edge = null,
    int LoopRegionId = -1);
