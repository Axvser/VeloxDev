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
            "No entry point is currently valid on this tree; implement ICompileEntryPoint and call NotifyChangedAsync when its status changes.")
            .ConfigureAwait(false);
    }

    /// <summary>Compiles the entry points among an explicit batch of nodes.</summary>
    /// <param name="nodes">Candidate nodes; those that implement <see cref="ICompileEntryPoint"/> and return <see langword="true"/> are compiled.</param>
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
            if (await entryPoint.IsEntryPoint().ConfigureAwait(false)) entries.Add(candidate);
        }

        return await CompileGraphsAsync(
            entries,
            options,
            ct,
            "None of the supplied nodes is an entry point for this compilation; implement ICompileEntryPoint and return true from IsEntryPoint().")
            .ConfigureAwait(false);
    }

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => WorkflowRunContext.Create(tree);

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
}
