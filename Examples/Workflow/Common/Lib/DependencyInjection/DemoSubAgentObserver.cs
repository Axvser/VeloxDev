using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Sessions;

namespace Demo.DependencyInjection;

/// <summary>The demo's sub-agent lifecycle tap: spawn, completion and failure are written to the debug output.</summary>
public sealed class DemoSubAgentObserver : ISubAgentObserver
{
    private static int events;

    /// <summary>How many sub-agent lifecycle observations this process has seen.</summary>
    public static int Events => Volatile.Read(ref events);

    /// <inheritdoc />
    public ValueTask OnEventAsync(SubAgentObservation observation, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref events);
        Debug.WriteLine($"[demo-subagent] {observation.State} {observation.Id[..Math.Min(8, observation.Id.Length)]}");
        return default;
    }
}
