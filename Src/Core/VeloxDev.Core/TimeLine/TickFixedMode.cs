namespace VeloxDev.TimeLine;

/// <summary>
/// How a tick channel delivers due fixed steps to its behaviours.
/// </summary>
/// <remarks>
/// The mode is channel-wide and defaults to <see cref="Step"/>. <see cref="Step"/> delivers one
/// <see cref="ITickable.InvokeFixedUpdate"/> call per fixed step; <see cref="Batch"/> delivers every step owed by
/// one pump wake through a single <see cref="ITickable.InvokeFixedBatch"/> call.
/// </remarks>
public enum TickFixedMode
{
    /// <summary>Delivers one <see cref="ITickable.InvokeFixedUpdate"/> call per fixed step.</summary>
    Step = 0,

    /// <summary>Delivers all fixed steps owed by one pump wake as one <see cref="ITickable.InvokeFixedBatch"/> call.</summary>
    Batch = 1,
}
