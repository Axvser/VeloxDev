using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// 一个强连通分量。IsCyclic 区分「大小 > 1」与「单点自环」两种真正的环；
// 单点无自环的分量只是普通 DAG 节点。
internal sealed class StronglyConnectedComponent : IGraphComponent
{
    public StronglyConnectedComponent(
        int id, IReadOnlyList<INodeComponent> nodes, bool isCyclic)
    {
        Id = id;
        Nodes = nodes;
        IsCyclic = isCyclic;
    }

    public int Id { get; }

    public IReadOnlyList<INodeComponent> Nodes { get; }

    public bool IsCyclic { get; }
}
