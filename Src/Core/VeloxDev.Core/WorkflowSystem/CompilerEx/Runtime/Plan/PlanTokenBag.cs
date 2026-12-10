using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 执行器的活动 token 集合，按到达顺序；只暴露 ITokenBag，供 IPlanRuntimeState 观察。
internal sealed class PlanTokenBag : ITokenBag
{
    private readonly List<WorkflowToken> _tokens = [];

    public IReadOnlyList<WorkflowToken> Tokens => _tokens;

    public int Count => _tokens.Count;

    public void Add(WorkflowToken token) => _tokens.Add(token);

    public bool TryTake(out WorkflowToken token)
    {
        if (_tokens.Count == 0)
        {
            token = default;
            return false;
        }

        token = _tokens[0];
        _tokens.RemoveAt(0);
        return true;
    }

    public void Clear() => _tokens.Clear();
}
