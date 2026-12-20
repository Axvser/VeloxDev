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

/// <summary>
/// The session a message belongs to. Passed to every session seam; the registry never creates a DI scope per
/// session, so this object is the per-session carrier.
/// </summary>
/// <param name="SessionId">A stable id for the native session, or <c>null</c> for a stateless run.</param>
/// <param name="NativeSession">The framework's <c>AgentSession</c>, when the run supplied one.</param>
/// <param name="Tree">The workflow tree the scope is bound to.</param>
/// <param name="Metadata">Extra facts supplied by <see cref="IAgentSessionAccessor"/>.</param>
/// <param name="History">Messages loaded by <see cref="IAgentMessageStore"/> at session start.</param>
public sealed record AgentSessionContext(
    string? SessionId,
    object? NativeSession,
    ITreeComponent Tree,
    IReadOnlyDictionary<string, object?>? Metadata = null,
    IReadOnlyList<AgentSessionMessage>? History = null)
{
    /// <summary>The scope that raised the run; use <see cref="WorkflowAgentScope.IsSpawnedChild"/> to separate roots from sub-agents.</summary>
    public WorkflowAgentScope? Scope { get; init; }
}
