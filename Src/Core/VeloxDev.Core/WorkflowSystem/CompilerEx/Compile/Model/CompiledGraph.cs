using System;
using System.Collections.Generic;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compiled output: one general execution plan plus the compile identity of every node it contains.
/// </summary>
/// <remarks>
/// <para>
/// The plan is the sole content. Every mode — PNFJ, series-parallel, DAG and cyclic — is represented as a
/// <see cref="GraphPlan"/>; there is no segment tree. The plan carries the node/edge topology, joins, loop regions
/// and the immutable engine graph, and is serialized with the graph.
/// </para>
/// <para>
/// The compile identity (<see cref="TryGetCompileInfo"/>) is runtime state derived from the plan at compile time and
/// is not serialized, so a restored graph reports no bindings. The <see cref="Mode"/> and <see cref="Capabilities"/>
/// mirror the plan for hosts that read them without a plan.
/// </para>
/// </remarks>
public sealed partial class CompiledGraph
{
    [VeloxProperty] private GraphPlan? _plan;

    // 执行模式与能力：VeloxProperty ⇒ 随图归档；Create 时从计划复制，宿主不必先取计划。
    [VeloxProperty] private GraphMode _mode = GraphMode.Pnfj;
    [VeloxProperty] private GraphCapabilities _capabilities =
        GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
        GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches;

    // 节点 → 编译身份。同一趟编译的每一层子图共享这一份；运行期只读。
    // 不是 VeloxProperty ⇒ 不进归档：还原出来的图没有绑定。
    internal IReadOnlyDictionary<INodeComponent, NodeCompileInfo> CompileBindings { get; init; } =
        new Dictionary<INodeComponent, NodeCompileInfo>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

    /// <summary>
    /// Reads the compile identity the compiler assigned to <paramref name="node"/> in this graph.
    /// </summary>
    /// <param name="node">A node of this compiled graph.</param>
    /// <param name="info">The identity, when the node was compiled into this graph.</param>
    /// <returns>
    /// <see langword="true"/> when the node has a binding; <see langword="false"/> for nodes that were never
    /// compiled into it and for a graph restored from a document, whose bindings are not serialized.
    /// </returns>
    public bool TryGetCompileInfo(INodeComponent node, out NodeCompileInfo? info)
    {
        if (node is null)
        {
            info = null;
            return false;
        }

        return CompileBindings.TryGetValue(node, out info);
    }

    /// <summary>
    /// Reads the plan entry the compiler assigned to <paramref name="node"/>.
    /// </summary>
    /// <param name="node">A node of this compiled graph.</param>
    /// <param name="plan">The node's plan entry, when the graph carries a plan.</param>
    /// <returns><see langword="true"/> when the node has a plan entry.</returns>
    public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
    {
        if (node is null || Plan is not { } graphPlan)
        {
            plan = null;
            return false;
        }

        return graphPlan.TryGetNodePlan(node, out plan);
    }

    /// <summary>
    /// Creates a compiled graph from an external plan compiler's plan and optional bindings.
    /// </summary>
    /// <remarks>
    /// This factory is the supported construction path for an <see cref="IPlanCompiler"/> implemented outside Core.
    /// When <paramref name="compileBindings"/> is omitted, a legacy identity is derived from the plan's node plans
    /// (<see cref="NodeCompileInfo.Order"/> and join inputs), so <see cref="TryGetCompileInfo"/> keeps working.
    /// </remarks>
    /// <param name="plan">The general plan; <see langword="null"/> keeps the PNFJ defaults.</param>
    /// <param name="compileBindings">The compile-identity table.</param>
    /// <returns>The compiled graph.</returns>
    public static CompiledGraph Create(
        GraphPlan? plan = null,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? compileBindings = null)
    {
        var graph = new CompiledGraph
        {
            _plan = plan,
            CompileBindings = compileBindings ?? BuildCompileBindings(plan),
        };

        graph.Mode = plan?.Mode ?? GraphMode.Pnfj;
        graph.Capabilities = plan?.Capabilities ?? (
            GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
            GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches);

        return graph;
    }

    // 外部编译器没有提供旧身份表时，用 NodePlan 的顺序与 join 输入补齐，保证旧读者继续可用。
    private static IReadOnlyDictionary<INodeComponent, NodeCompileInfo> BuildCompileBindings(GraphPlan? plan)
    {
        var bindings = new Dictionary<INodeComponent, NodeCompileInfo>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        if (plan is not null)
        {
            foreach (var nodePlan in plan.Bindings.Values)
            {
                var inputs = nodePlan.InputNodes.Count > 0 ? nodePlan.InputNodes : null;
                bindings[nodePlan.Node] = NodeCompileInfo.Create(nodePlan.Order, inputs);
            }
        }

        return bindings;
    }
}
