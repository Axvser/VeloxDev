using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Core.WorkflowSystem.CompilerEx;

// IPlanCompiler 的显式实现。公开的 CompileAsync<T> 保持原样：它永远走结构化编译，
// 不分析形状、不发射计划。只有这里按 RequestedMode 选择结构化通道还是计划发射器。
public sealed partial class CompilerViewModel : IPlanCompiler
{
    async Task<CompiledGraph> IPlanCompiler.CompileAsync(CompilePlanRequest request, CancellationToken ct)
    {
        var options = request.Options ?? new CompilePlanOptions();
        var routeKeyResolver = request.RouteKeyResolver ?? options.RouteKeyResolver;
        var configureContext = request.ConfigureContext ?? options.ConfigureContext;

        using var environment = new PlanCompileEnvironment(
            this, request.Node, routeKeyResolver, configureContext);

        // 显式 PNFJ：交给结构化通道自己的形状校验；非 PNFJ 图由它带出越界边。
        if (options.RequestedMode == GraphMode.Pnfj)
        {
            if (request.Role == CompileRole.Root)
                await ValidatePnfjShapeAsync(request.Node, ct).ConfigureAwait(false);

            return await CompileStructuredCoreAsync(request.Node, request.Role, ct).ConfigureAwait(false);
        }

        var topology = await BuildPlanTopologyAsync(
            request.Node, request.Role, routeKeyResolver, configureContext, ct).ConfigureAwait(false);
        var analysis = ResolveAnalyzer().Analyze(topology, options);

        if (analysis.HasErrors)
            throw ToCompilationException(analysis.Diagnostics);

        // Auto：PNFJ 仍返回与旧版完全一致的结构化段树；其余形状才发射计划。
        if (options.RequestedMode is null)
        {
            if (analysis.Mode == GraphMode.Pnfj)
                return await CompileStructuredCoreAsync(request.Node, request.Role, ct).ConfigureAwait(false);

            return await EmitPlanAsync(analysis, analysis.Mode, options, ct).ConfigureAwait(false);
        }

        // 显式一般模式：接受比请求更简单的图（PNFJ ⊂ SP ⊂ DAG）。
        // 不可能的请求已由分析器记成错误：SP 请求非 SP、DAG 请求有环、PNFJ 请求非 PNFJ。
        return await EmitPlanAsync(analysis, options.RequestedMode.Value, options, ct).ConfigureAwait(false);
    }

    private async Task<CompiledGraph> EmitPlanAsync(
        GraphAnalysis analysis, GraphMode mode, CompilePlanOptions options, CancellationToken ct)
    {
        var graph = await GraphPlanEmitter
            .EmitAsync(analysis, mode, options, signalPort, ct)
            .ConfigureAwait(false);

        NotifyPlanCompiled(graph);
        return graph;
    }

    // 结构化通道的本体就是公开 CompileAsync 在形状校验之后调用的一段；这里不重复作用域与校验。
    private async Task<CompiledGraph> CompileStructuredCoreAsync(
        INodeComponent node, CompileRole role, CancellationToken ct)
    {
        switch (role)
        {
            case CompileRole.Root:
                return await CompileGraphAsync(node, new CompileState(), ct).ConfigureAwait(false);

            case CompileRole.Terminal:
                return await CompileConeAsync(
                    node, await BuildAncestorConeAsync(node, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

            default:
                throw new ArgumentOutOfRangeException(nameof(role), role, null);
        }
    }

    // 反向角色先算祖先锥，再把拓扑限制在锥内；正向角色直接按起点向前遍历。
    private async Task<IGraphTopology> BuildPlanTopologyAsync(
        INodeComponent node,
        CompileRole role,
        Func<INodeComponent, Task<object?>>? routeKeyResolver,
        Action<CompileContext>? configureContext,
        CancellationToken ct)
    {
        var builder = ResolveTopologyBuilder();

        if (role == CompileRole.Root)
        {
            return await builder.BuildAsync(
                new GraphTopologyRequest(
                    new[] { node },
                    new GraphTopologyOptions(),
                    RestrictTo: null,
                    RouteKeyResolver: routeKeyResolver,
                    ConfigureContext: configureContext,
                    SignalPort: signalPort,
                    Services: compileServices),
                ct).ConfigureAwait(false);
        }

        if (role != CompileRole.Terminal)
            throw new ArgumentOutOfRangeException(nameof(role), role, null);

        var cone = await BuildAncestorConeAsync(node, ct).ConfigureAwait(false);
        var entries = cone.Nodes
            .Where(n => !cone.InConePredecessors.TryGetValue(n, out var predecessors) || predecessors.Count == 0)
            .ToList();
        if (entries.Count == 0) entries.Add(node);

        return await builder.BuildAsync(
            new GraphTopologyRequest(
                entries,
                new GraphTopologyOptions(),
                RestrictTo: cone.Nodes,
                RouteKeyResolver: routeKeyResolver,
                ConfigureContext: configureContext,
                SignalPort: signalPort,
                Services: compileServices),
            ct).ConfigureAwait(false);
    }

    // 通用计划也要给节点发一次 NodeCompiled / NodeJoinRegistered，旧读者（徽标、诊断）在每种模式下都能收到。
    private void NotifyPlanCompiled(CompiledGraph graph)
    {
        if (graph.Plan is not { } plan || plan.Nodes.Count == 0) return;

        foreach (var node in plan.Nodes)
        {
            if (!plan.TryGetNodePlan(node, out var nodePlan) || nodePlan is null) continue;

            var compileContext = new CompileContext
            {
                Order = nodePlan.Order,
                ChainIndex = -1,
                Offset = 0,
                InputNodes = nodePlan.InputNodes.Count > 0 ? nodePlan.InputNodes : null,
                Services = compileServices,
            };

            try
            {
                compileContextConfigurator?.Invoke(compileContext);
            }
            catch
            {
                // 与结构化通道一致：通知失败不改变已完成的编译产物。
            }

            Observe(node, PipelineObservationKind.NodeCompiled, compileContext,
                NodeCompileInfo.Create(nodePlan.Order, -1, 0, compileContext.InputNodes));

            if (nodePlan.JoinPolicy != JoinPolicyKind.Single)
                Observe(node, PipelineObservationKind.NodeJoinRegistered, compileContext, nodePlan.InputNodes);
        }

        Observe(plan.Nodes[0], PipelineObservationKind.PlanCompilationCompleted, null, plan);
    }

    private static WorkflowCompilationException ToCompilationException(
        IReadOnlyList<PlanDiagnostic> diagnostics)
    {
        var errors = new List<WorkflowCompilationError>();
        foreach (var diagnostic in diagnostics)
            if (diagnostic.Level == WorkflowDiagnosticLevel.Error)
                errors.Add(new WorkflowCompilationError(diagnostic.Code, diagnostic.Message, diagnostic.Node));

        return new WorkflowCompilationException(errors);
    }

    // 编译作用域里注册的分析器优先；没有就用内置实现。
    private IGraphAnalyzer ResolveAnalyzer()
    {
        if (compileServices is not null && compileServices.TryGet<IGraphAnalyzer>(out var analyzer))
            return analyzer;
        return GraphAnalyzer.Instance;
    }

    // 拓扑构建器与分析器同一套解析规则：编译作用域优先，缺失时回落到内置单例。
    private IGraphTopologyBuilder ResolveTopologyBuilder()
    {
        if (compileServices is not null && compileServices.TryGet<IGraphTopologyBuilder>(out var builder))
            return builder;
        return GraphTopologyBuilder.Instance;
    }

    // 计划编译与 CompileAsync 使用同一套编译作用域；区别只在请求对象。
    private sealed class PlanCompileEnvironment : IDisposable
    {
        private readonly CompilerViewModel owner;
        private readonly IWorkflowServiceScope? scope;
        private readonly IWorkflowServiceProvider? previousServices;
        private readonly Func<INodeComponent, Task<object?>>? previousRouteKeyResolver;
        private readonly Action<CompileContext>? previousContextConfigurator;
        private readonly IEngineSignalPort previousPort;
        private readonly IEngineSignalPublisher previousPublisher;
        private readonly CompileSignalPublisher? previousCompilePublisher;
        private readonly IReadOnlyList<IPipelineObservationSink> previousSinks;

        public PlanCompileEnvironment(
            CompilerViewModel owner,
            INodeComponent node,
            Func<INodeComponent, Task<object?>>? routeKeyResolver,
            Action<CompileContext>? configureContext)
        {
            this.owner = owner;
            previousServices = owner.compileServices;
            previousRouteKeyResolver = owner.compileTimeRouteKeyResolver;
            previousContextConfigurator = owner.compileContextConfigurator;
            previousPort = owner.signalPort;
            previousPublisher = owner.signalPublisher;
            previousCompilePublisher = owner.compilePublisher;
            previousSinks = owner.observationSinks;

            var graphHost = node.Parent as IGraphServiceHost
                ?? node.Parent?.GetHelper() as IGraphServiceHost;
            var graphScope = graphHost?.Services as IWorkflowServiceScope;
            scope = WorkflowScopeFactory.TryCreate(WorkflowScopeKind.Compile, graphScope);

            owner.compileServices = scope;
            owner.compileTimeRouteKeyResolver = routeKeyResolver;
            owner.compileContextConfigurator = configureContext;
            owner.signalPort = scope is not null && scope.TryGet<IEngineSignalPort>(out var port)
                ? port
                : DefaultEngineSignalPort.Instance;
            owner.compilePublisher = new CompileSignalPublisher();
            owner.signalPublisher = owner.compilePublisher;
            owner.observationSinks = scope is not null &&
                                     scope.TryGet<IEnumerable<IPipelineObservationSink>>(out var sinks)
                ? sinks.ToArray()
                : [];
        }

        public void Dispose()
        {
            owner.compileServices = previousServices;
            owner.compileTimeRouteKeyResolver = previousRouteKeyResolver;
            owner.compileContextConfigurator = previousContextConfigurator;
            owner.signalPort = previousPort;
            owner.signalPublisher = previousPublisher;
            owner.compilePublisher = previousCompilePublisher;
            owner.observationSinks = previousSinks;
            scope?.Dispose();
        }
    }
}
