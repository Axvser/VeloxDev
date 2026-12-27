namespace VeloxDev.TimeLine;

/// <summary>
/// The thread a tickable behaviour's hooks run on.
/// </summary>
/// <remarks>
/// The default is <see cref="Owner"/>, which keeps hook code on the thread that owns the behaviour so it can touch
/// host-bound state without marshaling itself. <see cref="Background"/> keeps the dedicated pump thread / async
/// continuation behaviour the channel had before owner-thread execution was added.
/// </remarks>
public enum TickThreadMode
{
    /// <summary>
    /// Runs hooks on the synchronization context captured when the behaviour was registered, falling back to the
    /// drive thread when no context was captured.
    /// </summary>
    Owner = 0,

    /// <summary>
    /// Runs hooks on the channel's pump thread / async continuation (or the host frame callback thread when a host
    /// driver is attached).
    /// </summary>
    Background = 1,
}
