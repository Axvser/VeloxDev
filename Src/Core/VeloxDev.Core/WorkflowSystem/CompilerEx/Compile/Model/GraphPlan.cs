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
/// The default <see cref="IExecutionPlan"/> implementation produced by a plan compiler.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Nodes"/> is normalized to <see cref="NodePlan.Order"/> when the plan is constructed, so <see cref="Edges"/>
/// can reference nodes by their plan order and the executor can drive them deterministically.
/// </para>
/// <para>
/// <see cref="Diagnostics"/> is runtime-only and is not serialized with the graph. The graph's
/// <c>Mode</c> and <c>Capabilities</c> are serialized; the plan topology is reconstructed by the compiler.
/// </para>
/// </remarks>
public sealed partial class GraphPlan : IExecutionPlan, IEngineGraphPlan
{
    [VeloxProperty] private GraphMode _mode = GraphMode.Pnfj;
    [VeloxProperty] private GraphCapabilities _capabilities = GraphCapabilities.None;
    [VeloxProperty] private ObservableCollection<INodeComponent> _nodes = [];
    [VeloxProperty] private ObservableCollection<NodePlan> _nodePlans = [];
    [VeloxProperty] private ObservableCollection<PlanEdge> _edges = [];
    [VeloxProperty] private ObservableCollection<LoopRegion> _loops = [];

    private Dictionary<INodeComponent, NodePlan> _bindings;
    private readonly IReadOnlyList<PlanDiagnostic> _diagnostics;

    // 引擎图是派生结构，不是 [VeloxProperty]：不随计划归档；读回后由 OnDeserialized 重建，首次访问也能补建。
    private EngineGraph? _engineGraph;

    /// <summary>
    /// Creates an empty plan for the archive reader. The document fills the members; <see cref="OnDeserialized"/>
    /// then rebuilds the node lookup from <see cref="NodePlans"/>.
    /// </summary>
    public GraphPlan()
    {
        _bindings = new Dictionary<INodeComponent, NodePlan>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
        _diagnostics = new List<PlanDiagnostic>();
    }

    /// <summary>Creates a plan from node plans and edges.</summary>
    /// <param name="mode">The execution strategy.</param>
    /// <param name="capabilities">The features the executor may encounter.</param>
    /// <param name="nodePlans">The per-node plans; they are ordered by <see cref="NodePlan.Order"/>.</param>
    /// <param name="edges">The directed edges.</param>
    /// <param name="loops">The loop regions, empty for an acyclic plan.</param>
    /// <param name="diagnostics">Compile diagnostics, when any.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public GraphPlan(
        GraphMode mode,
        GraphCapabilities capabilities,
        IEnumerable<NodePlan> nodePlans,
        IEnumerable<PlanEdge> edges,
        IEnumerable<LoopRegion> loops,
        IEnumerable<PlanDiagnostic>? diagnostics = null)
    {
        if (nodePlans is null)
            throw new ArgumentNullException(nameof(nodePlans));
        if (edges is null)
            throw new ArgumentNullException(nameof(edges));
        if (loops is null)
            throw new ArgumentNullException(nameof(loops));

        _mode = mode;
        _capabilities = capabilities;

        var comparer = WorkflowReferenceEqualityComparer<INodeComponent>.Instance;

        var ordered = nodePlans.OrderBy(plan => plan.Order).ToList();
        _nodes = new ObservableCollection<INodeComponent>(ordered.Select(plan => plan.Node));
        _nodePlans = new ObservableCollection<NodePlan>(ordered);
        _bindings = new Dictionary<INodeComponent, NodePlan>(comparer);
        foreach (var plan in ordered)
            _bindings[plan.Node] = plan;

        _edges = new ObservableCollection<PlanEdge>(edges);
        _loops = new ObservableCollection<LoopRegion>(loops);
        _diagnostics = diagnostics?.ToList() ?? new List<PlanDiagnostic>();
    }

    // 归档读回来时只有成员数据，_bindings 必须按 NodePlans 重建，TryGetNodePlan 才继续成立。
    [OnDeserialized]
    internal void OnDeserialized(StreamingContext context)
    {
        _bindings = new Dictionary<INodeComponent, NodePlan>(
            WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        foreach (var plan in NodePlans)
        {
            if (plan?.Node is not null)
                _bindings[plan.Node] = plan;
        }

        // 归档只带计划数据，引擎图按同一拓扑重建；同一拓扑 ⇒ 同一组 id。
        _engineGraph = EngineGraphCompiler.BuildCore(this);
    }

    /// <summary>Diagnostics produced while the plan was built; never <see langword="null"/>.</summary>
    public IReadOnlyList<PlanDiagnostic> Diagnostics => _diagnostics;

    /// <summary>The immutable engine topology derived from this plan.</summary>
    EngineGraph IEngineGraphPlan.EngineGraph => _engineGraph ??= EngineGraphCompiler.BuildCore(this);

    // 生成器挂好引擎图后由编译器/发射器写入；只在本程序集内使用。
    internal EngineGraph? EngineGraphOrNull => _engineGraph;

    internal void AttachEngineGraph(EngineGraph engineGraph) => _engineGraph = engineGraph;

    /// <summary>Reads the plan entry for <paramref name="node"/>.</summary>
    /// <param name="node">A node of this plan.</param>
    /// <param name="plan">The node's plan, when present.</param>
    /// <returns><see langword="true"/> when the node has a plan entry.</returns>
    public bool TryGetNodePlan(INodeComponent node, out NodePlan? plan)
    {
        if (node is null)
        {
            plan = null;
            return false;
        }

        return _bindings.TryGetValue(node, out plan);
    }

    // CompiledGraph 建默认 PlanBindings 时复用它，避免两处表各自维护。
    internal IReadOnlyDictionary<INodeComponent, NodePlan> Bindings => _bindings;

    IReadOnlyList<INodeComponent> IExecutionPlan.Nodes => Nodes;
    IReadOnlyList<PlanEdge> IExecutionPlan.Edges => Edges;
    IReadOnlyList<LoopRegion> IExecutionPlan.Loops => Loops;
}
