using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>A run finished. Reported for the streaming and non-streaming paths alike.</summary>
public sealed class AgentTurnCompleted(AgentRunKind kind, string? text, TimeSpan elapsed, UsageDetails? usage = null) : AgentEvent
{
    /// <summary>Whether this came from <c>RunAsync</c> or <c>RunStreamingAsync</c>.</summary>
    public AgentRunKind Kind { get; } = kind;

    /// <summary>
    /// The run's visible text as the agent reported it — populated on the non-streaming path, and
    /// <c>null</c> when streaming, where the text arrives as <see cref="AgentTextDelta"/> instead.
    /// </summary>
    public string? Text { get; } = text;

    /// <summary>Wall-clock duration of the run.</summary>
    public TimeSpan Elapsed { get; } = elapsed;

    /// <summary>
    /// What the provider reported the turn cost, when it reported anything. The streaming path may report
    /// this separately as <see cref="AgentUsageReported"/>.
    /// </summary>
    public UsageDetails? Usage { get; } = usage;
}
