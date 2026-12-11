using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Compiles the entry points registered for a tree, or an explicit batch of nodes.</summary>
/// <remarks>
/// The one pipeline: every overload funnels into <see cref="CompileAsync(WorkflowCompileRequest, CancellationToken)"/>
/// and returns plan-bearing graphs for every mode, including PNFJ and the Terminal role.
/// </remarks>
public static class WorkflowEngine
{
    /// <summary>Compiles the entry points described by <paramref name="request"/> into plan-bearing graphs.</summary>
    /// <param name="request">The tree, node batch or single node, its role and plan options.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per compiled entry, in the source's order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The request does not name exactly one source, or it sets a non-default <see cref="WorkflowCompileRequest.Role"/>
    /// on a <see cref="WorkflowCompileRequest.Tree"/> or <see cref="WorkflowCompileRequest.Nodes"/> request.
    /// </exception>
    /// <exception cref="WorkflowCompilationException">No entry point is valid, a candidate is not mounted, or compilation failed.</exception>
    /// <remarks>
    /// This is the unified compile seam: every mode — PNFJ, series-parallel, DAG and cyclic — returns a plan, and a
    /// <see cref="CompileRole.Terminal"/> request compiles the target's ancestor cone. The compiler is resolved from
    /// the compile scope (<see cref="IPlanCompiler"/>, then <see cref="IPlanCompilerFactory"/>, then the built-in
    /// <c>CompilerViewModel</c>).
    /// </remarks>
    public static async Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        WorkflowCompileRequest request, CancellationToken ct = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));

        var options = request.Options ?? new WorkflowCompileOptions();

        var entries = await ResolveEntriesAsync(request, ct).ConfigureAwait(false);
        var missingEntryMessage = request.Tree is not null
            ? "No entry point is currently valid on this tree; implement ICompileEntryPoint and call OpenEntryPoint when it becomes valid."
            : "None of the supplied nodes is an open entry point for this compilation; implement ICompileEntryPoint and call OpenEntryPoint before compiling.";

        if (entries.Count == 0)
        {
            throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError("EntryNotFound", missingEntryMessage),
            });
        }

        foreach (var entry in entries) ThrowIfNotMounted(entry);

        var graphs = new List<CompiledGraph>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var compileScope = CreateCompileScope(entry);
            try
            {
                var compiler = ResolvePlanCompiler(compileScope);
                var graph = await compiler.CompileAsync(
                    new CompilePlanRequest(entry, request.Role, options),
                    ct).ConfigureAwait(false);
                graphs.Add(graph);
            }
            catch (WorkflowCompilationException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;   // 取消不是编译失败：调用方必须能按异常类型分辨
            }
            catch (Exception exception)
            {
                throw new WorkflowCompilationException(new[]
                {
                    new WorkflowCompilationError(
                        "CompileFailed",
                        exception.Message,
                        entry,
                        exception),
                });
            }
            finally
            {
                compileScope?.Dispose();
            }
        }

        return graphs;
    }

    /// <summary>Compiles every valid entry point on <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in mount order.</returns>
    /// <exception cref="WorkflowCompilationException">No entry point is currently valid, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree, CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForTree(tree ?? throw new ArgumentNullException(nameof(tree))), ct);

    /// <summary>Compiles the entry points among an explicit batch of nodes.</summary>
    /// <param name="nodes">Candidate nodes; those that implement <see cref="ICompileEntryPoint"/> and are open are compiled.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in the batch's order.</returns>
    /// <exception cref="WorkflowCompilationException">A candidate is not mounted, none is an entry point, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        IReadOnlyList<INodeComponent> nodes, CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForNodes(nodes ?? throw new ArgumentNullException(nameof(nodes))), ct);

    /// <summary>Compiles every valid entry point on <paramref name="tree"/> with explicit options (auto mode).</summary>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree, WorkflowCompileOptions options, CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForTree(tree ?? throw new ArgumentNullException(nameof(tree)), options), ct);

    /// <summary>Compiles the entry points among <paramref name="nodes"/> with explicit options (auto mode).</summary>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        IReadOnlyList<INodeComponent> nodes, WorkflowCompileOptions options, CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForNodes(nodes ?? throw new ArgumentNullException(nameof(nodes)), options), ct);

    /// <summary>Compiles every valid entry point on <paramref name="tree"/> in <paramref name="mode"/>.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="mode">The requested execution mode.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> uses the defaults.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in mount order.</returns>
    /// <exception cref="WorkflowCompilationException">No entry point is currently valid, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree, GraphMode mode, WorkflowCompileOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Tree = tree ?? throw new ArgumentNullException(nameof(tree)),
                Options = WithMode(options, mode),
            },
            ct);

    /// <summary>Compiles the entry points among <paramref name="nodes"/> in <paramref name="mode"/>.</summary>
    /// <param name="nodes">Candidate nodes; only open entry points are compiled.</param>
    /// <param name="mode">The requested execution mode.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> uses the defaults.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in the batch's order.</returns>
    /// <exception cref="WorkflowCompilationException">A candidate is not mounted, none is an entry point, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        IReadOnlyList<INodeComponent> nodes, GraphMode mode,
        WorkflowCompileOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes)),
                Options = WithMode(options, mode),
            },
            ct);

    /// <summary>Compiles one node in <paramref name="role"/>, optionally in a requested <paramref name="mode"/>.</summary>
    /// <param name="node">The node to compile.</param>
    /// <param name="role">Whether the node is the root or the result terminal.</param>
    /// <param name="mode">The requested execution mode; <see langword="null"/> analyzes the graph.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> uses the defaults.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled plan-bearing graph.</returns>
    /// <exception cref="WorkflowCompilationException">The node is not mounted or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        INodeComponent node, CompileRole role, GraphMode? mode = null,
        WorkflowCompileOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Node = node ?? throw new ArgumentNullException(nameof(node)),
                Role = role,
                Options = WithMode(options, mode),
            },
            ct);

    // 模式只有一个载体：WorkflowCompileOptions.RequestedMode。便捷重载把 mode 参数并进选项。
    private static WorkflowCompileOptions WithMode(WorkflowCompileOptions? options, GraphMode? mode)
        => mode is { } requested
            ? (options ?? new WorkflowCompileOptions()) with { RequestedMode = requested }
            : options ?? new WorkflowCompileOptions();

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => WorkflowRunContext.Create(tree);

    private static readonly RuntimeEngine Runtime = new();

    /// <summary>Drives a compiled graph through the same plan executor as <see cref="RuntimeEngine"/>.</summary>
    /// <param name="graph">The compiled graph to drive.</param>
    /// <param name="context">The run session, usually <see cref="WorkflowRunContext.Context"/>.</param>
    /// <param name="ct">The host's token; cancelling stops the run at the next node boundary.</param>
    /// <param name="resumeFrom">An optional checkpoint to carry on from.</param>
    /// <param name="options">
    /// The per-run policy, such as <see cref="ExecutionThreading"/>; <see langword="null"/> keeps the defaults.
    /// </param>
    /// <returns>A task that completes when the run ends; the outcome is on <paramref name="context"/>.</returns>
    public static Task RunAsync(
        CompiledGraph graph,
        IRuntimeContext context,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom = null,
        WorkflowRunOptions? options = null)
        => Runtime.RunAsync(graph, context, ct, resumeFrom, options);

    /// <summary>Drives a compiled graph with a run context created by <see cref="CreateRun(ITreeComponent)"/>.</summary>
    /// <param name="graph">The compiled graph to drive.</param>
    /// <param name="run">The run context; its <see cref="WorkflowRunContext.Context"/> receives the outcome.</param>
    /// <param name="ct">The host's token; cancelling stops the run at the next node boundary.</param>
    /// <param name="resumeFrom">An optional checkpoint to carry on from.</param>
    /// <param name="options">The per-run policy; <see langword="null"/> keeps the defaults.</param>
    public static Task RunAsync(
        CompiledGraph graph,
        WorkflowRunContext run,
        CancellationToken ct,
        ExecutionCheckpoint? resumeFrom = null,
        WorkflowRunOptions? options = null)
    {
        if (run is null) throw new ArgumentNullException(nameof(run));
        return RunAsync(graph, run.Context, ct, resumeFrom, options);
    }

    private static void ThrowIfNotMounted(INodeComponent node)
    {
        if (node.Parent is ITreeComponent) return;

        throw new WorkflowCompilationException(new[]
        {
            new WorkflowCompilationError(
                "EntryNotMounted",
                "The entry node has no tree; add it to a tree before compiling.",
                node),
        });
    }

    // 三个来源互斥；树先快照入口，节点批只保留打开的入口，单节点直接采用请求里的角色。
    private static async Task<IReadOnlyList<INodeComponent>> ResolveEntriesAsync(
        WorkflowCompileRequest request, CancellationToken ct)
    {
        var sources = 0;
        if (request.Tree is not null) sources++;
        if (request.Nodes is not null) sources++;
        if (request.Node is not null) sources++;

        if (sources != 1)
        {
            throw new ArgumentException(
                "A WorkflowCompileRequest must name exactly one source: Tree, Nodes or Node.",
                nameof(request));
        }

        // 角色只对单节点有意义；树/批的每个入口都按 Root 编译，设置了别的角色就明确拒绝。
        if (request.Node is null && request.Role != CompileRole.Root)
        {
            throw new ArgumentException(
                "CompileRole applies only to a single Node request. A Tree or Nodes request compiles every entry " +
                "with CompileRole.Root; set Node to compile a Terminal cone.",
                nameof(request));
        }

        if (request.Tree is { } tree)
        {
            var valid = await CompileEntryPointRegistry.SnapshotAsync(tree, ct).ConfigureAwait(false);
            return valid.OfType<INodeComponent>().ToArray();
        }

        if (request.Nodes is { } nodes)
        {
            var entries = new List<INodeComponent>();
            foreach (var candidate in nodes)
            {
                if (candidate is not ICompileEntryPoint entryPoint) continue;
                ThrowIfNotMounted(candidate);
                if (CompileEntryPointRegistry.IsOpen(entryPoint)) entries.Add(candidate);
            }

            return entries;
        }

        return new[] { request.Node! };
    }

    // 计划编译工厂属于 Compile scope；宿主没绑容器时回落到内置编译器。
    private static IPlanCompiler ResolvePlanCompiler(IWorkflowServiceScope? compileScope)
    {
        if (compileScope is not null && compileScope.TryGet<IPlanCompiler>(out var registered))
            return registered;
        if (compileScope is not null && compileScope.TryGet<IPlanCompilerFactory>(out var factory))
            return factory.Create();
        return new CompilerViewModel();
    }

    // 计划编译工厂属于 Compile scope；宿主没绑容器时回落到内置编译器。
    private static IWorkflowServiceScope? CreateCompileScope(INodeComponent entry)
    {
        var graphHost = entry.Parent as IGraphServiceHost
            ?? entry.Parent?.GetHelper() as IGraphServiceHost;
        var graph = graphHost?.Services as IWorkflowServiceScope;
        return WorkflowScopeFactory.TryCreate(WorkflowScopeKind.Compile, graph);
    }
}
