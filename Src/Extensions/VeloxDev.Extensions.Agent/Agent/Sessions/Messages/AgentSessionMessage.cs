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

/// <summary>One message observed, forwarded or intercepted between the host, the model and its tools.</summary>
/// <param name="Kind">What the message is.</param>
/// <param name="Direction">Which side it travels on.</param>
/// <param name="SessionId">The session's stable id, when one exists.</param>
/// <param name="Content">The payload; its type follows <paramref name="Kind"/>.</param>
/// <param name="CorrelationId">A turn or tool-call id that ties a start to its completion.</param>
/// <param name="Timestamp">When the message was observed.</param>
/// <param name="Metadata">Extra facts for this message.</param>
public sealed record AgentSessionMessage(
    AgentMessageKind Kind,
    AgentMessageDirection Direction,
    string? SessionId,
    object? Content,
    string? CorrelationId = null,
    DateTimeOffset? Timestamp = null,
    IReadOnlyDictionary<string, object?>? Metadata = null);
