using System;
using System.Collections.ObjectModel;
using System.Linq;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

/// <summary>
/// The compile entry point: decomposes the sub-graph reachable from one start node (Controller) into several
/// compiled graphs (multi-graph semantics).
/// v1 decomposition algorithm (direct pruning, no cycles):
///  - linear segment (single input / single output) → ChainSegment;
///  - node answering <c>ProvideRouterContext</c> → BranchSegment (static branches are pruned by the current
///    key, dynamic branches are all kept);
///  - route key pointing to multiple downstream nodes → ParallelSegment (fan-out/join); no downstream → IsTerminal
///    terminal branch;
///  - the node all branch exits jointly point to → join point, used as the start of the next chain segment in the
///    parent graph (order carries an offset, not reset to zero);
///  - every compiled node's identity is recorded in the graph's binding table
///    (<see cref="CompiledGraph.TryGetCompileInfo"/>); a node also receives a
///    <see cref="PipelineObservationKind.NodeCompiled"/> observation carrying a <see cref="CompileContext"/> copy,
///    but the runtime never reads that copy back.
/// Runtime redirect is handled by nodes answering <c>ResolveRedirect</c> (in-chain redirect); the compiled
/// graph itself is acyclic.
/// </summary>
public sealed partial class CompilerViewModel
{
    private IWorkflowServiceProvider? compileServices;
    private Func<INodeComponent, Task<object?>>? compileTimeRouteKeyResolver;
    private Action<CompileContext>? compileContextConfigurator;
    private IEngineSignalPort signalPort = DefaultEngineSignalPort.Instance;
    private IEngineSignalPublisher signalPublisher = NoOpEngineSignalPublisher.Instance;
    private CompileSignalPublisher? compilePublisher;
    private IReadOnlyList<IPipelineObservationSink> observationSinks = [];

    [VeloxProperty] private ObservableCollection<CompiledGraph> _graphs = [];

    /// <summary>
    /// The single compile entry point. The node passed in plays <paramref name="role"/>:
    /// - <see cref="CompileRole.Root"/>: decompose the sub-graph reachable from the node (a Controller / entry)
    ///   into compiled graphs, walking downstream along Targets;
    /// - <see cref="CompileRole.Terminal"/>: reverse-compile the node's ancestor cone along Sources, derive the
    ///   cone's entry frontier automatically, and compile only what is needed to compute the node's result —
    ///   no explicit start node required.
    /// Both roles return one compiled graph (multi-graph semantics) and store it in <see cref="Graphs"/>.
    /// </summary>
    public async Task<IReadOnlyList<CompiledGraph>> CompileAsync<T>(
        T component, CompileRole role, CancellationToken ct = default,
        Func<INodeComponent, Task<object?>>? routeKeyResolver = null,
        Action<CompileContext>? configureContext = null)
        where T : IWorkflowComponent
    {
        if (component is not INodeComponent node)
            throw new ArgumentException(
                $"CompileAsync requires an INodeComponent as the {role} node; received {component?.GetType().Name}.");

        var graphHost = node.Parent as IGraphServiceHost
            ?? node.Parent?.GetHelper() as IGraphServiceHost;
        var graphScope = graphHost?.Services as IWorkflowServiceScope;
        using var compileScope = WorkflowScopeFactory.TryCreate(WorkflowScopeKind.Compile, graphScope);
        var previousServices = compileServices;
        var previousRouteKeyResolver = compileTimeRouteKeyResolver;
        var previousContextConfigurator = compileContextConfigurator;
        var previousPort = signalPort;
        var previousPublisher = signalPublisher;
        var previousCompilePublisher = compilePublisher;
        var previousSinks = observationSinks;
        compileServices = compileScope;
        compileTimeRouteKeyResolver = routeKeyResolver;
        compileContextConfigurator = configureContext;
        signalPort = compileScope is not null && compileScope.TryGet<IEngineSignalPort>(out var port)
            ? port
            : DefaultEngineSignalPort.Instance;
        compilePublisher = new CompileSignalPublisher();
        signalPublisher = compilePublisher;
        observationSinks = compileScope is not null &&
                           compileScope.TryGet<IEnumerable<IPipelineObservationSink>>(out var sinks)
            ? sinks.ToArray()
            : [];
        try
        {
            // P0：结构化编译只产出 PNFJ。先证明形状，再走原编译器；非 PNFJ 显式拒绝，绝不静默丢边。
            // Terminal（反向锥）保持原有通道：它的多入口漏斗检查在 CompileConeAsync 里，错误类型与消息是既有契约。
            if (role == CompileRole.Root)
                await ValidatePnfjShapeAsync(node, ct).ConfigureAwait(false);

            CompiledGraph graph = role switch
            {
                CompileRole.Root => await CompileGraphAsync(node, new CompileState(), ct).ConfigureAwait(false),
                CompileRole.Terminal => await CompileConeAsync(
                    node, await BuildAncestorConeAsync(node, ct).ConfigureAwait(false), ct).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
            };

            var graphs = new List<CompiledGraph> { graph };
            _graphs.Clear();
            foreach (var g in graphs) _graphs.Add(g);

            ThrowIfCompileDiagnosticsFailed();
            return graphs;
        }
        finally
        {
            compileServices = previousServices;
            compileTimeRouteKeyResolver = previousRouteKeyResolver;
            compileContextConfigurator = previousContextConfigurator;
            signalPort = previousPort;
            signalPublisher = previousPublisher;
            compilePublisher = previousCompilePublisher;
            observationSinks = previousSinks;
        }
    }

    private async Task<CompiledGraph> CompileGraphAsync(
        INodeComponent start, CompileState state, CancellationToken ct)
    {
        var entries = new List<CompileSegment>();
        var chain = new List<INodeComponent>();
        var offset = state.Counter;
        var node = start;
        var resumedAfterBranch = false;   // Whether the current node was just resumed from a branch join point (should be treated as a new chain start)

        while (node != null)
        {
            // Join boundary: walking linearly into a multi-input node (not the graph start, not a branch-resume
            // point) → stop and hand back to the parent graph to continue from it. The boundary node is not marked
            // visited (it is not yet compiled; it belongs to the parent graph).
            if (!ReferenceEquals(node, start) && !resumedAfterBranch && HasMultipleInputs(node, state.Cone))
                break;

            // Nodes already compiled are not processed again (acyclic graph, avoids duplicate compilation).
            if (!state.Visited.Add(node))
                break;
            resumedAfterBranch = false;

            var routerSignal = new ProvideRouterContextSignal();
            var routerResponse = await signalPort
                .SendAsync(node, routerSignal, CreateSignalContext(routerSignal, node, null), ct)
                .ConfigureAwait(false);

            // Handled 但值为 null 视为不是路由器。
            var routeTable = routerResponse.Handled
                ? (IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>>?)routerResponse.Value
                : null;

            if (routeTable is not null)
            {
                FlushChain(entries, chain, state, offset, compileServices);
                AssignCompileIdentity(node, state.Counter, 0, offset, state, compileServices);
                state.Counter++;

                // Reverse/restricted compilation (CompileRole.Terminal) keeps the router's real branch semantics
                // but keeps only the branch that actually leads into the target's cone — sibling branches are not
                // compiled. If the router's own decision selects a branch outside the cone at runtime, the flow
                // simply ends before the target (the target is not reached), exactly like forward semantics.
                if (state.Cone is not null)
                    routeTable = RestrictRouteToCone(node, routeTable, state.Cone);

                object? currentKey;
                if (compileTimeRouteKeyResolver is { } routeKeyResolver)
                {
                    currentKey = await routeKeyResolver(node).ConfigureAwait(false);
                }
                else
                {
                    var keySignal = new CompileResolveRouteKeySignal(null);
                    var keyResponse = await signalPort
                        .SendAsync(node, keySignal, CreateSignalContext(keySignal, node, null), ct)
                        .ConfigureAwait(false);

                    currentKey = keyResponse.Handled ? keyResponse.Value : null;   // compile-time payload = null
                }

                Observe(node, PipelineObservationKind.RouteKeyResolved, null,
                    new { Key = currentKey, IsDynamic = currentKey is null });

                var isDynamic = currentKey is null;
                var options = new ObservableCollection<BranchOption>();
                var exits = new List<INodeComponent?>();

                // Generic route compilation: each key's sub-graph may be a single path or a fan-out (ParallelSegment).
                // No downstream → terminal branch; single target → normal sub-graph; multiple targets → fan-out
                // (parallel group, join point = CommonNext).
                foreach (var kv in routeTable)
                {
                    var label = kv.Key?.ToString() ?? "?";
                    if (kv.Value is null || kv.Value.Count == 0)
                    {
                        options.Add(new BranchOption
                        {
                            Key = kv.Key,
                            KeyTypeName = CompileKeyNormalizer.TypeNameOf(kv.Key),
                            Label = label,
                            Graph = null,
                            IsTerminal = true,
                        });
                        continue;
                    }
                    if (kv.Value.Count == 1)
                    {
                        var target = kv.Value[0];
                        if (target is null) continue;
                        var sub = await CompileGraphAsync(target, state, ct);
                        options.Add(new BranchOption
                        {
                            Key = kv.Key,
                            KeyTypeName = CompileKeyNormalizer.TypeNameOf(kv.Key),
                            Label = label,
                            Graph = sub,
                        });
                        exits.Add(LastNode(sub));
                        continue;
                    }
                    // Multiple targets → fan-out: compile each sub-graph into a ParallelSegment.
                    var branches = new List<CompiledGraph>();
                    var subExits = new List<INodeComponent?>();
                    foreach (var t in kv.Value)
                    {
                        if (t is null) continue;
                        var sub = await CompileGraphAsync(t, state, ct);
                        branches.Add(sub);
                        subExits.Add(LastNode(sub));
                    }
                    options.Add(new BranchOption
                    {
                        Key = kv.Key,
                        KeyTypeName = CompileKeyNormalizer.TypeNameOf(kv.Key),
                        Label = label,
                        Graph = new CompiledGraph
                        {
                            Entries = new ObservableCollection<CompileSegment>
                            {
                                new ParallelSegment { Branches = new ObservableCollection<CompiledGraph>(branches) },
                            },
                            CompileBindings = state.Bindings,
                        },
                    });
                    // Add the last node of each fan-out branch to the exits; CommonNext will compute their common downstream (join point).
                    exits.AddRange(subExits);
                }

                // Static mode (key known at compile-time): downstream nodes in the full topology not on an active
                // branch get a "reset signal" (CompileContext.Order = -1, absolute stop) — every node is reached
                // by the compiler in both modes. Under a reverse cone the sibling branches are simply absent, so
                // there is nothing to reset.
                if (!isDynamic && state.Cone is null)
                {
                    var liveTargets = new HashSet<INodeComponent>(
                        routeTable.Values.Where(v => v is not null).SelectMany(v => v!)
                            .Where(t => t is not null));
                    foreach (var target in AllTargets(node))
                    {
                        if (target is null || liveTargets.Contains(target)) continue;
                        MarkStoppedBranch(target, state);
                    }
                }

                var branchSegment = new BranchSegment
                {
                    Router = node,
                    Options = options,
                    IsDynamic = isDynamic,
                    // Route key locked at compile-time: in Static mode runtime relies on it (the value selected at
                    // compile time); in Dynamic mode it is null and re-resolved at runtime.
                    CompileKey = currentKey,
                    // Recorded beside the key because an enum cannot survive an object member's round trip — see
                    // CompileKeyNormalizer. Null for every other key kind.
                    CompileKeyTypeName = CompileKeyNormalizer.TypeNameOf(currentKey),
                };
                entries.Add(branchSegment);
                Observe(node, PipelineObservationKind.BranchCompiled, null, branchSegment);

                // The join point after a branch: the next node all active branch exits jointly point to.
                node = CommonNext(exits, state.Cone);
                if (node is not null)
                {
                    // Join registration: write each branch exit (input source) into JoinInputs so the node's
                    // compile identity can backfill InputNodes, and the runtime aggregates them into a GroupData
                    // injected as Data. Single-input joins keep bare Data chaining semantics.
                    var distinctExits = exits.Where(e => e is not null)
                        .Cast<INodeComponent>()
                        .Distinct(WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
                        .ToList();
                    if (distinctExits.Count > 1)
                    {
                        state.JoinInputs[node] = distinctExits;
                        Observe(node, PipelineObservationKind.NodeJoinRegistered, null, distinctExits);
                    }
                }
                resumedAfterBranch = node is not null;
                continue;
            }

            // Linear node
            chain.Add(node);
            var validTargets = await GetValidTargetsAsync(node, state, ct);
            var next = validTargets.Count == 1 ? validTargets[0] : null;
            if (next is null || ReferenceEquals(next, node))
            {
                FlushChain(entries, chain, state, offset, compileServices);

                // Plain-node fan-out: a non-router node with several valid downstream targets broadcasts its
                // result to all of them as a ParallelSegment, then continues from their common join point
                // (same semantics as a router's single-key fan-out).
                if (validTargets.Count > 1)
                {
                    var branches = new List<CompiledGraph>();
                    var exits = new List<INodeComponent?>();
                    foreach (var t in validTargets)
                    {
                        var sub = await CompileGraphAsync(t, state, ct);
                        branches.Add(sub);
                        exits.Add(LastNode(sub));
                    }
                    var parallelSegment = new ParallelSegment
                    {
                        Branches = new ObservableCollection<CompiledGraph>(branches),
                    };
                    entries.Add(parallelSegment);
                    Observe(node, PipelineObservationKind.ParallelCompiled, null, parallelSegment);

                    node = CommonNext(exits, state.Cone);
                    if (node is not null)
                    {
                        var distinctExits = exits.Where(e => e is not null)
                            .Cast<INodeComponent>()
                            .Distinct(WorkflowReferenceEqualityComparer<INodeComponent>.Instance)
                            .ToList();
                        if (distinctExits.Count > 1)
                            state.JoinInputs[node] = distinctExits;
                    }
                    resumedAfterBranch = node is not null;
                    continue;
                }
                break;
            }
            node = next;
        }

        FlushChain(entries, chain, state, offset, compileServices);
        return new CompiledGraph
        {
            Entries = new ObservableCollection<CompileSegment>(entries),
            CompileBindings = state.Bindings,
        };
    }

    /// <summary>Flushes the current linear chain into an ChainSegment and assigns each node in the chain a compile identity.</summary>
    private void FlushChain(List<CompileSegment> entries, List<INodeComponent> chain,
        CompileState state, int offset, IWorkflowServiceProvider? services)
    {
        if (chain.Count == 0) return;
        for (int i = 0; i < chain.Count; i++)
            AssignCompileIdentity(chain[i], state.Counter + i, i, offset, state, services);
        state.Counter += chain.Count;
        var chainSegment = new ChainSegment { Nodes = new ObservableCollection<INodeComponent>(chain) };
        entries.Add(chainSegment);
        if (chain.Count > 0)
            Observe(chain[0], PipelineObservationKind.ChainCompiled, null, chain.ToArray());
        chain.Clear();
    }

    private void AssignCompileIdentity(INodeComponent node, int order, int chainIndex, int offset,
        CompileState state, IWorkflowServiceProvider? services = null)
    {
        var info = new NodeCompileInfo(
            order,
            chainIndex,
            offset,
            state.JoinInputs.TryGetValue(node, out var inputs) ? inputs : null);

        // 权威副本留在图上：引擎只读这一份，节点实现与否都不影响汇合与重定向。
        state.Bindings[node] = info;

        var compileContext = new CompileContext
        {
            Order = info.Order,
            ChainIndex = info.ChainIndex,
            Offset = info.Offset,
            InputNodes = info.InputNodes,
            Services = services,
        };

        try
        {
            compileContextConfigurator?.Invoke(compileContext);
        }
        catch (Exception)
        {
        }

        // 给节点的那一份只是通知（例如显示编译徽标）；节点改了它也不会影响上面的绑定表。
        // 通知失败同样不属于编译失败：产物已经完整，节点自己的显示问题不该挡住编译。
        Observe(node, PipelineObservationKind.NodeCompiled, compileContext, info);
    }

    /// <summary>
    /// In static mode, starting from a skipped target, walks the full topology and sends each node a "reset signal"
    /// (Order = -1). Stops at a join point (multi-input, part of the main line) or an already active node; nodes are
    /// added to visited so the main line does not process them again.
    /// </summary>
    private void MarkStoppedBranch(INodeComponent start, CompileState state)
    {
        var queue = new Queue<INodeComponent>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var n = queue.Dequeue();
            if (state.Visited.Contains(n)) continue;
            if (!ReferenceEquals(n, start) && HasMultipleInputs(n)) continue;
            state.Visited.Add(n);
            AssignCompileIdentity(n, -1, -1, 0, state);
            Observe(n, PipelineObservationKind.NodeCompileSkipped, null, message: "stopped branch");
            foreach (var t in AllTargets(n))
                if (t is not null) queue.Enqueue(t);
        }
    }

    /// <summary>
    /// Under a reverse cone, keep only the router's route entries whose targets actually lie inside the cone (i.e.
    /// the branch(es) that can reach the terminal node). Exactly one such branch may exist — if several different
    /// route keys reach the cone, the target could only be produced by running several branches of the same router
    /// in one run, which forward semantics cannot do; that cone is refused rather than guessed.
    /// </summary>
    private static IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>> RestrictRouteToCone(
        INodeComponent router,
        IReadOnlyDictionary<object, IReadOnlyList<INodeComponent>> routeTable,
        ISet<INodeComponent> cone)
    {
        var coneBranches = new Dictionary<object, IReadOnlyList<INodeComponent>>();
        foreach (var kv in routeTable)
        {
            if (kv.Value is null) continue;
            var inCone = kv.Value.Where(t => t is not null && cone.Contains(t)).ToList();
            if (inCone.Count == 0) continue;
            coneBranches[kv.Key] = inCone;
        }

        if (coneBranches.Count > 1)
        {
            throw new InvalidOperationException(
                "CompileAsync(CompileRole.Terminal): the router '" + router.GetType().Name + "' has more than one " +
                "branch reaching the terminal node. A single forward run can only take one branch, so this target " +
                "cannot be computed; no result is fabricated.");
        }
        return coneBranches;
    }

    /// <summary>All of the node's downstream targets (the Targets of its output slots, deduplicated).</summary>
    private static IEnumerable<INodeComponent> AllTargets(INodeComponent node)
        => node.Slots.Where(s => s is not null)
            .SelectMany(s => s!.Targets ?? [])
            .Select(t => t.Parent)
            .OfType<INodeComponent>()
            .Distinct();

    private static INodeComponent? LastNode(CompiledGraph? graph)
    {
        if (graph is null) return null;
        for (int i = graph.Entries.Count - 1; i >= 0; i--)
        {
            var e = LastNode(graph.Entries[i]);
            if (e is not null) return e;
        }
        return null;
    }

    private static INodeComponent? LastNode(CompileSegment entry) => entry switch
    {
        ChainSegment exec => exec.Nodes.Count > 0 ? exec.Nodes[exec.Nodes.Count - 1] : null,
        BranchSegment branch when branch.Options.Count > 0 => LastNode(branch.Options[branch.Options.Count - 1].Graph),
        BranchSegment => null,
        ParallelSegment par when par.Branches.Count > 0 => LastNode(par.Branches[par.Branches.Count - 1]),
        ParallelSegment => null,
        PlanSegment plan => LastNode(plan),
        _ => throw new NotSupportedException(
            $"Unsupported compiled segment '{entry.GetType().Name}'."),
    };

    // 计划段的「末节点」：优先取规范拓扑序里最后一个 sink；没有标记时退回最后一个节点。
    private static INodeComponent? LastNode(PlanSegment segment)
    {
        var plan = segment.Plan;
        if (plan is null || plan.Nodes.Count == 0) return null;

        for (var i = plan.Nodes.Count - 1; i >= 0; i--)
        {
            var node = plan.Nodes[i];
            if (plan.TryGetNodePlan(node, out var nodePlan) && nodePlan is { IsSink: true })
                return node;
        }

        return plan.Nodes[plan.Nodes.Count - 1];
    }

    /// <summary>The common downstream (join point) of all branch exits; returns null when there is no common downstream (each branch ends on its own).</summary>
    private static INodeComponent? CommonNext(
        List<INodeComponent?> exits, ISet<INodeComponent>? cone = null)
    {
        INodeComponent? common = null;
        var first = true;
        foreach (var exit in exits)
        {
            if (exit is null) continue;
            var next = SingleTarget(exit, cone);
            if (first) { common = next; first = false; }
            else if (!ReferenceEquals(next, common)) { common = null; break; }
        }
        return common;
    }

    /// <summary>
    /// Whether the node has &gt;= 2 distinct input sources. Under a reverse cone (CompileRole.Terminal) only sources that
    /// also live in the cone count — edges out of the cone are not executed and must not force a join boundary.
    /// </summary>
    private static bool HasMultipleInputs(INodeComponent node, ISet<INodeComponent>? cone = null)
        => node.Slots.Where(s => s is not null)
            .SelectMany(s => s!.Sources ?? [])
            .Select(s => s.Parent)
            .OfType<INodeComponent>()
            .Distinct()
            .Count(n => cone is null || cone.Contains(n)) >= 2;

    private static INodeComponent? SingleTarget(
        INodeComponent node, ISet<INodeComponent>? cone = null)
    {
        var targets = node.Slots.Where(s => s is not null)
            .SelectMany(s => s!.Targets ?? [])
            .Select(s => s.Parent)
            .OfType<INodeComponent>()
            .Distinct()
            .Where(n => cone is null || cone.Contains(n))
            .ToList();
        return targets.Count == 1 ? targets[0] : null;
    }

    /// <summary>
    /// The "validity-aware" variant of <see cref="SingleTarget"/> for chain continuation: returns the downstream
    /// node uniquely reachable through valid output edges (exactly one after deduplication); otherwise null. Every
    /// output edge runs <c>CompileValidateEdge</c> static validation at compile-time
    /// with an <see cref="ICompileContext"/> — invalid edges are skipped per the runtime broadcast semantics
    /// (treated as unconnected) and do not enter the compiled graph.
    /// </summary>
    private async Task<INodeComponent?> SingleTargetValidAsync(
        INodeComponent node, CompileState state, CancellationToken ct)
    {
        var distinct = await GetValidTargetsAsync(node, state, ct);
        return distinct.Count == 1 ? distinct[0] : null;
    }

    /// <summary>
    /// All distinct downstream nodes reachable through valid output edges (each edge runs CompileValidateEdge with an
    /// <see cref="ICompileContext"/>; invalid edges are skipped per the runtime broadcast semantics).
    /// Returns 0 for a leaf node, 1 for a linear chain, &gt;1 for a plain-node fan-out.
    /// </summary>
    private async Task<List<INodeComponent>> GetValidTargetsAsync(
        INodeComponent node, CompileState state, CancellationToken ct)
    {
        var validTargets = new List<INodeComponent>();
        foreach (var sender in node.Slots.Where(s => s is not null))
        {
            foreach (var receiver in sender!.Targets ?? [])
            {
                ct.ThrowIfCancellationRequested();
                var target = receiver.Parent as INodeComponent;
                if (target is null) continue;

                if (node.GetHelper() is null) continue;

                // Compile-time placeholder identity: Order uses the current cursor (the sender node is not yet numbered); Sender/Receiver hold the edge to validate.
                var compileCtx = new CompileContext
                {
                    Order = state.Counter,
                    ChainIndex = -1,
                    Offset = 0,
                    Sender = sender,
                    Receiver = receiver,
                    Services = compileServices,
                };
                compileContextConfigurator?.Invoke(compileCtx);
                if (!await ValidateEdgeAsync(node, sender, receiver, compileCtx, ct).ConfigureAwait(false))
                {
                    Observe(node, PipelineObservationKind.EdgePruned, compileCtx,
                        new { Sender = sender, Receiver = receiver });
                    continue;
                }
                validTargets.Add(target);
            }
        }
        var distinctTargets = validTargets.Distinct().ToList();
        if (state.Cone is not null)
            distinctTargets = distinctTargets.Where(state.Cone.Contains).ToList();
        return distinctTargets;
    }

    private EngineSignalContext CreateSignalContext(
        IEngineSignal signal, INodeComponent node, CompileContext? compile)
        => new(signal, node, compile, compile, null, null, signalPublisher);

    // 信号优先，旧接口只是迁移期的 fallback。
    private async Task<bool> ValidateEdgeAsync(
        INodeComponent node,
        ISlotComponent sender,
        ISlotComponent receiver,
        CompileContext compile,
        CancellationToken ct)
    {
        var signal = new CompileValidateEdgeSignal(sender, receiver);
        var response = await signalPort
            .SendAsync(node, signal, CreateSignalContext(signal, node, compile), ct)
            .ConfigureAwait(false);

        // 没有 handler / NotHandled ⇒ 默认允许。
        return response.Handled ? response.Value : true;
    }

    // 观察是诊断：fire-and-forget，异常吞掉，不改变编译结果。
    private void Observe(
        INodeComponent node,
        PipelineObservationKind kind,
        CompileContext? compile,
        object? value = null,
        WorkflowDiagnostic? diagnostic = null,
        string? message = null)
    {
        var observation = new PipelineObservation(
            kind,
            EngineSignalPhase.Compile,
            0,
            DateTimeOffset.UtcNow,
            node,
            compile,
            null,
            diagnostic,
            null,
            value,
            message);

        // fire-and-forget 会在 CompileAsync 的 finally 之后才跑；端口、publisher、sink 必须在调用点捕获。
        _ = ObserveAsync(
            node, observation, compile, signalPort, observationSinks, signalPublisher);
    }

    private static async Task ObserveAsync(
        INodeComponent node,
        PipelineObservation observation,
        CompileContext? compile,
        IEngineSignalPort port,
        IReadOnlyList<IPipelineObservationSink> sinks,
        IEngineSignalPublisher publisher)
    {
        try
        {
            var signal = new PipelineObservedSignal(observation);
            var context = new EngineSignalContext(
                signal, node, compile, compile, null, observation, publisher);
            await port
                .SendObservationAsync(node, observation, context, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch
        {
            // 观察是诊断，不得改变编译。
        }

        foreach (var sink in sinks)
        {
            try
            {
                await sink.OnObservedAsync(observation, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // 一个 sink 的 bug 不影响编译或其它 sink。
            }
        }
    }

    private void ThrowIfCompileDiagnosticsFailed()
    {
        var errors = compilePublisher?.Diagnostics
            .Where(d => d.Level == WorkflowDiagnosticLevel.Error)
            .Select(d => new WorkflowCompilationError(d.Code, d.Message, d.Node, d.Exception))
            .ToArray();

        if (errors is { Length: > 0 })
            throw new WorkflowCompilationException(errors);
    }

    private sealed class CompileSignalPublisher : IEngineSignalPublisher
    {
        public List<WorkflowDiagnostic> Diagnostics { get; } = [];

        public Task PublishAsync(IEngineSignalSource signal, CancellationToken ct)
        {
            if (signal is CompileDiagnosticSignal diagnostic)
                Diagnostics.Add(diagnostic.Diagnostic);

            return Task.CompletedTask;
        }
    }

    /// <summary>Compile cursor: a global order counter plus a visited set (avoids ref parameters so it can be shared across async recursion).</summary>
    private sealed class CompileState
    {
        public int Counter;
        public readonly HashSet<INodeComponent> Visited = [];

        /// <summary>
        /// Reverse compilation (CompileRole.Terminal) restricts the walk to this ancestor cone: only nodes in the set are
        /// continued into, and joins/nexts are computed over cone edges only. Null for the plain forward compile.
        /// </summary>
        public ISet<INodeComponent>? Cone;

        /// <summary>Join point → input source node list (registered from each branch exit at compile-time, so the join point's compile identity can backfill InputNodes).</summary>
        public readonly Dictionary<INodeComponent, IReadOnlyList<INodeComponent>> JoinInputs =
            new(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);

        /// <summary>
        /// Node → compile identity for this whole compile. Every graph produced by it shares this instance, so the
        /// runtime has one table to read from the root graph.
        /// </summary>
        public readonly Dictionary<INodeComponent, NodeCompileInfo> Bindings =
            new(WorkflowReferenceEqualityComparer<INodeComponent>.Instance);
    }
}
