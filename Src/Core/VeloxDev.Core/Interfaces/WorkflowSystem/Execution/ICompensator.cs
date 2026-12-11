using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Undoes the effect one node produced when a run resets or ends badly.</summary>
/// <remarks>
/// <para>
/// <b>This is the per-node implementation of compensation.</b> The run-wide host callback stays
/// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCompensation"/>; a node that wants to undo its own
/// effect implements this interface (or its helper does). Component first, helper second, exactly like signal
/// handling: <c>node as ICompensator ?? node.GetHelper() as ICompensator</c>. The component wins. The two seams are
/// mutually exclusive: a node resolved here is compensated once, and the run-wide callback does not see it.
/// </para>
/// <para>
/// A compensated node is re-driven in the new epoch, so an implementation must be safe to call more than once after
/// a crash. <see cref="CompensationRecord.PassEpoch"/> and <see cref="CompensationRecord.NodeKey"/> are the stable
/// identity to deduplicate externally. A compensation that throws is logged and the rest still run; the original
/// failure stays the headline.
/// </para>
/// </remarks>
public interface ICompensator
{
    /// <summary>Undoes the effect described by <paramref name="context"/>.</summary>
    /// <param name="context">The record, the node and the runtime session.</param>
    /// <param name="cancellationToken">
    /// The compensation's own token. It is never the run's — after a cancellation that one is already cancelled.
    /// </param>
    Task CompensateAsync(CompensationContext context, CancellationToken cancellationToken);
}
