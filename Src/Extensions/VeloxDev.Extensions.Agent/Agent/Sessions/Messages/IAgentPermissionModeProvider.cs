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

/// <summary>Contributes the initial permission mode.</summary>
public interface IAgentPermissionModeProvider
{
    /// <summary>Returns the mode to start in when the host configured none.</summary>
    VeloxDev.AI.Safety.AgentPermissionMode? GetMode();
}
