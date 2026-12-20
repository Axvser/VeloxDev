using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// A run ended badly — an exception, or cancellation.
/// <para>
/// Cancellation is reported separately from failure because a host that cancelled on purpose should not
/// render an error, and a pipeline that collapsed the two would leave it no way to tell.
/// </para>
/// </summary>
public sealed class AgentTurnFaulted(AgentRunKind kind, Exception? error, bool cancelled) : AgentEvent
{
    /// <summary>Whether this came from <c>RunAsync</c> or <c>RunStreamingAsync</c>.</summary>
    public AgentRunKind Kind { get; } = kind;

    /// <summary>The failure, or <c>null</c> when the run was cancelled.</summary>
    public Exception? Error { get; } = error;

    /// <summary>True when the run ended because its token was signalled, not because it failed.</summary>
    public bool Cancelled { get; } = cancelled;
}
