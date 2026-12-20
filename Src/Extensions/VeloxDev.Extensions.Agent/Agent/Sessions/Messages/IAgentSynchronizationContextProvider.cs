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

/// <summary>Supplies the synchronization context the scope should marshal onto.</summary>
public interface IAgentSynchronizationContextProvider
{
    /// <summary>Returns the context, or <c>null</c> for none.</summary>
    SynchronizationContext? GetContext();
}
