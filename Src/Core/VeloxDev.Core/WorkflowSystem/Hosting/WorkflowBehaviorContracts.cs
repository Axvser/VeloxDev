namespace VeloxDev.WorkflowSystem;

/// <summary>Optional graph-scoped behaviour attached to a tree helper after it is installed.</summary>
public interface ITreeBehavior
{
    /// <summary>Called once after the tree helper is installed.</summary>
    void Attach(ITreeHelper helper, ITreeComponent tree);

    /// <summary>Called once before the tree helper is uninstalled.</summary>
    void Detach(ITreeHelper helper, ITreeComponent tree);
}

/// <summary>Optional graph-scoped behaviour attached to a slot helper after it is installed.</summary>
public interface ISlotBehavior
{
    /// <summary>Called once after the slot helper is installed.</summary>
    void Attach(ISlotHelper helper, ISlotComponent slot);

    /// <summary>Called once before the slot helper is uninstalled.</summary>
    void Detach(ISlotHelper helper, ISlotComponent slot);
}

/// <summary>Optional graph-scoped behaviour attached to a link helper after it is installed.</summary>
public interface ILinkBehavior
{
    /// <summary>Called once after the link helper is installed.</summary>
    void Attach(ILinkHelper helper, ILinkComponent link);

    /// <summary>Called once before the link helper is uninstalled.</summary>
    void Detach(ILinkHelper helper, ILinkComponent link);
}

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
