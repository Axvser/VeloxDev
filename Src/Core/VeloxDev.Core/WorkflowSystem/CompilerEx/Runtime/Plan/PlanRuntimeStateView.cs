using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 执行器的 IPlanRuntimeState 视图：计划、活动 token、循环迭代与节点状态。
// 节点状态直接读写执行器的引擎 id 数组；宿主仍按组件查询，经组件表映射。
// 由执行器独占；RuntimeContext 暴露它给转型 IPlanRuntimeState 的节点。非线程安全。
internal sealed class PlanRuntimeStateView : IPlanRuntimeState
{
    private readonly IExecutionPlan _plan;
    private readonly EngineComponentTable _table;
    private readonly NodeActivationState[] _states;
    private readonly Dictionary<int, int> _loopIterations = [];

    public PlanRuntimeStateView(IExecutionPlan plan, EngineComponentTable table, NodeActivationState[] states)
    {
        _plan = plan;
        _table = table;
        _states = states;
        Tokens = new PlanTokenBag();
    }

    public IExecutionPlan Plan => _plan;

    public ITokenBag Tokens { get; }

    public IReadOnlyDictionary<int, int> LoopIterations => _loopIterations;

    public NodeActivationState GetNodeState(INodeComponent node)
    {
        if (node is not null && _table.NodeIdByComponent.TryGetValue(node, out var nodeId)) return _states[nodeId];
        return NodeActivationState.Inactive;
    }

    public void SetNodeState(int nodeId, NodeActivationState state) => _states[nodeId] = state;

    public void SetLoopIteration(int regionId, int iteration) => _loopIterations[regionId] = iteration;

    public int GetLoopIteration(int regionId)
        => _loopIterations.TryGetValue(regionId, out var iteration) ? iteration : -1;
}
