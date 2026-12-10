using System;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>One pipeline event delivered to component and DI observers.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Phase">The phase it happened in.</param>
/// <param name="Sequence">A monotonic sequence number within the compile or run.</param>
/// <param name="Timestamp">When the event was created.</param>
/// <param name="Node">The node the event belongs to, when it has one.</param>
/// <param name="Compile">The compile-time context, when the event belongs to compilation.</param>
/// <param name="Runtime">The runtime context, when the event belongs to a run.</param>
/// <param name="Diagnostic">A diagnostic, when the event reports one.</param>
/// <param name="Exception">The original exception, when the event wraps one.</param>
/// <param name="Value">The kind-specific payload.</param>
/// <param name="Message">A human-readable message, when the event carries one.</param>
public record PipelineObservation(
    PipelineObservationKind Kind,
    EngineSignalPhase Phase,
    long Sequence,
    DateTimeOffset Timestamp,
    INodeComponent? Node = null,
    ICompileContext? Compile = null,
    ITaskContext? Runtime = null,
    WorkflowDiagnostic? Diagnostic = null,
    Exception? Exception = null,
    object? Value = null,
    string? Message = null);
