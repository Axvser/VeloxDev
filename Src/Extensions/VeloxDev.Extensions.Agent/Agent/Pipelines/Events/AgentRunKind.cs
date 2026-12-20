using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;

namespace VeloxDev.AI.Pipelines;

/// <summary>Which entry point produced the run.</summary>
public enum AgentRunKind
{
    /// <summary><c>AIAgent.RunAsync</c> — one response, delivered whole.</summary>
    Complete,

    /// <summary><c>AIAgent.RunStreamingAsync</c> — fragments, delivered as they arrive.</summary>
    Streaming,
}
