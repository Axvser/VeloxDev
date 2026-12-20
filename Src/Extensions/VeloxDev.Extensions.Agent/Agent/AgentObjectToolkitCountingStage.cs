using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Pipelines;

namespace VeloxDev.AI;

    /// <summary>
    /// Counts completed calls and raises <see cref="ToolCalled"/>.
    /// <para>
    /// Counts successes only, which is what the old <c>AfterCall</c> hook saw: a caller that wants the
    /// refusals and failures too now has them on the pipeline, which is the point of the events carrying
    /// an outcome rather than the absence of a call meaning "failed".
    /// </para>
    /// </summary>
    internal sealed class CountingStage(AgentObjectToolkit owner) : IAgentPipelineStage
    {
        public ValueTask OnEventAsync(
            AgentEvent agentEvent, Func<AgentEvent, ValueTask> next, CancellationToken cancellationToken)
        {
            if (agentEvent is AgentToolCallCompleted { Executed: true } completed)
                owner.RecordExecuted(completed);

            return next(agentEvent);
        }
    }
