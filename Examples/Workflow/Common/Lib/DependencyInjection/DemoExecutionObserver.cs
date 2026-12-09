using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace Demo.DependencyInjection;

/// <summary>
/// A run-scoped observer registered by the demo: it proves <c>RuntimeServices</c> reaches Agent-started runs
/// and writes the run's timeline where the demo's debug output can see it.
/// </summary>
/// <remarks>
/// The observer runs on the engine's driving thread, so it deliberately touches no UI collection. The
/// session's own observer still feeds the run rows; this one is composed alongside it.
/// </remarks>
public sealed class DemoExecutionObserver : IExecutionObserver
{
    private static int count;

    /// <summary>How many observations this process has seen, for a quick smoke check from the demo.</summary>
    public static int Count => Volatile.Read(ref count);

    /// <inheritdoc />
    public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref count);
        Debug.WriteLine($"[demo-observer] {observation.Kind} {observation.Node?.GetType().Name ?? "run"} {observation.Detail}");
        return Task.CompletedTask;
    }
}
