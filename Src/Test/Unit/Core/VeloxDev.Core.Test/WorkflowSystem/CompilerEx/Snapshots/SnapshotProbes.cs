using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Snapshots;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Snapshots;

// 快照测试用的最小可归档组件：手写 INodeComponent（生成器会为组件接口的实现类别自动发读写器），
// 再配一个 [Archivable] 的 helper。节点状态只有一个 Tag，便于断言「拓扑无关状态」确实往返。
// 槽/链接/树直接用 Core 自带的默认实现 —— 它们同样由生成器产出了读写器。

/// <summary>A minimal archivable node whose custom state is <see cref="Tag"/>.</summary>
public class SnapshotNode : INodeComponent, IRuntimeIdentifiable
{
    private INodeHelper helper = new SnapshotNodeHelper();

    /// <summary>Creates a node and installs its default helper.</summary>
    public SnapshotNode() : this(fromFactory: false)
    {
    }

    /// <summary>Creates a node, optionally marking it as supplied by a custom factory.</summary>
    /// <param name="fromFactory">Whether a custom factory supplied this instance.</param>
    public SnapshotNode(bool fromFactory)
    {
        FromFactory = fromFactory;
        helper.Install(this);
    }

    /// <summary>Custom node state; the only member a physical snapshot needs to preserve.</summary>
    public string? Tag { get; set; }

    /// <summary>Whether a custom factory produced this instance; never serialized.</summary>
    public bool FromFactory { get; private set; }

    /// <summary>Marks this instance as supplied by a custom factory.</summary>
    public void MarkFromFactory() => FromFactory = true;

    /// <inheritdoc />
    public string RuntimeId { get; } = Guid.NewGuid().ToString("N");

    /// <inheritdoc />
    public ITreeComponent? Parent { get; set; }

    /// <inheritdoc />
    public Anchor Anchor { get; set; } = new();

    /// <inheritdoc />
    public Size Size { get; set; } = new();

    /// <inheritdoc />
    public ObservableCollection<ISlotComponent> Slots { get; set; } = [];

    /// <inheritdoc />
    public IVeloxCommand MoveCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand SetAnchorCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand SetSizeCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand CreateSlotCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand DeleteCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand ReceiveCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand BroadcastCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand ReverseBroadcastCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public IVeloxCommand CloseCommand { get; } = new TestCommand();

    /// <inheritdoc />
    public event PropertyChangingEventHandler? PropertyChanging;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public void InitializeWorkflow() { }

    /// <inheritdoc />
    public void OnPropertyChanging(string propertyName) => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));

    /// <inheritdoc />
    public void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <inheritdoc />
    public INodeHelper GetHelper() => helper;

    /// <inheritdoc />
    public void SetHelper(INodeHelper helper)
    {
        if (ReferenceEquals(this.helper, helper)) return;
        this.helper.Uninstall(this);
        this.helper = helper;
        helper.Install(this);
    }

    /// <inheritdoc />
    public override string ToString() => Tag ?? RuntimeId;
}

/// <summary>
/// The node helper the engine drives. It records how often it ran and can be marked by a DI override; neither the
/// counter nor the marker is serialized.
/// </summary>
[Archivable]
public sealed class SnapshotNodeHelper : NodeHelper<SnapshotNode>
{
    private Func<SnapshotNode, ITaskContext, object?>? handler;

    /// <summary>How many times this helper drove its node; reset when a fresh helper is restored.</summary>
    public int ReceiveCount { get; private set; }

    /// <summary>A marker a DI override can set; not part of any node snapshot.</summary>
    public string Marker { get; set; } = "default";

    /// <summary>Sets the node-body behavior a test wants.</summary>
    /// <param name="value">The behavior.</param>
    public void SetHandler(Func<SnapshotNode, ITaskContext, object?>? value) => handler = value;

    /// <summary>Marks this helper as supplied by a specific source.</summary>
    /// <param name="marker">The marker.</param>
    /// <returns>This helper.</returns>
    public SnapshotNodeHelper WithMarker(string marker)
    {
        Marker = marker;
        return this;
    }

    /// <inheritdoc />
    public override Task<object?> ReceiveAsync(ITaskContext context, CancellationToken ct)
    {
        ReceiveCount++;
        var node = Component;
        if (node is null) return Task.FromResult<object?>(null);
        return Task.FromResult(handler is { } invoke ? invoke(node, context) : node.Tag);
    }
}

/// <summary>A minimal IServiceProvider used to prove the factory prefers a configured helper.</summary>
internal sealed class MapServiceProvider : IServiceProvider
{
    private readonly Dictionary<Type, Func<object>> factories = [];

    public void Register<T>(Func<T> factory) where T : class => factories[typeof(T)] = factory;

    public object? GetService(Type serviceType)
        => factories.TryGetValue(serviceType, out var factory) ? factory() : null;
}

/// <summary>Wraps the default factory, marks every node it creates, and counts creations.</summary>
internal sealed class MarkingComponentFactory : IComponentFactory
{
    private readonly IComponentFactory inner = new DefaultComponentFactory();

    public int NodeCreations { get; private set; }

    public bool CanCreate(string typeKey) => inner.CanCreate(typeKey);

    public INodeComponent CreateNode(string typeKey)
    {
        var node = inner.CreateNode(typeKey);
        NodeCreations++;
        if (node is SnapshotNode snapshotNode) snapshotNode.MarkFromFactory();
        return node;
    }

    public ISlotComponent CreateSlot(string typeKey) => inner.CreateSlot(typeKey);

    public ILinkComponent CreateLink(string typeKey) => inner.CreateLink(typeKey);

    public ITreeComponent CreateTree(string typeKey) => inner.CreateTree(typeKey);

    public INodeHelper? CreateNodeHelper(INodeComponent node, string? helperTypeKey)
        => inner.CreateNodeHelper(node, helperTypeKey);

    public ISlotHelper? CreateSlotHelper(ISlotComponent slot, string? helperTypeKey)
        => inner.CreateSlotHelper(slot, helperTypeKey);

    public ILinkHelper? CreateLinkHelper(ILinkComponent link, string? helperTypeKey)
        => inner.CreateLinkHelper(link, helperTypeKey);

    public ITreeHelper? CreateTreeHelper(ITreeComponent tree, string? helperTypeKey)
        => inner.CreateTreeHelper(tree, helperTypeKey);
}

/// <summary>Builds small hand-wired plans and diagrams for the snapshot tests.</summary>
internal static class SnapshotProbeGraph
{
    /// <summary>A two-node linear graph with one slot-bound edge.</summary>
    public static (CompiledGraph Graph, SnapshotNode First, SnapshotNode Second, SlotDefaultViewModel Output, SlotDefaultViewModel Input)
        Linear(string firstTag = "a", string secondTag = "b")
    {
        var first = new SnapshotNode { Tag = firstTag };
        var second = new SnapshotNode { Tag = secondTag };

        var output = new SlotDefaultViewModel { Parent = first, Channel = SlotChannel.OneSource };
        var input = new SlotDefaultViewModel { Parent = second, Channel = SlotChannel.OneTarget };
        first.Slots.Add(output);
        second.Slots.Add(input);
        output.Targets.Add(input);
        input.Sources.Add(output);

        return (GraphOf(
            [first, second],
            [new PlanEdge(0, "a->b#0", first, second, output, input)],
            [first], [second]), first, second, output, input);
    }

    /// <summary>A two-node cycle with both directions slot-bound.</summary>
    public static (CompiledGraph Graph, SnapshotNode First, SnapshotNode Second)
        Cycle()
    {
        var first = new SnapshotNode { Tag = "a" };
        var second = new SnapshotNode { Tag = "b" };

        var firstOut = new SlotDefaultViewModel { Parent = first, Channel = SlotChannel.OneSource };
        var secondIn = new SlotDefaultViewModel { Parent = second, Channel = SlotChannel.OneTarget };
        var secondOut = new SlotDefaultViewModel { Parent = second, Channel = SlotChannel.OneSource };
        var firstIn = new SlotDefaultViewModel { Parent = first, Channel = SlotChannel.OneTarget };
        first.Slots.Add(firstOut);
        first.Slots.Add(firstIn);
        second.Slots.Add(secondIn);
        second.Slots.Add(secondOut);
        firstOut.Targets.Add(secondIn);
        secondIn.Sources.Add(firstOut);
        secondOut.Targets.Add(firstIn);
        firstIn.Sources.Add(secondOut);

        var edges = new[]
        {
            new PlanEdge(0, "a->b#0", first, second, firstOut, secondIn),
            new PlanEdge(1, "b->a#0", second, first, secondOut, firstIn),
        };

        return (GraphOf([first, second], edges, [first], [second], GraphMode.Cyclic), first, second);
    }

    /// <summary>Builds a plan from nodes and edges and compiles it.</summary>
    public static CompiledGraph GraphOf(
        IReadOnlyList<SnapshotNode> nodes,
        IReadOnlyList<PlanEdge> edges,
        IReadOnlyList<SnapshotNode> inputs,
        IReadOnlyList<SnapshotNode> sinks,
        GraphMode mode = GraphMode.Dag)
    {
        var nodePlans = new List<NodePlan>(nodes.Count);
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var incoming = new List<PlanEdge>();
            var outgoing = new List<PlanEdge>();
            foreach (var edge in edges)
            {
                if (ReferenceEquals(edge.Sender, node)) outgoing.Add(edge);
                if (ReferenceEquals(edge.Receiver, node)) incoming.Add(edge);
            }

            nodePlans.Add(new NodePlan(
                node,
                i,
                inputs.Contains(node) ? incoming.ConvertAll(edge => (INodeComponent)edge.Sender) : null,
                incoming,
                outgoing,
                JoinPolicyKind.Single,
                activation: null,
                isSink: sinks.Contains(node)));
        }

        var plan = new GraphPlan(
            mode,
            GraphCapabilities.ForkJoin | GraphCapabilities.Checkpoint | GraphCapabilities.Redirect | GraphCapabilities.ParallelBranches,
            nodePlans,
            edges,
            []);

        return CompiledGraph.Create(plan);
    }

    /// <summary>Wraps the graph's two nodes in a tree with one link.</summary>
    public static TreeDefaultViewModel TreeWith(
        CompiledGraph graph,
        SnapshotNode first,
        SnapshotNode second,
        SlotDefaultViewModel output,
        SlotDefaultViewModel input)
    {
        var tree = new TreeDefaultViewModel();
        tree.Nodes.Add(first);
        tree.Nodes.Add(second);
        first.Parent = tree;
        second.Parent = tree;

        var link = new LinkDefaultViewModel { Sender = output, Receiver = input, IsVisible = true };
        tree.Links.Add(link);
        tree.LinksMap[output] = new Dictionary<ISlotComponent, ILinkComponent> { [input] = link };
        output.Targets.Add(input);
        input.Sources.Add(output);

        tree.Layout.OriginSize = new Size(1280, 720);
        tree.Layout.NegativeOffset = new Offset(12, 24);
        tree.Layout.Scale = new Scale(1, 1);

        return tree;
    }
}
