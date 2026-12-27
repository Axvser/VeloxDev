using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

// 手动实现 ITickableOrder 的行为：在第一次 Update 时把名字写进共享记录。
internal sealed class OrderProbe(int order, string name, Action<string> record) : ITickable, ITickableOrder
{
    private int _recorded;

    public int Order => order;

    public void InitializeTickable()
    {
    }

    public void CloseTickable()
    {
    }

    public void InvokeAwake()
    {
    }

    public void InvokeStart()
    {
    }

    public void InvokeUpdate(FrameEventArgs e)
    {
        if (Interlocked.Exchange(ref _recorded, 1) == 0) record(name);
    }

    public void InvokeLateUpdate(FrameEventArgs e)
    {
    }

    public void InvokeFixedUpdate(FrameEventArgs e)
    {
    }

    public void InvokeFixedBatch(FixedBatchEventArgs e)
    {
    }
}
