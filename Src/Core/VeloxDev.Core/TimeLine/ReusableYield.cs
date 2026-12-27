using System.Runtime.CompilerServices;

namespace VeloxDev.TimeLine;

// 异步泵零等待或竞争时让出一次的复用等待对象：有同步上下文就投回上下文，否则进线程池；
// 同一个等待对象可反复 await，避免每次 Task.Yield 的分配。
internal sealed class ReusableYield : INotifyCompletion
#if NET5_0_OR_GREATER
    , IThreadPoolWorkItem
#endif
{
    private readonly object _gate = new();
    private readonly SendOrPostCallback _postCallback;
    private Action? _continuation;
    private SynchronizationContext? _context;
    private bool _running;
    private bool _queued;

#if !NET5_0_OR_GREATER
    private static readonly WaitCallback DispatchCallback =
        static state => ((ReusableYield)state!).ExecuteCore();
#endif

    internal ReusableYield()
    {
        _postCallback = PostToContext;
    }

    internal ReusableYield GetAwaiter() => this;

    internal bool IsCompleted => false;

    internal void GetResult()
    {
    }

    void INotifyCompletion.OnCompleted(Action continuation)
    {
        var context = SynchronizationContext.Current;
        bool dispatch;
        lock (_gate)
        {
            _continuation = continuation;
            _context = context;
            dispatch = !_running && !_queued;
            if (dispatch) _queued = true;
        }

        if (dispatch) Queue(context);
    }

    private void Queue(SynchronizationContext? context)
    {
        if (context is not null)
        {
            context.Post(_postCallback, this);
            return;
        }

#if NET5_0_OR_GREATER
        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
#else
        ThreadPool.UnsafeQueueUserWorkItem(DispatchCallback, this);
#endif
    }

    private void PostToContext(object? state) => ExecuteCore();

    private void ExecuteCore()
    {
        Action? continuation;
        lock (_gate)
        {
            _queued = false;
            _running = true;
            continuation = _continuation;
            _continuation = null;
        }

        if (continuation is not null)
            continuation();

        bool reschedule;
        SynchronizationContext? context;
        lock (_gate)
        {
            _running = false;
            // 续体在本工作项执行期间又 await 了一次让出：当前执行结束后重新排队，避免同一工作项重叠执行。
            reschedule = _continuation is not null && !_queued;
            if (reschedule) _queued = true;
            context = _context;
        }

        if (reschedule) Queue(context);
    }

#if NET5_0_OR_GREATER
    void IThreadPoolWorkItem.Execute() => ExecuteCore();
#endif
}
