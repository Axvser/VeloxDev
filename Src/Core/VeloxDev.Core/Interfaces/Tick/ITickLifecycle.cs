namespace VeloxDev.TimeLine;

/// <summary>
/// Optional removal hook for an <see cref="ITick"/>.
/// </summary>
/// <remarks>
/// <para>
/// Registration settlement runs <see cref="ITick.InvokeAwake"/>; <see cref="ITick.InvokeStart"/> runs
/// later, just before the behaviour's first frame stages. Removal settlement runs
/// <see cref="InvokeExit"/>, and only then removes the behaviour from the channel.
/// </para>
/// <para>
/// Stopping, restarting or pausing a channel does not call this hook: registered behaviours survive a restart. An
/// exception thrown by the hook is isolated and reported through the channel's error reporting without stopping the
/// loop or skipping the rest of the settlement.
/// </para>
/// </remarks>
public interface ITickLifecycle
{
    /// <summary>Runs during removal settlement, before the behaviour leaves dispatch.</summary>
    void InvokeExit();
}
