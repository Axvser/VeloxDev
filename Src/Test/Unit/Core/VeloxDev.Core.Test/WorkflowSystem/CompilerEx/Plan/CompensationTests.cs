using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 2/4: the per-node compensator. A redirect reset, a run failure and a cancellation undo the still-standing
/// effects in reverse registration order, through <see cref="ICompensator"/> (component first, helper second), and a
/// post-compensation checkpoint lets a resume re-drive only the nodes whose effects were undone.
/// </summary>
[TestClass]
public class CompensationTests
{
    private sealed class CompensableRedirectNode : RedirectableNode, ICompensator
    {
        public CompensableRedirectNode(string? name = null) : base(name) { }

        public List<CompensationContext> Compensations { get; } = [];

        public Func<CompensationContext, CancellationToken, Task>? OnCompensate { get; set; }

        public async Task CompensateAsync(CompensationContext context, CancellationToken cancellationToken)
        {
            Compensations.Add(context);
            if (OnCompensate is { } handler) await handler(context, cancellationToken).ConfigureAwait(false);
        }
    }

    private static GraphSpec Chain(string name, params ProbeNodeBase[] nodes)
    {
        var edges = new List<(ProbeNodeBase From, ProbeNodeBase To)>();
        for (var i = 0; i < nodes.Length - 1; i++)
        {
            ProbeGraph.Wire(nodes[i], nodes[i + 1]);
            edges.Add((nodes[i], nodes[i + 1]));
        }

        return new GraphSpec(name, nodes[0], nodes, edges);
    }

    private static CompensableNode Node(string name) => new(name) { Handler = (_, _) => name };

    // ── 重定向补偿 ────────────────────────────────────────────────────────

    // s → a → b → c → d，d 在第一趟报错并回退到 b。b、c 在重置锥里，按登记逆序补偿；s、a 是保留前缀。
    private static (GraphSpec Spec, CompensableNode S, CompensableNode A, CompensableNode B, CompensableNode C, RedirectableNode D)
        RedirectChain()
    {
        var s = Node("s");
        var a = Node("a");
        var b = Node("b");
        var c = Node("c");
        var d = new RedirectableNode("d") { Handler = (_, _) => "D" };
        d.Resolve = ctx => ctx.Attempt == 1 ? b : null;
        d.Handler = (ctx, _) =>
        {
            if (ctx is IRuntimeContext runtime && runtime.Attempt == 1) ((IRunLog)runtime).Error("retry");
            return "D";
        };

        return (Chain("RedirectComp", s, a, b, c, d), s, a, b, c, d);
    }

    [TestMethod]
    public async Task Redirect_CompensatesResetSubtree_InReverseCompletionOrder()
    {
        var f = RedirectChain();
        var order = new List<string>();
        f.B.OnCompensate = (_, _) => { order.Add("b"); return Task.CompletedTask; };
        f.C.OnCompensate = (_, _) => { order.Add("c"); return Task.CompletedTask; };

        var graph = PlanRuntimeHarness.Compile(f.Spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(2, f.D.Calls, "the failing node re-ran after the redirect");
        CollectionAssert.AreEqual(new[] { "c", "b" }, order,
            $"the reset subtree is compensated in reverse registration order; got: {string.Join(", ", order)}");
    }

    [TestMethod]
    public async Task Redirect_UpstreamPreservedNode_IsNotCompensated()
    {
        var f = RedirectChain();
        var graph = PlanRuntimeHarness.Compile(f.Spec, GraphMode.Dag);

        await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.IsEmpty(f.S.Compensations, "s is before the redirect target and its effect still stands");
        Assert.IsEmpty(f.A.Compensations, "a is before the redirect target and its effect still stands");
        Assert.HasCount(1, f.B.Compensations);
        Assert.HasCount(1, f.C.Compensations);
    }

    [TestMethod]
    public async Task Redirect_CompensatesBeforeEpochIncrement_AndOutputIsAvailable()
    {
        var f = RedirectChain();
        var epoch = -1;
        object? output = null;
        f.C.OnCompensate = (ctx, _) =>
        {
            epoch = ctx.Record.PassEpoch;
            output = ctx.Record.Output;
            return Task.CompletedTask;
        };

        var graph = PlanRuntimeHarness.Compile(f.Spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(2, context.Attempt, "the redirect moved the run to epoch 2");
        Assert.AreEqual(1, epoch, "compensation runs before Attempt++");
        Assert.AreEqual("c", output, "the output is still readable when the compensator runs");
    }

    // ── 区域重开 ─────────────────────────────────────────────────────────

    [TestMethod]
    public async Task RegionRestart_CompensatesEveryPriorEffectOnce()
    {
        var a = new CompensableRedirectNode("a");
        var b = Node("b");
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);

        var order = new List<string>();
        a.OnCompensate = (_, _) => { order.Add("a"); return Task.CompletedTask; };
        b.OnCompensate = (_, _) => { order.Add("b"); return Task.CompletedTask; };

        var drives = 0;
        a.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 2) ((IRunLog)ctx).Error("restart the region");
            return "A" + drives;
        };
        a.Resolve = ctx => drives == 2 ? b : null;

        var spec = new GraphSpec("RegionRestart", a, [a, b], [(a, b), (b, a)]);
        var options = new WorkflowCompileOptions
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(2, LoopPolicyKind.FixedCount),
        };
        var graph = PlanRuntimeHarness.Compile(spec, options);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        CollectionAssert.AreEqual(new[] { "b", "a" }, order,
            $"the restarted region compensates its prior effects in reverse order; got: {string.Join(", ", order)}");
        Assert.HasCount(1, a.Compensations, "the header was compensated once, not again after its re-drive");
        Assert.HasCount(1, b.Compensations);
    }

    [TestMethod]
    public async Task ClusterReset_CompensatesEveryPriorEffectOnce()
    {
        // 不可约簇：后跑的成员失败并重定向 ⇒ 整簇重开，先前完成的成员效果各补偿一次。
        var s = Node("s");
        var a = Node("a");
        var b = new CompensableRedirectNode("b");
        ProbeGraph.Wire(s, a);
        ProbeGraph.Wire(s, b);
        ProbeGraph.Wire(a, b);
        ProbeGraph.Wire(b, a);

        var order = new List<string>();
        a.OnCompensate = (_, _) => { order.Add("a"); return Task.CompletedTask; };
        b.OnCompensate = (_, _) => { order.Add("b"); return Task.CompletedTask; };

        var drives = 0;
        b.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("restart the cluster");
            return "B";
        };
        b.Resolve = _ => drives == 1 ? a : null;

        var spec = new GraphSpec("ClusterReset", s, [s, a, b], [(s, a), (s, b), (a, b), (b, a)]);
        var options = new WorkflowCompileOptions
        {
            RequestedMode = GraphMode.Cyclic,
            LoopPolicyResolver = _ => new LoopPolicyOptions(1, LoopPolicyKind.FixedCount),
        };
        var graph = PlanRuntimeHarness.Compile(spec, options);
        Assert.IsTrue(PlanRuntimeHarness.PlanOf(graph).Loops.Any(region => region.Kind != LoopRegionKind.Natural),
            "precondition: a coarse cluster region");

        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Completed, context.Outcome);
        Assert.HasCount(1, a.Compensations, "a previously completed member of the cluster was compensated once");
        Assert.AreEqual("a", order[0], "got: " + string.Join(", ", order));
    }

    // ── 失败 / 取消 ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task RunFailure_CompensatesAllUnhandledRecords_ReverseOrder()
    {
        var s = Node("s");
        var a = Node("a");
        var b = new CompensableNode("b");
        b.Handler = (ctx, _) => { ((IRunLog)ctx).Error("stop"); return "B"; };

        var order = new List<string>();
        s.OnCompensate = (_, _) => { order.Add("s"); return Task.CompletedTask; };
        a.OnCompensate = (_, _) => { order.Add("a"); return Task.CompletedTask; };
        b.OnCompensate = (_, _) => { order.Add("b"); return Task.CompletedTask; };

        var spec = Chain("FailureComp", s, a, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        CollectionAssert.AreEqual(new[] { "b", "a", "s" }, order,
            $"every still-standing effect is undone, most recent first; got: {string.Join(", ", order)}");
        Assert.IsNull(b.Compensations.Single().Record.Output, "a failed drive is compensated with a null output");
    }

    [TestMethod]
    public async Task RunCancelled_UsesANonCancelledToken_AndStillCompensates()
    {
        using var cts = new CancellationTokenSource();
        var s = Node("s");
        var a = new CompensableNode("a");
        var b = Node("b");
        a.Handler = (_, _) => { cts.Cancel(); return "A"; };

        var order = new List<string>();
        var tokenWasCancelled = false;
        s.OnCompensate = (_, ct) =>
        {
            tokenWasCancelled |= ct.IsCancellationRequested;
            order.Add("s");
            return Task.CompletedTask;
        };
        a.OnCompensate = (_, ct) =>
        {
            tokenWasCancelled |= ct.IsCancellationRequested;
            order.Add("a");
            return Task.CompletedTask;
        };

        var spec = Chain("CancelComp", s, a, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed", ct: cts.Token);

        Assert.AreEqual(RunOutcome.Cancelled, context.Outcome);
        CollectionAssert.AreEqual(new[] { "a", "s" }, order, "got: " + string.Join(", ", order));
        Assert.IsFalse(tokenWasCancelled, "compensation uses a fresh token, not the cancelled run token");
    }

    [TestMethod]
    public async Task CompensationFailure_DoesNotStopTheRest_AndKeepsTheOriginalOutcome()
    {
        var s = Node("s");
        var a = new CompensableNode("a");
        var b = new CompensableNode("b");
        b.Handler = (ctx, _) => { ((IRunLog)ctx).Error("stop"); return "B"; };

        var order = new List<string>();
        s.OnCompensate = (_, _) => { order.Add("s"); return Task.CompletedTask; };
        a.OnCompensate = (_, _) =>
        {
            order.Add("a");
            throw new InvalidOperationException("cannot undo");
        };
        b.OnCompensate = (_, _) => { order.Add("b"); return Task.CompletedTask; };

        var spec = Chain("FailureIsolation", s, a, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.AreEqual(RunOutcome.Failed, context.Outcome, "the original failure stays the headline");
        CollectionAssert.AreEqual(new[] { "b", "a", "s" }, order, "one failure does not strand the rest");
        Assert.IsTrue(context.Logs.Any(line => line.Contains("[Compensation]", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task CompensationTimeout_LogsAndContinues()
    {
        var s = Node("s");
        var a = new CompensableNode("a");
        var b = new CompensableNode("b");
        b.Handler = (ctx, _) => { ((IRunLog)ctx).Error("stop"); return "B"; };
        a.OnCompensate = async (_, ct) => await Task.Delay(Timeout.Infinite, ct);

        var spec = Chain("CompensationTimeout", s, a, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var context = new RuntimeContext { CompensationTimeout = TimeSpan.FromMilliseconds(50) };
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed", context: context);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome);
        Assert.HasCount(1, s.Compensations, "the timeout did not stop the remaining compensations");
        Assert.IsTrue(context.Logs.Any(line => line.Contains("timed out", StringComparison.Ordinal)),
            string.Join(" | ", context.Logs));
    }

    // ── 组件 / Helper 优先级 ──────────────────────────────────────────────

    [TestMethod]
    public async Task Compensation_NodeImplementationWins_OverHelper()
    {
        var helper = new CompensableHelper();
        var s = Node("s");
        var b = new CompensableNode("b", helper);
        b.Handler = (ctx, _) => { ((IRunLog)ctx).Error("stop"); return "B"; };

        var spec = Chain("ComponentWins", s, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.HasCount(1, b.Compensations, "the component's ICompensator won");
        Assert.IsEmpty(helper.Compensations, "the helper was not called as well");
    }

    [TestMethod]
    public async Task Compensation_HelperOnly_IsUsed()
    {
        var helper = new CompensableHelper();
        var s = Node("s");
        var b = new HelperCompensableNode("b", helper);
        b.Handler = (ctx, _) => { ((IRunLog)ctx).Error("stop"); return "B"; };

        var spec = Chain("HelperOnly", s, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed");

        Assert.HasCount(1, helper.Compensations, "the node fell through to the helper's ICompensator");
    }

    // ── 恢复 / 幂等 ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task ResumeAfterFailureCompensation_ReDrivesUndoneNodes_AndDoesNotCompensateAgain()
    {
        var s = Node("s");
        var a = Node("a");
        var b = new CompensableNode("b");
        var drives = 0;
        b.Handler = (ctx, _) =>
        {
            drives++;
            if (drives == 1) ((IRunLog)ctx).Error("first run only");
            return "B";
        };

        var spec = Chain("ResumeComp", s, a, b);
        var graph = PlanRuntimeHarness.Compile(spec, GraphMode.Dag);
        var store = new InMemoryCheckpointStore();
        var first = new RuntimeContext { CheckpointStore = store };
        await PlanRuntimeHarness.RunAsync(graph, seed: "seed", context: first);

        Assert.AreEqual(RunOutcome.Failed, first.Outcome);
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.IsNotEmpty(checkpoint!.Compensations, "the post-compensation checkpoint was saved");
        Assert.IsTrue(checkpoint.Compensations.All(record => record.Handled && record.Succeeded),
            "every compensation completed before the snapshot");

        var resumed = new RuntimeContext { CheckpointStore = new InMemoryCheckpointStore() };
        await PlanRuntimeHarness.RunAsync(graph, context: resumed, resumeFrom: checkpoint);

        Assert.AreEqual(RunOutcome.Completed, resumed.Outcome);
        Assert.HasCount(2, s.Calls, "the undone upstream node was re-driven");
        Assert.HasCount(2, a.Calls, "the undone upstream node was re-driven");
        Assert.HasCount(1, a.Compensations, "the resume never compensates the same effect twice");
    }

    // ── PNFJ 宿主拆分 ────────────────────────────────────────────────────

    [TestMethod]
    public async Task RunFailure_UsesHostCallbackForPlainNodes_AndNodeCompensatorOnce()
    {
        var s = new ProbeNode("s") { Handler = (_, _) => "s" };
        var a = new ProbeNode("a") { Handler = (_, _) => "a" };
        var b = new CompensableNode("b");
        b.Handler = (_, _) => throw new InvalidOperationException("boom");

        var spec = Chain("MixedComp", s, a, b);
        var host = new List<string>();
        var context = new RuntimeContext
        {
            Compensation = new DelegateExecutionCompensation(c => host.Add(((ProbeNode)c.Node).Name)),
        };

        var graph = ProbeGraph.Compile(spec.Start);
        Assert.HasCount(3, GraphFixtures.CompiledNodes(graph).ToArray(), "precondition: the chain compiled");
        await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None);

        Assert.AreEqual(RunOutcome.Failed, context.Outcome,
            "got: " + context.Outcome + " | " + string.Join(" | ", context.Logs));
        CollectionAssert.AreEqual(new[] { "a", "s" }, host,
            "the host callback owns the nodes without a self-compensator");
        Assert.HasCount(1, b.Compensations, "the self-compensating node is undone exactly once");
        Assert.IsFalse(host.Contains("b"), "a self-compensating node is not also handed to the host");
    }
}
