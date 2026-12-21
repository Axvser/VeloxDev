using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.AI.Workflow.Functions;

// 编译运行的节点可能改写工作流组件；节点收尾与整轮结束时标脏，让宿主帧循环刷新画布。
internal sealed class DirtyMarkingExecutionObserver(
    IExecutionObserver? downstream,
    Action markDirty) : IExecutionObserver
{
    public async Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        try
        {
            if (downstream is not null)
                await downstream.OnObservedAsync(observation, cancellationToken);
        }
        finally
        {
            if (observation.Kind is ExecutionObservationKind.NodeSucceeded
                or ExecutionObservationKind.NodeFailed
                or ExecutionObservationKind.NodeRetried
                or ExecutionObservationKind.RunEnded)
            {
                markDirty();
            }
        }
    }
}
