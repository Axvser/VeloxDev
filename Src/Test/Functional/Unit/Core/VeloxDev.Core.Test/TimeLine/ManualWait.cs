using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

internal sealed class ManualWait : ITimerWait
{
    private readonly object _gate = new();
    private Action? _callback;
    private bool _armed;

    public int ScheduleCount { get; private set; }
    public TimeSpan LastInterval { get; private set; }

    public void Schedule(TimeSpan interval, Action callback)
    {
        lock (_gate)
        {
            ScheduleCount++;
            LastInterval = interval;
            _callback = callback;
            _armed = true;
        }
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _callback = null;
            _armed = false;
        }
    }

    public void Dispose() => Cancel();

    public bool IsArmed
    {
        get { lock (_gate) return _armed; }
    }

    public bool Fire()
    {
        Action? callback;
        lock (_gate)
        {
            if (!_armed) return false;
            callback = _callback;
            _callback = null;
            _armed = false;
        }

        callback?.Invoke();
        return true;
    }
}
