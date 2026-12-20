using System;
using System.Threading;

namespace VeloxDev.AI.Sessions;

/// <summary>Restores the previous session context when disposed.</summary>
internal sealed class SessionLease(AgentSessionRouter router, AgentSessionContext? previous) : IDisposable
{
    private AgentSessionRouter? _router = router;

    public void Dispose()
    {
        var current = Interlocked.Exchange(ref _router, null);
        if (current is not null) current.RestoreCurrent(previous);
    }
}
