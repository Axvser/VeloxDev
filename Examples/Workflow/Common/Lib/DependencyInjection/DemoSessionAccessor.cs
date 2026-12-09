using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.Sessions;
using VeloxDev.WorkflowSystem;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's session metadata: a stand-in for a real host's user/tenant lookup. It is what
/// <see cref="AgentSessionContext.Metadata"/> carries to every later session seam.
/// </summary>
public sealed class DemoSessionAccessor : IAgentSessionAccessor
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<string, object?>?> GetMetadataAsync(
        object? nativeSession, ITreeComponent tree, CancellationToken cancellationToken)
        => new(new Dictionary<string, object?>
        {
            ["user"] = "demo-user",
            ["tenant"] = "local",
        });
}
