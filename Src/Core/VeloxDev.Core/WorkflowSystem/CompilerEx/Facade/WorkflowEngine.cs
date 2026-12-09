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
    /// <summary>Compiles every registered entry point mounted on <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree whose registered entry points are compiled.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One or more compiled graphs, in registration order.</returns>
    /// <exception cref="WorkflowCompilationException">No registered entry point is mounted on the tree, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        ITreeComponent tree,
        CompileOptions? options = null,
        CancellationToken ct = default)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        var entries = CompileEntryPointRegistry.Snapshot(tree).OfType<INodeComponent>().ToArray();
        return CompileEntriesAsync(
            entries,
            options,
            ct,
            "No registered entry point is mounted on this tree; implement ICompileEntryPoint and return true from IsEntryPoint().");
    }

    /// <summary>Compiles the entry points among an explicit batch of nodes.</summary>
    /// <param name="nodes">Candidate nodes; those that implement <see cref="ICompileEntryPoint"/> and return <see langword="true"/> are compiled.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>One or more compiled graphs, in the batch's order.</returns>
    /// <exception cref="WorkflowCompilationException">A candidate is not mounted, none is an entry point, or compilation failed.</exception>
    public static Task<IReadOnlyList<CompiledGraph>> CompileAsync(
        IReadOnlyList<INodeComponent> nodes,
        CompileOptions? options = null,
        CancellationToken ct = default)
    {
        if (nodes is null) throw new ArgumentNullException(nameof(nodes));

        return CompileEntriesAsync(
            nodes,
            options,
            ct,
            "None of the supplied nodes is an entry point for this compilation; implement ICompileEntryPoint and return true from IsEntryPoint().");
    }

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => WorkflowRunContext.Create(tree);

    private static async Task<IReadOnlyList<CompiledGraph>> CompileEntriesAsync(
        IReadOnlyList<INodeComponent> candidates,
        CompileOptions? options,
        CancellationToken ct,
        string missingEntryMessage)
    {
        options ??= new CompileOptions();

        var entries = new List<INodeComponent>();
        foreach (var candidate in candidates)
        {
            if (candidate is not ICompileEntryPoint entryPoint) continue;

            if (candidate.Parent is not ITreeComponent)
            {
                throw new WorkflowCompilationException(new[]
                {
                    new WorkflowCompilationError(
                        "EntryNotMounted",
                        "The entry node has no tree; add it to a tree before compiling.",
                        candidate),
                });
            }

            if (await entryPoint.IsEntryPoint().ConfigureAwait(false))
                entries.Add(candidate);
        }

        if (entries.Count == 0)
        {
            throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError("EntryNotFound", missingEntryMessage),
            });
        }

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
