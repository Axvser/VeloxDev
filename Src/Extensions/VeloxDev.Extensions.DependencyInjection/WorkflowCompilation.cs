using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection;

/// <summary>
/// A lazily compiled workflow. <see cref="CompileAsync"/> compiles once; every <see cref="RunAsync(CancellationToken)"/> creates a new
/// run scope and disposes it when the run ends.
/// </summary>
public sealed class WorkflowCompilation : IDisposable
#if NET8_0_OR_GREATER
    , IAsyncDisposable
#endif
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IReadOnlyList<CompiledGraph> graphs = Array.Empty<CompiledGraph>();
    private bool compiled;
    private bool disposed;

    internal WorkflowCompilation(
        ITreeComponent tree,
        INodeComponent entry,
        WorkflowCompileOptions options)
    {
        Tree = tree ?? throw new ArgumentNullException(nameof(tree));
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        Options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>The tree the entry belongs to.</summary>
    public ITreeComponent Tree { get; }

    /// <summary>The node compilation starts from.</summary>
    public INodeComponent Entry { get; }

    /// <summary>The options this compilation was created with.</summary>
    public WorkflowCompileOptions Options { get; }

    /// <summary>Whether the graphs have been produced.</summary>
    public bool IsCompiled => compiled;

    /// <summary>The compiled graphs; empty until <see cref="CompileAsync"/> completes.</summary>
    public IReadOnlyList<CompiledGraph> Graphs => graphs;

    /// <summary>Compiles the workflow once; concurrent and repeated calls share the result.</summary>
    /// <param name="ct">Cancels the compilation.</param>
    /// <returns>The compiled graphs.</returns>
    /// <exception cref="WorkflowCompilationException">The compiler rejected the graph.</exception>
    public async Task<IReadOnlyList<CompiledGraph>> CompileAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (IsCompiled) return graphs;

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsCompiled) return graphs;

            try
            {
                var compiler = new CompilerViewModel();
                graphs = await compiler.CompileAsync(
                    Entry,
                    Options.Role,
                    ct,
                    Options.RouteKeyResolver,
                    Options.ConfigureContext).ConfigureAwait(false);
                compiled = true;
                return graphs;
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
                        Entry,
                        exception),
                });
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Compiles if needed, then runs the first compiled graph in a fresh run scope.</summary>
    /// <param name="ct">Cancels compilation and the run.</param>
    /// <returns>How the run ended.</returns>
    public async Task<RunOutcome> RunAsync(CancellationToken ct = default)
    {
        await CompileAsync(ct).ConfigureAwait(false);
        if (graphs.Count == 0)
        {
            throw new WorkflowCompilationException(new[]
            {
                new WorkflowCompilationError("NoGraph", "The compilation produced no graph.", Entry),
            });
        }

        return await RunAsync(graphs[0], ct).ConfigureAwait(false);
    }

    /// <summary>Runs one compiled graph in a fresh run scope.</summary>
    /// <param name="graph">The graph to drive.</param>
    /// <param name="ct">Cancels the run.</param>
    /// <returns>How the run ended.</returns>
    public async Task<RunOutcome> RunAsync(CompiledGraph graph, CancellationToken ct = default)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));
        ThrowIfDisposed();

        using var run = WorkflowApp.CreateRun(Tree);
        await new RuntimeEngine().RunAsync(graph, run.Context, ct).ConfigureAwait(false);
        return (run.Context as IRunProgress)?.Outcome ?? RunOutcome.Unknown;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        compiled = false;
        graphs = Array.Empty<CompiledGraph>();
    }

#if NET8_0_OR_GREATER
    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
#endif

    private void ThrowIfDisposed()
    {
        if (disposed) throw new ObjectDisposedException(nameof(WorkflowCompilation));
    }
}
