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

/// <summary>Supplies the context window / output limits used for automatic compaction.</summary>
public interface IAgentContextCompactionPolicy
{
    /// <summary>Returns the model's limits, or <c>false</c> when this policy does not apply.</summary>
    bool TryGetLimits(out int maxContextWindowTokens, out int maxOutputTokens);
}
