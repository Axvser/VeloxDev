using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Reports an advisory node status; the engine keeps the authoritative status.</summary>
public readonly struct NodeStatusReportSignal : IEngineSignalSource
{
    /// <summary>Creates the signal.</summary>
    /// <param name="status">The suggested status text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="status"/> is <see langword="null"/>.</exception>
    public NodeStatusReportSignal(string status)
        => Status = status ?? throw new ArgumentNullException(nameof(status));

    /// <summary>The suggested status text.</summary>
    public string Status { get; }

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.NodeStatusReport;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.ComponentToEngine;
}