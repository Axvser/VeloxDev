using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

internal sealed class FakeWait : ITimerWait
{
    public int ScheduleCount;
    public int CancelCount;
    public int DisposeCount;
    public TimeSpan LastInterval;
    public Action? Pending;
    public bool Armed;

    public void Schedule(TimeSpan interval, Action callback)
    {
        ScheduleCount++;
        LastInterval = interval;
        Pending = callback;
        Armed = true;
    }

    public void Cancel()
    {
        CancelCount++;
        Pending = null;
        Armed = false;
    }

    public void Dispose()
    {
        DisposeCount++;
        Pending = null;
        Armed = false;
    }

    public void Fire()
    {
        if (!Armed) return;
        var callback = Pending;
        Pending = null;
        Armed = false;
        callback?.Invoke();
    }
}
