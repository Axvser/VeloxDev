namespace VeloxDev.Core.Test.TimeLine;

// 零分配的内联宿主上下文：Post 直接在调用线程执行回调，用来把同步编组路径的分配压到调用方线程上。
internal sealed class InlineTickContext : SynchronizationContext
{
    public int PostCount { get; private set; }

    public override void Post(SendOrPostCallback d, object? state)
    {
        PostCount++;
        d(state);
    }
}
