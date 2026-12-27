namespace VeloxDev.TimeLine;

/// <summary>An object the tick loop drives through the awake, start and update stages.</summary>
/// <seealso cref="ITickableOrder"/>
/// <seealso cref="ITickableLifecycle"/>
public interface ITickable
{
    /// <summary>Registers this object with the tick loop.</summary>
    void InitializeTickable();

    /// <summary>Unregisters this object from the tick loop.</summary>
    void CloseTickable();

    /// <summary>Runs the awake stage.</summary>
    void InvokeAwake();

    /// <summary>Runs the start stage.</summary>
    void InvokeStart();

    /// <summary>Runs the update stage for <paramref name="e"/>.</summary>
    void InvokeUpdate(FrameEventArgs e);

    /// <summary>Runs the late-update stage for <paramref name="e"/>.</summary>
    void InvokeLateUpdate(FrameEventArgs e);

    /// <summary>Runs the fixed-update stage for <paramref name="e"/> when the channel runs in <see cref="TickFixedMode.Step"/> mode.</summary>
    /// <remarks>
    /// Called once per delivered fixed step; ignored in <see cref="TickFixedMode.Batch"/> mode, where
    /// <see cref="InvokeFixedBatch"/> runs instead.
    /// </remarks>
    void InvokeFixedUpdate(FrameEventArgs e);

    /// <summary>Runs the fixed-batch stage for <paramref name="e"/> when the channel runs in <see cref="TickFixedMode.Batch"/> mode.</summary>
    /// <remarks>
    /// Called once per pump wake with every fixed step owed by that wake; ignored in <see cref="TickFixedMode.Step"/>
    /// mode. Generated behaviours always implement both fixed hooks, so changing a channel's mode does not require
    /// moving hook code.
    /// </remarks>
    void InvokeFixedBatch(FixedBatchEventArgs e);
}
