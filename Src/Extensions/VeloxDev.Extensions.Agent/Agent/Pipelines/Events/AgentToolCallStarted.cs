using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>A tool is about to run.</summary>
public sealed class AgentToolCallStarted(string toolName) : AgentEvent
{
    /// <summary>Name of the tool, as it reaches the model.</summary>
    public string ToolName { get; } = toolName;
}
