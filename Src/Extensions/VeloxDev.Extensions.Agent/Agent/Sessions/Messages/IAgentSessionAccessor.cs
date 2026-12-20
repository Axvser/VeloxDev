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

/// <summary>Supplies session metadata (user id, tenant, locale) when a session context is created.</summary>
public interface IAgentSessionAccessor
{
    /// <summary>Returns metadata for the run, or <c>null</c> for none.</summary>
    ValueTask<IReadOnlyDictionary<string, object?>?> GetMetadataAsync(
        object? nativeSession, ITreeComponent tree, CancellationToken cancellationToken);
}
