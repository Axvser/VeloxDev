using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow;

/// <summary>
/// The Agent's compiled-plan projection must describe a plan segment instead of falling through to a type name.
/// The projection method is static and private; reflection keeps the test on the exact production code path.
/// </summary>
[TestClass]
public class PlanSegmentProjectionTests
{
    [TestMethod]
    public void PlanSegment_IsProjectedToAgent()
    {
        var a = new ProjectionNode("a");
        var b = new ProjectionNode("b");
        var edge = new PlanEdge(0, "a->b#0", a, b);
        var plan = new GraphPlan(
            GraphMode.Dag,
            GraphCapabilities.ForkJoin,
            new[]
            {
                new NodePlan(b, 1, inputNodes: new INodeComponent[] { a }, incoming: new[] { edge }, isSink: true),
                new NodePlan(a, 0, outgoing: new[] { edge }),
            },
            new[] { edge },
            Array.Empty<LoopRegion>());

        var entries = new VeloxJsonArray();
        AppendEntry(entries, new PlanSegment { Plan = plan }, 0);
        var json = entries.ToJson();

        StringAssert.Contains(json, "\"type\":\"Plan\"");
        StringAssert.Contains(json, "\"mode\":\"Dag\"");
        StringAssert.Contains(json, "\"from\":\"ProjectionNode\"");
        StringAssert.Contains(json, "\"to\":\"ProjectionNode\"");
        StringAssert.Contains(json, "\"backEdge\":false");
    }

    [TestMethod]
    public void PlanSegment_ProjectsItsLoopRegions()
    {
        var a = new ProjectionNode("a");
        var b = new ProjectionNode("b");
        var forward = new PlanEdge(0, "a->b#0", a, b);
        var back = new PlanEdge(1, "b->a#0", b, a, isBackEdge: true, loopRegionId: 0);
        var loop = new LoopRegion(
            0, a, new INodeComponent[] { a, b }, new[] { back },
            maxIterations: 7, policy: LoopPolicyKind.FixedCount);
        var plan = new GraphPlan(
            GraphMode.Cyclic,
            GraphCapabilities.LoopRegions | GraphCapabilities.Tokens,
            new[]
            {
                new NodePlan(a, 0, incoming: new[] { back }, outgoing: new[] { forward },
                    sccId: 0, isLoopHeader: true, loopDepth: 1),
                new NodePlan(b, 1, inputNodes: new INodeComponent[] { a }, incoming: new[] { forward },
                    outgoing: new[] { back }, sccId: 0, loopDepth: 1, isSink: true),
            },
            new[] { forward, back },
            new[] { loop });

        var entries = new VeloxJsonArray();
        AppendEntry(entries, new PlanSegment { Plan = plan }, 0);
        var json = entries.ToJson();

        StringAssert.Contains(json, "\"mode\":\"Cyclic\"");
        StringAssert.Contains(json, "\"backEdge\":true");
        StringAssert.Contains(json, "\"maxIterations\":7");
        StringAssert.Contains(json, "\"policy\":\"FixedCount\"");
    }

    [TestMethod]
    public void UnknownSegment_IsRejectedInsteadOfSilentlyNamed()
    {
        var entries = new VeloxJsonArray();

        var exception = Assert.ThrowsExactly<TargetInvocationException>(
            () => AppendEntry(entries, new UnknownSegment(), 0));

        Assert.IsInstanceOfType<NotSupportedException>(exception.InnerException);
    }

    private static void AppendEntry(VeloxJsonArray entries, CompileSegment entry, int depth)
    {
        var method = typeof(WorkflowAgentToolkit).GetMethod(
            "AppendEntry",
            BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: new[] { typeof(VeloxJsonArray), typeof(CompileSegment), typeof(int) },
            modifiers: null);

        Assert.IsNotNull(method, "the Agent projection must keep a single AppendEntry(segment) method");
        method!.Invoke(null, new object[] { entries, entry, depth });
    }

    private sealed class UnknownSegment : CompileSegment
    {
    }

    // 计划投影只读节点的类型名；这里实现 INodeComponent 的最小可构造版本，不参与运行。
    private sealed class ProjectionNode : INodeComponent
    {
        public ProjectionNode(string name) => Name = name;

        public string Name { get; }

        public ITreeComponent? Parent { get; set; }

        public Anchor Anchor { get; set; } = new();

        public Size Size { get; set; } = new();

        public ObservableCollection<ISlotComponent> Slots { get; set; } = [];

        public IVeloxCommand MoveCommand => throw new NotSupportedException();

        public IVeloxCommand SetAnchorCommand => throw new NotSupportedException();

        public IVeloxCommand SetSizeCommand => throw new NotSupportedException();

        public IVeloxCommand CreateSlotCommand => throw new NotSupportedException();

        public IVeloxCommand DeleteCommand => throw new NotSupportedException();

        public IVeloxCommand ReceiveCommand => throw new NotSupportedException();

        public IVeloxCommand BroadcastCommand => throw new NotSupportedException();

        public IVeloxCommand ReverseBroadcastCommand => throw new NotSupportedException();

        public IVeloxCommand CloseCommand => throw new NotSupportedException();

        public event PropertyChangingEventHandler? PropertyChanging;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void InitializeWorkflow() { }

        public void OnPropertyChanging(string propertyName)
            => PropertyChanging?.Invoke(this, new PropertyChangingEventArgs(propertyName));

        public void OnPropertyChanged(string propertyName)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public INodeHelper GetHelper() => throw new NotSupportedException();

        public void SetHelper(INodeHelper helper) { }

        public override string ToString() => Name;
    }
}
