using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Initiates workflow compilation and creates run contexts from the services bound to a tree.</summary>
public static class WorkflowEngine
{
    /// <summary>Creates an uncompiled workflow whose entry is supplied by the options or marked with <see cref="WorkflowEntryAttribute"/>.</summary>
    /// <param name="tree">The tree to compile.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <returns>An uncompiled workflow.</returns>
    /// <exception cref="WorkflowCompilationException">The entry cannot be resolved.</exception>
    public static WorkflowCompilation Compile(
        ITreeComponent tree,
        WorkflowCompileOptions? options = null)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));

        options ??= new WorkflowCompileOptions();
        var entry = options.Entry ?? ResolveEntry(tree);
        return new WorkflowCompilation(tree, entry, options);
    }

    /// <summary>Creates an uncompiled workflow from an explicit entry node. The tree comes from <see cref="INodeComponent.Parent"/>.</summary>
    /// <param name="entry">The node compilation starts from.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <returns>An uncompiled workflow.</returns>
    /// <exception cref="WorkflowCompilationException">The entry is not mounted on a tree.</exception>
    public static WorkflowCompilation Compile(
        INodeComponent entry,
        WorkflowCompileOptions? options = null)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));

        if (entry.Parent is not ITreeComponent tree)
        {
            throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError(
                    "EntryNotMounted",
                    "The entry node has no tree; add it to a tree before compiling.",
                    entry),
            });
        }

        options ??= new WorkflowCompileOptions();
        return new WorkflowCompilation(tree, entry, options with { Entry = entry });
    }

    /// <summary>Creates and compiles a workflow whose entry is supplied by the options or marked with <see cref="WorkflowEntryAttribute"/>.</summary>
    /// <param name="tree">The tree to compile.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled workflow.</returns>
    public static async Task<WorkflowCompilation> CompileAsync(
        ITreeComponent tree,
        WorkflowCompileOptions? options = null,
        CancellationToken ct = default)
    {
        var compilation = Compile(tree, options);
        await compilation.CompileAsync(ct).ConfigureAwait(false);
        return compilation;
    }

    /// <summary>Creates and compiles a workflow from an explicit entry node.</summary>
    /// <param name="entry">The node compilation starts from.</param>
    /// <param name="options">Compiler tuning values.</param>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled workflow.</returns>
    public static async Task<WorkflowCompilation> CompileAsync(
        INodeComponent entry,
        WorkflowCompileOptions? options = null,
        CancellationToken ct = default)
    {
        var compilation = Compile(entry, options);
        await compilation.CompileAsync(ct).ConfigureAwait(false);
        return compilation;
    }

    /// <summary>Creates a run context whose run-scoped services are populated from the tree's graph scope.</summary>
    /// <param name="tree">The tree whose graph scope parents the run scope; <c>null</c> creates a context without services.</param>
    /// <returns>The context; disposing it disposes the run scope.</returns>
    public static WorkflowRunContext CreateRun(ITreeComponent? tree = null)
        => WorkflowRunContext.Create(tree);

    private static INodeComponent ResolveEntry(ITreeComponent tree)
    {
        var entries = tree.Nodes
            .Where(node => node.GetType().IsDefined(typeof(WorkflowEntryAttribute), false))
            .ToArray();

        return entries.Length switch
        {
            1 => entries[0],
            0 => throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError(
                    "EntryNotFound",
                    "No node is marked [WorkflowEntry]; pass WorkflowCompileOptions.Entry or compile from a node."),
            }),
            _ => throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError(
                    "EntryAmbiguous",
                    "Multiple nodes are marked [WorkflowEntry]; pass WorkflowCompileOptions.Entry to choose one."),
            }),
        };
    }
}
