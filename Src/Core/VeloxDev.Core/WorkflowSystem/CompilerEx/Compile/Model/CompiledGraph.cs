using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.Serialization;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// An ordered collection of compiled segments viewed as a compiled graph.
/// Nestable: BranchSegment / ParallelSegment each hold a child <see cref="CompiledGraph"/>.
/// The compiled output is immutable — it only describes the set of possible executions; the actual path is driven
/// by runtime state.
/// <para>
/// It also owns the <b>compile identity</b> of every node it contains. The compiler writes the bindings here and the
/// runtime reads them back from here; nodes are never asked to carry compiler state. That is why a node that does
/// not record the compile notification still takes part in joins and redirects.
/// </para>
/// </summary>
public sealed partial class CompiledGraph
{
    [VeloxProperty] private ObservableCollection<CompileSegment> _entries = [];

    // 执行模式与能力：VeloxProperty ⇒ 随图归档；默认值就是旧的 PNFJ 行为。
    [VeloxProperty] private GraphMode _mode = GraphMode.Pnfj;
    [VeloxProperty] private GraphCapabilities _capabilities =
        GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
        GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches;

    // 节点 → 编译身份。同一趟编译的每一层子图共享这一份；运行期只读，扇出的并发分支安全。
    // 不是 VeloxProperty ⇒ 不进归档：还原出来的图没有绑定，与还原节点丢失编译身份一致。
    internal IReadOnlyDictionary<INodeComponent, NodeCompileInfo> CompileBindings { get; init; } =
        new Dictionary<INodeComponent, NodeCompileInfo>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

    // 一般图的计划与节点级计划表。PNFJ 为 null / 空表，行为与旧版一致。
    internal GraphPlan? Plan { get; set; }

    internal IReadOnlyDictionary<INodeComponent, NodePlan> PlanBindings { get; set; } =
        new Dictionary<INodeComponent, NodePlan>(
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
    /// Reads the general-plan entry the compiler assigned to <paramref name="node"/>.
    /// </summary>
    /// <param name="node">A node of this compiled graph.</param>
    /// <param name="plan">The node's plan, when the graph carries one.</param>
    /// <returns>
    /// <see langword="true"/> when the node has a plan entry. A PNFJ graph has no plan, so this always returns
    /// <see langword="false"/> there.
    /// </returns>
    public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
    {
        if (node is null)
        {
            plan = null;
            return false;
        }

        if (PlanBindings.TryGetValue(node, out plan))
            return true;

        if (Plan is not null && Plan.TryGetNodePlan(node, out plan))
            return true;

        plan = null;
        return false;
    }

    /// <summary>
    /// Creates a compiled graph from an external compiler's plan, bindings and segments.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This factory is the supported construction path for an <see cref="IPlanCompiler"/> implemented outside Core.
    /// The <c>CompileBindings</c> and <c>PlanBindings</c> tables are otherwise internal to the assembly.
    /// </para>
    /// <para>
    /// When <paramref name="compileBindings"/> is omitted, a legacy identity is derived from the plan's node plans
    /// (<see cref="NodeCompileInfo.Order"/> and join inputs), so <see cref="TryGetCompileInfo"/> keeps working.
    /// When <paramref name="planBindings"/> is omitted, the plan's own node table is used.
    /// </para>
    /// </remarks>
    /// <param name="entries">The top-level segments; omitted means an empty graph.</param>
    /// <param name="plan">The general plan; <see langword="null"/> keeps the PNFJ defaults.</param>
    /// <param name="compileBindings">The compile-identity table.</param>
    /// <param name="planBindings">The node-plan table.</param>
    /// <returns>The compiled graph.</returns>
    public static CompiledGraph Create(
        IEnumerable<CompileSegment>? entries = null,
        GraphPlan? plan = null,
        IReadOnlyDictionary<INodeComponent, NodeCompileInfo>? compileBindings = null,
        IReadOnlyDictionary<INodeComponent, NodePlan>? planBindings = null)
    {
        var graph = new CompiledGraph
        {
            CompileBindings = compileBindings ?? BuildCompileBindings(plan),
            Plan = plan,
            PlanBindings = planBindings ?? plan?.Bindings ?? EmptyPlanBindings(),
        };

        graph.Mode = plan?.Mode ?? GraphMode.Pnfj;
        graph.Capabilities = plan?.Capabilities ?? (
            GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint |
            GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches);

        if (entries is not null)
        {
            foreach (var entry in entries)
                graph.Entries.Add(entry);
        }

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
                bindings[nodePlan.Node] = NodeCompileInfo.Create(nodePlan.Order, -1, 0, inputs);
            }
        }

        return bindings;
    }

    private static IReadOnlyDictionary<INodeComponent, NodePlan> EmptyPlanBindings()
        => new Dictionary<INodeComponent, NodePlan>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

    // 计划在 PlanSegment 里归档；读回来后把它接回 CompileGraph，TryGetNodePlan 与检查点指纹才能工作。
    [OnDeserialized]
    internal void OnDeserialized(StreamingContext context)
    {
        if (Plan is null)
        {
            foreach (var entry in Entries)
            {
                if (entry is PlanSegment { Plan: { } plan })
                {
                    Plan = plan;
                    break;
                }
            }
        }

        if (Plan is { } graphPlan)
            PlanBindings = graphPlan.Bindings;
    }
}
