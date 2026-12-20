using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>
/// A tool finished — successfully, by refusing, or by throwing, which is why the outcome is carried rather
/// than implied.
/// </summary>
public sealed class AgentToolCallCompleted(
    string toolName, string result, AgentToolOutcome outcome, TimeSpan elapsed, bool executed) : AgentEvent
{
    /// <summary>Name of the tool.</summary>
    public string ToolName { get; } = toolName;

    /// <summary>The tool's result, rendered as text.</summary>
    public string Result { get; } = result;

    /// <summary>How it ended.</summary>
    public AgentToolOutcome Outcome { get; } = outcome;

    /// <summary>Wall-clock duration of the call.</summary>
    public TimeSpan Elapsed { get; } = elapsed;

    /// <summary>Whether the tool body actually started.</summary>
    public bool Executed { get; } = executed;
}
