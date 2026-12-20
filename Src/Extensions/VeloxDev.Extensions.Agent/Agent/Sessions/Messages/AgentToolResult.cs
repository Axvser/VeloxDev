using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

/// <summary>How one tool call ended, in the shape the session seams receive.</summary>
/// <param name="Invocation">The call that ran.</param>
/// <param name="Result">The result as the model would receive it.</param>
/// <param name="Outcome">Whether it succeeded, was refused, or threw.</param>
/// <param name="Elapsed">Wall-clock duration.</param>
/// <param name="Error">The exception, when <paramref name="Outcome"/> is <see cref="AgentToolOutcome.Failed"/>.</param>
public sealed record AgentToolResult(
    ToolInvocation Invocation,
    string Result,
    AgentToolOutcome Outcome,
    TimeSpan Elapsed,
    Exception? Error = null,
    bool Executed = false);
