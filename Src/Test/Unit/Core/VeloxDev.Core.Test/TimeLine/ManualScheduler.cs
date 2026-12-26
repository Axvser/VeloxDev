using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

internal sealed class ManualScheduler : ITimerWaitScheduler
{
    private readonly object _gate = new();
    private readonly List<ManualWait> _waits = [];

    public ITimerWait CreateWait()
    {
        var wait = new ManualWait();
        lock (_gate) _waits.Add(wait);
        return wait;
    }

    public ManualWait[] Snapshot()
    {
        lock (_gate) return [.. _waits];
    }
}
