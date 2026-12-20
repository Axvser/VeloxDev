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

/// <summary>Which side of the session a message travels on.</summary>
public enum AgentMessageDirection
{
    /// <summary>From the host or user into the model.</summary>
    Inbound,

    /// <summary>From the model or its tools out to the host.</summary>
    Outbound,

    /// <summary>Internal boundary or accounting.</summary>
    Internal,
}
