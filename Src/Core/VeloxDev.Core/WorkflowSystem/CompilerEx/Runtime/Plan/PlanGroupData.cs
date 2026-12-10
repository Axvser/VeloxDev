using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 通用执行器注入的汇合载荷：保留按源节点键的旧视图，同时提供按边、按 token 的细分视图。
// 单源多端口与循环重访时，节点键无法区分，边键可以。
internal sealed class PlanGroupData : IEdgeGroupData
{
    private static readonly IReadOnlyDictionary<int, object?> EmptyEdges =
        new ReadOnlyDictionary<int, object?>(new Dictionary<int, object?>());

    private readonly IReadOnlyDictionary<INodeComponent, object?> _nodes;
    private readonly IReadOnlyDictionary<int, object?> _edges;
    private readonly IReadOnlyList<WorkflowToken> _tokens;

    public PlanGroupData(
        IReadOnlyDictionary<INodeComponent, object?> nodes,
        IReadOnlyDictionary<int, object?>? edges = null,
        IReadOnlyList<WorkflowToken>? tokens = null)
    {
        _nodes = nodes ?? new ReadOnlyDictionary<INodeComponent, object?>(
            new Dictionary<INodeComponent, object?>(WorkflowReferenceEqualityComparer<INodeComponent>.Instance));
        _edges = edges ?? EmptyEdges;
        _tokens = tokens ?? [];
    }

    public IReadOnlyList<int> EdgeIds
    {
        get
        {
            var ids = new List<int>(_edges.Count);
            foreach (var key in _edges.Keys) ids.Add(key);
            ids.Sort();
            return ids;
        }
    }

    public IReadOnlyList<WorkflowToken> Tokens => _tokens;

    public bool TryGetEdgeValue(int edgeId, out object? value) => _edges.TryGetValue(edgeId, out value);

    public object? this[INodeComponent key] => _nodes[key];

    public IEnumerable<INodeComponent> Keys => _nodes.Keys;

    public IEnumerable<object?> Values => _nodes.Values;

    public int Count => _nodes.Count;

    public bool ContainsKey(INodeComponent key) => _nodes.ContainsKey(key);

    public bool TryGetValue(INodeComponent key, out object? value) => _nodes.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<INodeComponent, object?>> GetEnumerator() => _nodes.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
