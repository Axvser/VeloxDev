namespace VeloxDev.Core.Test.TimeLine;

// 零分配的手动宿主上下文：Post 只写入预分配环形槽，由调用线程 RunPending 执行。
// 另提供 Post 调用线程上的分配观测：按线程记录两次 Post 之间的分配，用来量 owner 泵线程的逐帧成本。
internal sealed class ZeroAllocTickContext : SynchronizationContext
{
    private const int Capacity = 64;

    private readonly object _gate = new();
    private readonly SendOrPostCallback?[] _callbacks = new SendOrPostCallback?[Capacity];
    private readonly object?[] _states = new object?[Capacity];
    private int _head;
    private int _tail;
    private int _count;
    private int _postCount;
    private int _runCount;
    private readonly int[] _postThreadIds = new int[64];
    private readonly long[] _postThreadBytes = new long[64];
    private int _postThreadCount;
    private long _postThreadAllocated;
    private int _postAllocationCount;

    public int PendingCount
    {
        get
        {
            lock (_gate) return _count;
        }
    }

    public int PostCount
    {
        get
        {
            lock (_gate) return _postCount;
        }
    }

    public int RunCount
    {
        get
        {
            lock (_gate) return _runCount;
        }
    }

    public long PostThreadAllocated
    {
        get
        {
            lock (_gate) return _postThreadAllocated;
        }
    }

    public int PostAllocationCount
    {
        get
        {
            lock (_gate) return _postAllocationCount;
        }
    }

    // 重新进入测量窗口：每个已知线程的下次 Post 重新记基线，避免把上一轮的尾巴算进来。
    public void ResetPostDiagnostics()
    {
        lock (_gate)
        {
            _postThreadAllocated = 0;
            _postAllocationCount = 0;
            for (var i = 0; i < _postThreadCount; i++)
                _postThreadBytes[i] = long.MinValue;
        }
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        var threadId = Environment.CurrentManagedThreadId;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        lock (_gate)
        {
            var index = -1;
            for (var i = 0; i < _postThreadCount; i++)
            {
                if (_postThreadIds[i] == threadId)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                if (_postThreadCount < _postThreadIds.Length)
                {
                    index = _postThreadCount++;
                    _postThreadIds[index] = threadId;
                    _postThreadBytes[index] = long.MinValue;
                }
            }

            if (index >= 0)
            {
                if (_postThreadBytes[index] != long.MinValue)
                {
                    var delta = allocated - _postThreadBytes[index];
                    if (delta != 0)
                    {
                        _postThreadAllocated += delta;
                        _postAllocationCount++;
                    }
                }

                _postThreadBytes[index] = allocated;
            }

            if (_count == _callbacks.Length)
                throw new InvalidOperationException("ZeroAllocTickContext queue overflow.");
            _callbacks[_tail] = d;
            _states[_tail] = state;
            _tail = (_tail + 1) % _callbacks.Length;
            _count++;
            _postCount++;
        }
    }

    public int RunPending()
    {
        var ran = 0;
        while (true)
        {
            SendOrPostCallback callback;
            object? state;
            lock (_gate)
            {
                if (_count == 0) break;
                callback = _callbacks[_head]!;
                state = _states[_head];
                _callbacks[_head] = null;
                _states[_head] = null;
                _head = (_head + 1) % _callbacks.Length;
                _count--;
                _runCount++;
            }

            callback(state);
            ran++;
        }

        return ran;
    }
}
