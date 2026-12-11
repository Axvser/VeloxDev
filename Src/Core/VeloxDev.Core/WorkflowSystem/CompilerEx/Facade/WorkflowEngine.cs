using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>Compiles the entry points registered for a tree, or an explicit batch of nodes.</summary>
public static class WorkflowEngine
{
    /// <summary>Compiles every entry point currently valid on <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One or more compiled graphs, in mount order.</returns>
    /// <exception cref="WorkflowCompilationException">No entry point is currently valid on the tree, or compilation failed.</exception>
    public static async Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree,
        CompileOptions? options = null,
        CancellationToken ct = default)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var valid = await CompileEntryPointRegistry.SnapshotAsync(tree, ct).ConfigureAwait(false);
        var entries = valid.OfType<INodeComponent>().ToArray();
        return await CompileGraphsAsync(
            entries,
            options,
            ct,
            "No entry point is currently valid on this tree; implement ICompileEntryPoint and call OpenEntryPoint when it becomes valid.")
            .ConfigureAwait(false);
    }

    /// <summary>Compiles the entry points among an explicit batch of nodes.</summary>
    /// <param name="nodes">Candidate nodes; those that implement <see cref="ICompileEntryPoint"/> and are open are compiled.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One or more compiled graphs, in the batch's order.</returns>
    /// <exception cref="WorkflowCompilationException">A candidate is not mounted, none is an entry point, or compilation failed.</exception>
    public static async Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        IReadOnlyList<INodeComponent> nodes,
        CompileOptions? options = null,
        CancellationToken ct = default)
    {
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));

        var entries = new List<INodeComponent>();
        foreach (var candidate in nodes)
        {
            if (candidate is not ICompileEntryPoint entryPoint) continue;
            ThrowIfNotMounted(candidate);
            if (CompileEntryPointRegistry.IsOpen(entryPoint)) entries.Add(candidate);
        }

        return await CompileGraphsAsync(
            entries,
            options,
            ct,
            "None of the supplied nodes is an open entry point for this compilation; implement ICompileEntryPoint and call OpenEntryPoint before compiling.")
            .ConfigureAwait(false);
    }

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => WorkflowRunContext.Create(tree);

    /// <summary>Compiles the source described by <paramref name="request"/> into plan-bearing graphs.</summary>
    /// <param name="request">The tree, node batch or single node, its role, mode and plan options.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per compiled entry, in the source's order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The request does not name exactly one source.</exception>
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

        var options = request.Options ?? new CompilePlanOptions();
        if (request.Mode is { } mode) options = options with { RequestedMode = mode };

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
                    new CompilePlanRequest(
                        entry,
                        request.Role,
                        options,
                        request.RouteKeyResolver,
                        request.ConfigureContext),
                    ct).ConfigureAwait(false);
                graphs.Add(graph);
            }
            catch (WorkflowCompilationException)
            {
                throw;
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

    /// <summary>Compiles every valid entry point on <paramref name="tree"/> in <paramref name="mode"/>.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="mode">The requested execution mode.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> uses the defaults.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in mount order.</returns>
    /// <exception cref="WorkflowCompilationException">No entry point is currently valid, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree, GraphMode mode, CompilePlanOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Tree = tree ?? throw new ArgumentNullException(nameof(tree)),
                Mode = mode,
                Options = options,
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
        CompilePlanOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes)),
                Mode = mode,
                Options = options,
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
        CompilePlanOptions? options = null, CancellationToken ct = default)
        => CompileAsync(
            new WorkflowCompileRequest
            {
                Node = node ?? throw new ArgumentNullException(nameof(node)),
                Role = role,
                Mode = mode,
                Options = options,
            },
            ct);

    /// <summary>Compiles every valid entry point on <paramref name="tree"/> as a general plan.</summary>
    /// <param name="tree">The tree whose valid entry points are compiled.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> analyzes every graph.</param>
    /// <param name="ct">Cancels pending entry-point evaluation and the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in mount order.</returns>
    /// <exception cref="WorkflowCompilationException">No entry point is currently valid, or compilation failed.</exception>
    /// <remarks>Kept as a convenience alias for <see cref="CompileAsync(WorkflowCompileRequest, CancellationToken)"/>.</remarks>
    public static Task<IReadOnlyList<CompiledGraph>> CompilePlanAsync(
        ITreeComponent tree,
        CompilePlanOptions? options = null,
        CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForTree(tree, options), ct);

    /// <summary>Compiles the entry points among an explicit batch of nodes as general plans.</summary>
    /// <param name="nodes">Candidate nodes; those that implement <see cref="ICompileEntryPoint"/> and are open are compiled.</param>
    /// <param name="options">Plan-compilation tuning values; <see langword="null"/> analyzes every graph.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One plan-bearing compiled graph per entry point, in the batch's order.</returns>
    /// <exception cref="WorkflowCompilationException">A candidate is not mounted, none is an entry point, or compilation failed.</exception>
    /// <remarks>Kept as a convenience alias for <see cref="CompileAsync(WorkflowCompileRequest, CancellationToken)"/>.</remarks>
    public static Task<IReadOnlyList<CompiledGraph>> CompilePlanAsync(
        IReadOnlyList<INodeComponent> nodes,
        CompilePlanOptions? options = null,
        CancellationToken ct = default)
        => CompileAsync(WorkflowCompileRequest.ForNodes(nodes, options), ct);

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

    // 条目已判定为入口，这里只编译与汇总。
    private static async Task<IReadOnlyList<CompiledGraph>> CompileGraphsAsync(
        IReadOnlyList<INodeComponent> entries,
        CompileOptions? options,
        CancellationToken ct,
        string missingEntryMessage)
    {
        options ??= new CompileOptions();

        if (entries.Count == 0)
        {
            throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError("EntryNotFound", missingEntryMessage),
            });
        }

        foreach (var entry in entries) ThrowIfNotMounted(entry);

        var compiler = new CompilerViewModel();
        var graphs = new List<CompiledGraph>();
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var compiled = await compiler.CompileAsync(
                    entry,
                    options.Role,
                    ct,
                    options.RouteKeyResolver,
                    options.ConfigureContext).ConfigureAwait(false);
                graphs.AddRange(compiled);
            }
            catch (WorkflowCompilationException)
            {
                throw;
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
        }

        return graphs;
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
