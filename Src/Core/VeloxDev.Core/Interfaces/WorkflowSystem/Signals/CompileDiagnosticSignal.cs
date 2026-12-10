using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Reports a compile-time diagnostic from a component.</summary>
public readonly struct CompileDiagnosticSignal : IEngineSignalSource
{
    /// <summary>Creates the signal.</summary>
    /// <param name="diagnostic">The diagnostic to report.</param>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> is <see langword="null"/>.</exception>
    public CompileDiagnosticSignal(WorkflowDiagnostic diagnostic)
        => Diagnostic = diagnostic ?? throw new ArgumentNullException(nameof(diagnostic));

    /// <summary>The diagnostic.</summary>
    public WorkflowDiagnostic Diagnostic { get; }

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.CompileDiagnostic;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Compile;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.ComponentToEngine;
}