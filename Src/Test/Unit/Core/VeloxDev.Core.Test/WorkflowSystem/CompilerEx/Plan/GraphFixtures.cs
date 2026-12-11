using System.Collections.Generic;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

// F1–F13 夹具目录：全部手工接线到探针节点。每个夹具保留原始槽边，
// 供「不静默截断」属性把可达集合与编译产物对照。
internal sealed class GraphSpec
{
    public GraphSpec(
        string name,
        ProbeNodeBase start,
        IReadOnlyList<ProbeNodeBase> nodes,
        IReadOnlyList<(ProbeNodeBase From, ProbeNodeBase To)> edges)
    {
        Name = name;
        Start = start;
        Nodes = nodes;
        Edges = edges;
    }

    public string Name { get; }

    public ProbeNodeBase Start { get; }

    public IReadOnlyList<ProbeNodeBase> Nodes { get; }

    public IReadOnlyList<(ProbeNodeBase From, ProbeNodeBase To)> Edges { get; }
}

internal static class GraphFixtures
{
    private sealed class Builder
    {
        private readonly List<ProbeNodeBase> _nodes = [];
        private readonly List<(ProbeNodeBase, ProbeNodeBase)> _edges = [];

        public T Add<T>(T node) where T : ProbeNodeBase
        {
            _nodes.Add(node);
            return node;
        }

        public void Link(ProbeNodeBase from, ProbeNodeBase to)
        {
            ProbeGraph.Wire(from, to);
            _edges.Add((from, to));
        }

        public GraphSpec Build(string name, ProbeNodeBase start)
            => new(name, start, _nodes, _edges);
    }

    public static GraphSpec Linear()
    {
        var b = new Builder();
        var a = b.Add(new ProbeNode("a"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        b.Link(a, c);
        b.Link(c, d);
        return b.Build("Linear", a);
    }

    // F1
    public static GraphSpec Diamond()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var j = b.Add(new ProbeNode("j"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, j);
        b.Link(bb, j);
        return b.Build("Diamond", s);
    }

    // F2
    public static GraphSpec NestedAfterJoin()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var j = b.Add(new ProbeNode("j"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        var k = b.Add(new ProbeNode("k"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, j);
        b.Link(bb, j);
        b.Link(j, c);
        b.Link(j, d);
        b.Link(c, k);
        b.Link(d, k);
        return b.Build("NestedAfterJoin", s);
    }

    // F3
    public static GraphSpec NestedBypass()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        var e = b.Add(new ProbeNode("e"));
        var f = b.Add(new ProbeNode("f"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, c);
        b.Link(bb, d);
        b.Link(c, e);
        b.Link(d, e);
        b.Link(c, f);
        b.Link(e, f);
        return b.Build("NestedBypass", s);
    }

    // 真正的 SP 嵌套旁路：旁路边绕过的只是汇合点的尾巴。
    // a/b → c 串联，再与 s→d 的旁路并联，最后经 d 到汇。
    public static GraphSpec SpNestedBypass()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, c);
        b.Link(bb, c);
        b.Link(c, d);
        b.Link(s, d);
        return b.Build("SpNestedBypass", s);
    }

    // 菱形汇合点之后又有一条从起点直达的旁路：共享汇合点，仍是 SP。
    public static GraphSpec SharedJoin()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var j = b.Add(new ProbeNode("j"));
        var k = b.Add(new ProbeNode("k"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, j);
        b.Link(bb, j);
        b.Link(j, k);
        b.Link(s, k);
        return b.Build("SharedJoin", s);
    }

    // F4
    public static GraphSpec Wheatstone()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var t = b.Add(new ProbeNode("t"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, c);
        b.Link(c, bb);
        b.Link(a, t);
        b.Link(bb, t);
        return b.Build("Wheatstone", s);
    }

    // F5
    public static GraphSpec CrossEdge()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        var e = b.Add(new ProbeNode("e"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, c);
        b.Link(bb, d);
        b.Link(a, d);
        b.Link(c, e);
        b.Link(d, e);
        return b.Build("CrossEdge", s);
    }

    // F6: B has an independent producer C, which is unreachable from the entry A (the pre-fix walk stopped at B).
    public static GraphSpec Cycle()
    {
        var b = new Builder();
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        b.Link(a, bb);
        b.Link(bb, a);
        b.Link(c, bb);
        return b.Build("Cycle", a);
    }

    // F7
    public static GraphSpec SelfLoop()
    {
        var b = new Builder();
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        b.Link(a, a);
        b.Link(a, bb);
        return b.Build("SelfLoop", a);
    }

    // F8: two independent roots.
    public static IReadOnlyList<GraphSpec> Disconnected()
    {
        var first = new Builder();
        var e1 = first.Add(new ProbeNode("e1"));
        var a = first.Add(new ProbeNode("a"));
        var b = first.Add(new ProbeNode("b"));
        first.Link(e1, a);
        first.Link(a, b);

        var second = new Builder();
        var e2 = second.Add(new ProbeNode("e2"));
        var c = second.Add(new ProbeNode("c"));
        var d = second.Add(new ProbeNode("d"));
        second.Link(e2, c);
        second.Link(c, d);

        return [first.Build("Disconnected.E1", e1), second.Build("Disconnected.E2", e2)];
    }

    // F9: router with two options that reconverge.
    public static GraphSpec BranchReconvergence()
    {
        var b = new Builder();
        var router = b.Add(new RouterNode("s") { CompileMode = RouterCompileMode.Dynamic });
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var j = b.Add(new ProbeNode("j"));
        router.RouteTable["K1"] = [a];
        router.RouteTable["K2"] = [bb];
        b.Link(router, a);
        b.Link(router, bb);
        b.Link(a, j);
        b.Link(bb, j);
        return b.Build("BranchReconvergence", router);
    }

    // F10
    public static GraphSpec FanOutThree()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var j = b.Add(new ProbeNode("j"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(s, c);
        b.Link(a, j);
        b.Link(bb, j);
        b.Link(c, j);
        return b.Build("FanOutThree", s);
    }

    // F11
    public static GraphSpec ConditionalActivation()
    {
        var b = new Builder();
        var router = b.Add(new RouterNode("s") { CompileMode = RouterCompileMode.Dynamic });
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        var e = b.Add(new ProbeNode("e"));
        var f = b.Add(new ProbeNode("f"));
        router.RouteTable["K1"] = [a];
        router.RouteTable["K2"] = [bb];
        b.Link(router, a);
        b.Link(router, bb);
        b.Link(a, c);
        b.Link(bb, d);
        b.Link(c, e);
        b.Link(d, e);
        b.Link(e, f);
        return b.Build("ConditionalActivation", router);
    }

    // F12: structurally identical to the diamond; the join policy is a plan concern (Part 4).
    public static GraphSpec WaitAny()
    {
        var spec = Diamond();
        return new GraphSpec("WaitAny", spec.Start, spec.Nodes, spec.Edges);
    }

    // F13
    public static GraphSpec TerminatingLoop()
    {
        var b = new Builder();
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        b.Link(a, bb);
        b.Link(bb, a);
        return b.Build("TerminatingLoop", a);
    }

    // 外层循环的 header 在外，内层循环在它体内。两个 header 各自只有一条回边；
    // afterInner 是两个循环共享的返回路径，每个外层轮次只应经过它一次。
    public static GraphSpec NestedLoops()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var outerHead = b.Add(new ProbeNode("outerHead"));
        var mid = b.Add(new ProbeNode("mid"));
        var innerHead = b.Add(new ProbeNode("innerHead"));
        var innerBody = b.Add(new ProbeNode("innerBody"));
        var afterInner = b.Add(new ProbeNode("afterInner"));
        var outNode = b.Add(new ProbeNode("out"));
        b.Link(s, outerHead);
        b.Link(outerHead, mid);
        b.Link(mid, innerHead);
        b.Link(innerHead, innerBody);
        b.Link(innerBody, innerHead);
        b.Link(innerBody, afterInner);
        b.Link(afterInner, outerHead);
        b.Link(afterInner, outNode);
        return b.Build("NestedLoops", s);
    }

    // 内层 header 是路由器：两条条件边只活一条，汇合点 join 同时承接两条分支并送回 header。
    public static GraphSpec NestedLoopsWithJoin()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var outerHead = b.Add(new ProbeNode("outerHead"));
        var router = b.Add(new RouterNode("router") { CompileMode = RouterCompileMode.Dynamic, Selection = "K1" });
        var x = b.Add(new ProbeNode("x"));
        var y = b.Add(new ProbeNode("y"));
        var join = b.Add(new ProbeNode("join"));
        var afterInner = b.Add(new ProbeNode("afterInner"));
        var outNode = b.Add(new ProbeNode("out"));
        router.RouteTable["K1"] = [x];
        router.RouteTable["K2"] = [y];
        b.Link(s, outerHead);
        b.Link(outerHead, router);
        b.Link(router, x);
        b.Link(router, y);
        b.Link(x, join);
        b.Link(y, join);
        b.Link(join, router);
        b.Link(join, afterInner);
        b.Link(afterInner, outerHead);
        b.Link(afterInner, outNode);
        return b.Build("NestedLoopsWithJoin", s);
    }

    // 一个 SCC 里两个支配 header：内层 d 的环体 {b,d} 完全含于外层 c 的环体 {b,c,d}，另有成员 a
    // 不被任何自然环覆盖。有支配回边但环体并集不等于分量 ⇒ 多入口区域（entry c 含 entry d）。
    public static GraphSpec MultiEntryNested()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        var c = b.Add(new ProbeNode("c"));
        var d = b.Add(new ProbeNode("d"));
        b.Link(s, a);
        b.Link(s, c);
        b.Link(a, c);
        b.Link(bb, d);
        b.Link(c, a);
        b.Link(c, d);
        b.Link(d, a);
        b.Link(d, bb);
        b.Link(d, c);
        return b.Build("MultiEntryNested", s);
    }

    // 同一个环分量有两个外部入口：a、b 互不支配，回边集合为空，是不可约核心（环簇）。
    public static GraphSpec IrreducibleScc()
    {
        var b = new Builder();
        var s = b.Add(new ProbeNode("s"));
        var a = b.Add(new ProbeNode("a"));
        var bb = b.Add(new ProbeNode("b"));
        b.Link(s, a);
        b.Link(s, bb);
        b.Link(a, bb);
        b.Link(bb, a);
        return b.Build("IrreducibleScc", s);
    }

    public static IReadOnlyList<GraphSpec> All()
    {
        var specs = new List<GraphSpec>
        {
            Diamond(), NestedAfterJoin(), NestedBypass(), SpNestedBypass(), Wheatstone(), CrossEdge(),
            Cycle(), SelfLoop(), BranchReconvergence(), FanOutThree(),
            ConditionalActivation(), WaitAny(), TerminatingLoop(),
        };
        specs.AddRange(Disconnected());
        return specs;
    }

    public static GraphAnalysis Analyze(GraphSpec spec)
    {
        var topology = GraphTopologyBuilder.Instance
            .BuildAsync(spec.Start, default)
            .GetAwaiter()
            .GetResult();
        return GraphAnalyzer.Analyze(topology);
    }

    // 从起点沿原始槽边可达的节点与边（不经过 CompileValidateEdge；夹具没有 AccessGate）。
    public static (HashSet<INodeComponent> Nodes, HashSet<(INodeComponent, INodeComponent)> Edges) Reachable(GraphSpec spec)
    {
        var comparer = VeloxDev.WorkflowSystem.StandardEx.WorkflowReferenceEqualityComparer<INodeComponent>.Instance;
        var nodes = new HashSet<INodeComponent>(comparer) { spec.Start };
        var edges = new HashSet<(INodeComponent, INodeComponent)>();
        var queue = new Queue<INodeComponent>();
        queue.Enqueue(spec.Start);

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var (from, to) in spec.Edges)
            {
                if (!ReferenceEquals(from, node)) continue;
                edges.Add((from, to));
                if (nodes.Add(to)) queue.Enqueue(to);
            }
        }

        return (nodes, edges);
    }

    public static IEnumerable<INodeComponent> CompiledNodes(CompiledGraph graph)
    {
        foreach (var entry in graph.Entries)
            foreach (var node in SegmentNodes(entry))
                yield return node;
    }

    private static IEnumerable<INodeComponent> SegmentNodes(CompileSegment entry)
    {
        switch (entry)
        {
            case ChainSegment chain:
                foreach (var node in chain.Nodes) yield return node;
                break;
            case BranchSegment branch:
                if (branch.Router is not null) yield return branch.Router;
                foreach (var option in branch.Options)
                    if (option.Graph is not null)
                        foreach (var node in CompiledNodes(option.Graph)) yield return node;
                break;
            case ParallelSegment parallel:
                foreach (var sub in parallel.Branches)
                    foreach (var node in CompiledNodes(sub)) yield return node;
                break;
            case PlanSegment plan when plan.Plan is not null:
                foreach (var node in plan.Plan.Nodes) yield return node;
                break;
        }
    }
}
