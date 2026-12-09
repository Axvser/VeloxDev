namespace VeloxDev.WorkflowSystem;


/// <summary>
/// Optional node-drive behaviour. The container-aware node helper resolves it once when installed and falls back
/// to the standard helper when no registration exists.
/// </summary>
public interface INodeReceiveBehavior
{
    /// <summary>Drives one node receive; return the value to chain downstream.</summary>
    System.Threading.Tasks.Task<object?> ReceiveAsync(
        INodeHelper helper,
        ITaskContext context,
        System.Threading.CancellationToken cancellationToken);
}
