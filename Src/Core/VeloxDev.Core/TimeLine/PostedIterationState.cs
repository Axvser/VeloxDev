using System.Runtime.CompilerServices;

namespace VeloxDev.TimeLine;

// 投递到 owner 上下文的迭代状态：宿主驱动按会话、owner 内置泵按泵各持有一个并在帧间复用。
// 同一次只允许一个待执行迭代；owner 泵把完成信号做成可重复 await 的对象，完成时把续体交回线程池，
// 从而不创建 TaskCompletionSource/Task 或回调闭包。
internal sealed class PostedIterationState : INotifyCompletion
#if NET5_0_OR_GREATER
    , IThreadPoolWorkItem
#endif
{
    internal readonly long Generation;
    internal readonly CancellationToken Token;
    internal readonly bool AwaitsCompletion;

    private readonly object _gate = new();
    private Action? _continuation;
    private TimeSpan _result;
    private volatile bool _completed;
    private volatile bool _canceled;

#if !NET5_0_OR_GREATER
    private static readonly WaitCallback DispatchCallback =
        static state => ((PostedIterationState)state!).RunContinuation();
#endif

    internal PostedIterationState(long generation, CancellationToken token, bool awaitsCompletion)
    {
        Generation = generation;
        Token = token;
        AwaitsCompletion = awaitsCompletion;
    }

    // 每次投递前清掉上一轮的完成态与续体；只有 owner 泵等待完成后才会进入下一轮。
    internal void ResetWait()
    {
        lock (_gate)
        {
            _continuation = null;
            _result = default;
            _canceled = false;
            _completed = false;
        }
    }

    internal void Complete(TimeSpan result)
    {
        bool dispatch = false;
        lock (_gate)
        {
            if (_completed) return;
            _result = result;
            _completed = true;
            dispatch = _continuation is not null;
        }

        if (dispatch) QueueContinuation();
    }

    internal void Cancel()
    {
        bool dispatch = false;
        lock (_gate)
        {
            if (_completed) return;
            _canceled = true;
            _completed = true;
            dispatch = _continuation is not null;
        }

        if (dispatch) QueueContinuation();
    }

    internal PostedIterationState GetAwaiter() => this;

    internal bool IsCompleted => _completed;

    internal TimeSpan GetResult()
    {
        lock (_gate)
        {
            if (_canceled) throw new OperationCanceledException();
            return _result;
        }
    }

    void INotifyCompletion.OnCompleted(Action continuation)
    {
        bool dispatch = false;
        lock (_gate)
        {
            _continuation = continuation;
            // 完成发生在登记续体之前：由这里排出去，等待方不能漏掉唤醒。
            dispatch = _completed;
        }

        if (dispatch) QueueContinuation();
    }

    private void QueueContinuation()
    {
#if NET5_0_OR_GREATER
        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
#else
        ThreadPool.UnsafeQueueUserWorkItem(DispatchCallback, this);
#endif
    }

    private void RunContinuation()
    {
        Action? continuation;
        lock (_gate)
        {
            continuation = _continuation;
            _continuation = null;
        }

        continuation?.Invoke();
    }

#if NET5_0_OR_GREATER
    void IThreadPoolWorkItem.Execute() => RunContinuation();
#endif
}
