using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Drives one node: gate, receive, report, output registration, retry and failure handling.
/// </summary>
/// <remarks>
/// This is the extracted node-driving seam. The default implementation is the behavior the plan executor uses, so a
/// custom driver only replaces the policy, not the surrounding graph execution.
/// </remarks>
public interface INodeDriver
{
    /// <summary>Drives <paramref name="node"/> once.</summary>
    /// <param name="node">The node to drive.</param>
    /// <param name="entry">The graph entry that started this run, when known.</param>
    /// <param name="context">The runtime session.</param>
    /// <param name="plan">The node's general-plan entry; the plan executor always supplies it. <see langword="null"/>
    /// is the compatibility shape for a caller that drives a node without a plan.</param>
    /// <param name="ct">Cancels the drive.</param>
    /// <returns>The drive outcome.</returns>
    Task<NodeDriveResult> DriveAsync(
        INodeComponent node,
        INodeComponent? entry,
        IRuntimeContext context,
        NodePlan? plan,
        CancellationToken ct);
}
