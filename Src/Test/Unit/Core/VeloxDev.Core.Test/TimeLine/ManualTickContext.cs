using System.Collections.Concurrent;

namespace VeloxDev.Core.Test.TimeLine;

// 手动单线程宿主上下文：Post 只入队，由测试在自己的线程上 RunPending。
internal sealed class ManualTickContext : SynchronizationContext
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
    private int _postCount;
    private int _runCount;

    public int PendingCount => _pending.Count;

    public int PostCount => Volatile.Read(ref _postCount);

    public int RunCount => Volatile.Read(ref _runCount);

    public override void Post(SendOrPostCallback d, object? state)
    {
        Interlocked.Increment(ref _postCount);
        _pending.Enqueue((d, state));
    }

    public int RunPending()
    {
        var ran = 0;
        while (_pending.TryDequeue(out var item))
        {
            Interlocked.Increment(ref _runCount);
            item.Callback(item.State);
            ran++;
        }
        return ran;
    }
}
