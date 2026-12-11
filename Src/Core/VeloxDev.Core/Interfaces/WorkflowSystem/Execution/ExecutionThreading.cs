namespace VeloxDev.WorkflowSystem;

/// <summary>How a run schedules the node bodies it drives.</summary>
/// <remarks>
/// <para>
/// <see cref="ThreadPool"/> is an explicit opt-in. The framework may run node bodies concurrently on the thread
/// pool; the node author owns thread safety and any UI marshalling. There is no per-node marker, no detection and
/// no capability check — a node that touches UI state from its body is responsible for returning to the right
/// thread itself.
/// </para>
/// <para>
/// Framework-owned work stays on the host's captured <see cref="System.Threading.SynchronizationContext"/>:
/// observations, output registration, checkpoints, error records and cancellation. Only the body of
/// <c>INodeHelper.ReceiveAsync</c> is offloaded.
/// </para>
/// </remarks>
public enum ExecutionThreading
{
    /// <summary>
    /// No thread-pool offload. Branches are interleaved async operations on the host's context — the pre-existing
    /// behavior and the default.
    /// </summary>
    Inline = 0,

    /// <summary>
    /// Node bodies may run concurrently through <c>Task.Run</c>. The run author owns thread safety and UI affinity.
    /// </summary>
    ThreadPool = 1,
}
