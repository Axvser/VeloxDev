using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's tool tap: full <see cref="ToolInvocation"/> (arguments included) before a call and the result
/// after it. It passes both through unchanged.
/// </summary>
public sealed class DemoToolInterceptor : IAgentToolInterceptor
{
    private static int calls;

    /// <summary>How many tool calls this process has intercepted.</summary>
    public static int Calls => Volatile.Read(ref calls);

    /// <inheritdoc />
    public ValueTask<ToolInvocation> BeforeAsync(
        AgentSessionContext session, ToolInvocation invocation, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref calls);
        Debug.WriteLine($"[demo-tool] {invocation.RequiredPermissions} {invocation.Name} {invocation.Arguments.Count} arg(s)");
        return new(invocation);
    }

    /// <inheritdoc />
    public ValueTask<object?> AfterAsync(
        AgentSessionContext session, ToolInvocation invocation, AgentToolResult result, CancellationToken cancellationToken)
    {
        Debug.WriteLine($"[demo-tool] {invocation.Name} → {result.Outcome} in {result.Elapsed.TotalMilliseconds:F0} ms");
        return new(result.Result);
    }
}
