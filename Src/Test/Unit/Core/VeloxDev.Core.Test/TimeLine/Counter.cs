using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TimeLine;

internal sealed class Counter : ITickable
{
    public int Calls;

    public void InitializeTickable() { }
    public void CloseTickable() { }
    public void InvokeAwake() { }
    public void InvokeStart() { }
    public void InvokeUpdate(FrameEventArgs e) => Interlocked.Increment(ref Calls);
    public void InvokeLateUpdate(FrameEventArgs e) { }
    public void InvokeFixedUpdate(FrameEventArgs e) => Interlocked.Increment(ref Calls);
    public void InvokeFixedBatch(FixedBatchEventArgs e) => Interlocked.Increment(ref Calls);
}
