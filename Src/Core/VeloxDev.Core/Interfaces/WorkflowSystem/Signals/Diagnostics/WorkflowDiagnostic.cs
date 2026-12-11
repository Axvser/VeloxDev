using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>One diagnostic produced by a pipeline signal.</summary>
/// <param name="Level">The severity.</param>
/// <param name="Code">A stable machine-readable code.</param>
/// <param name="Message">The human-readable description.</param>
/// <param name="Node">The node the diagnostic belongs to, when known.</param>
/// <param name="Signal">The signal that produced it, when known.</param>
/// <param name="Exception">The original exception, when this record wraps one.</param>
public sealed record WorkflowDiagnostic(
    WorkflowDiagnosticLevel Level,
    string Code,
    string Message,
    INodeComponent? Node = null,
    EngineSignalKind? Signal = null,
    Exception? Exception = null);