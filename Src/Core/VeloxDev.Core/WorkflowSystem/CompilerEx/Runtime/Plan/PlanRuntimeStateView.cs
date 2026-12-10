using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 执行器的 IPlanRuntimeState 视图：计划、活动 token、循环迭代与节点状态。
// 由执行器独占；RuntimeContext 暴露它给转型 IPlanRuntimeState 的节点。非线程安全。
internal sealed class PlanRuntimeStateView : IPlanRuntimeState
{
    private readonly IExecutionPlan _plan;
    private readonly Dictionary<int, int> _loopIterations = [];

    public PlanRuntimeStateView(IExecutionPlan plan)
    {
        _plan = plan;
        Tokens = new PlanTokenBag();
    }

    public Dictionary<INodeComponent, NodeActivationState> States { get; } =
        new(VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

    public IExecutionPlan Plan => _plan;

    public ITokenBag Tokens { get; }

    public IReadOnlyDictionary<int, int> LoopIterations => _loopIterations;

    public NodeActivationState GetNodeState(INodeComponent node)
    {
        if (node is not null && States.TryGetValue(node, out var state)) return state;
        return NodeActivationState.Inactive;
    }

    public void SetLoopIteration(int regionId, int iteration) => _loopIterations[regionId] = iteration;

    public int GetLoopIteration(int regionId)
        => _loopIterations.TryGetValue(regionId, out var iteration) ? iteration : -1;
}
