using System;

namespace VeloxDev.WorkflowSystem;

/// <summary>Requests a proactive redirect to an upstream node.</summary>
public readonly struct RedirectRequestedSignal : IEngineSignalSource
{
    /// <summary>Creates the signal.</summary>
    /// <param name="target">The upstream node to re-run from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
    public RedirectRequestedSignal(INodeComponent target)
        => Target = target ?? throw new ArgumentNullException(nameof(target));

    /// <summary>The requested target.</summary>
    public INodeComponent Target { get; }

    /// <inheritdoc />
    public EngineSignalKind Kind => EngineSignalKind.RedirectRequested;

    /// <inheritdoc />
    public EngineSignalPhase Phase => EngineSignalPhase.Runtime;

    /// <inheritdoc />
    public EngineSignalDirection Direction => EngineSignalDirection.ComponentToEngine;
}