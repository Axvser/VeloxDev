using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

internal sealed class FakeScheduler : ITimerWaitScheduler
{
    public int CreateCount;
    public FakeWait Last = null!;

    public ITimerWait CreateWait()
    {
        CreateCount++;
        return Last = new FakeWait();
    }
}
