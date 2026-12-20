#if NET5_0_OR_GREATER
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace VeloxDev.Timing;

// 一条采样循环复用一个等待对象和一次取消登记，避免 Task.Delay 每次等待都分配。
// 优先交给进程级高分辨率调度器 PreciseTimerScheduler；旧 Windows 上它不可用，回退到 System.Threading.Timer。
internal class PreciseTimerWait : IDisposable, IThreadPoolWorkItem
{
    private readonly PreciseTimerScheduler? _scheduler;
    private readonly PreciseTimerScheduler.Entry? _entry;
    private readonly Timer? _timer;
    private Action? _continuation;
    private CancellationTokenRegistration _registration;
    private bool _tokenBound;
    private volatile bool _disposed;

    internal PreciseTimerWait() : this(PreciseTimerScheduler.Instance)
    {
    }

    // 测试与无法建调度器的宿主可以显式传入 null，直接走 System.Threading.Timer 回退路径。
    internal PreciseTimerWait(PreciseTimerScheduler? scheduler)
    {
        _scheduler = scheduler;
        if (_scheduler is not null)
        {
            _entry = new PreciseTimerScheduler.Entry { Owner = this };
        }
        else
        {
            _timer = new Timer(
                static state => ((PreciseTimerWait)state!).Fire(),
                this,
                Timeout.Infinite,
                Timeout.Infinite);
        }
    }

    // 安排下一次唤醒：不阻塞调用线程，间隔必须大于零时才真正装表。
    internal void Schedule(Action continuation, TimeSpan interval, CancellationToken token)
    {
        if (continuation is null)
        {
            throw new ArgumentNullException(nameof(continuation));
        }

        if (_disposed || !TryBindToken(token))
        {
            continuation();
            return;
        }

        Volatile.Write(ref _continuation, continuation);

        if (interval <= TimeSpan.Zero)
        {
            Fire();
            return;
        }

        if (_scheduler is not null)
        {
            var delta = TimeConversion.SpanToTicks(interval, TimeConversion.DefaultTicksPerSecond);
            if (delta <= 0) delta = 1;
            _scheduler.Schedule(_entry!, Stopwatch.GetTimestamp() + delta);
        }
        else
        {
            _timer!.Change(interval, Timeout.InfiniteTimeSpan);
        }

        // 关掉「令牌已登记、续体还没挂上」时被取消的窗口。
        if (token.IsCancellationRequested)
        {
            Fire();
        }
    }

    internal Wait Await(TimeSpan interval, CancellationToken token) => new(this, interval, token);

    // 调度线程只负责投递，业务续体在线程池上跑，不占住调度线程。
    internal void OnSchedulerDue()
    {
        if (_disposed || Volatile.Read(ref _continuation) is null) return;
        ThreadPool.UnsafeQueueUserWorkItem((IThreadPoolWorkItem)this, preferLocal: false);
    }

    void IThreadPoolWorkItem.Execute()
    {
        if (_disposed) return;
        Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }

    private bool TryBindToken(CancellationToken token)
    {
        if (_tokenBound)
        {
            return !token.IsCancellationRequested;
        }

        _tokenBound = true;
        if (!token.CanBeCanceled || token.IsCancellationRequested)
        {
            return !token.IsCancellationRequested;
        }

        _registration = token.Register(static state => ((PreciseTimerWait)state!).Fire(), this);
        return true;
    }

    private void Fire()
    {
        if (_disposed) return;

        // 先取消装表，再唤醒：续体可能马上安排下一次等待，那时会被重新插入堆。
        _scheduler?.Cancel(_entry!);
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }

    // 取消尚未触发的等待并丢弃续体，不放行它；适配器 pacer 重新装表时用。
    internal void CancelPending()
    {
        if (_disposed) return;
        _scheduler?.Cancel(_entry!);
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        Interlocked.Exchange(ref _continuation, null);
    }

    // 等待中的续体被放行而不是丢弃：丢掉会让循环永远停在没有异常的那一次 await 上。
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _registration.Dispose();
        _scheduler?.Cancel(_entry!);
        _timer?.Dispose();

        Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }

    // 只实现 INotifyCompletion，让 builder 继续流动调用方的 ExecutionContext。
    internal readonly struct Wait(PreciseTimerWait wait, TimeSpan interval, CancellationToken token) : INotifyCompletion
    {
        public Wait GetAwaiter() => this;

        public bool IsCompleted => false;

        public void GetResult() => token.ThrowIfCancellationRequested();

        public void OnCompleted(Action continuation) => wait.Schedule(continuation, interval, token);
    }
}
#else
using System.Runtime.CompilerServices;

namespace VeloxDev.Timing;

// 老 TFM 没有 IThreadPoolWorkItem / UnsafeQueueUserWorkItem，保留逐实例等待：Windows 高分辨率可等待定时器，
// 其它平台回退到 System.Threading.Timer。
internal class PreciseTimerWait : IDisposable
{
    private readonly Timer? _timer;
    private readonly PreciseWaitableTimer? _precise;
    private RegisteredWaitHandle? _registeredWait;
    private Timer? _fallbackTimer;
    private Action? _continuation;
    private CancellationTokenRegistration _registration;
    private bool _tokenBound;
    private bool _disposed;

    internal PreciseTimerWait()
    {
        _precise = PreciseWaitableTimer.TryCreate();
        if (_precise is not null)
        {
            // 常驻注册：同步定时器被等待后自动复位，回调返回后线程池等待会自动重新挂上。
            _registeredWait = ThreadPool.RegisterWaitForSingleObject(
                _precise,
                static (state, _) => ((PreciseTimerWait)state!).Fire(),
                this,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        else
        {
            _timer = new Timer(
                static state => ((PreciseTimerWait)state!).Fire(),
                this,
                Timeout.Infinite,
                Timeout.Infinite);
        }
    }

    internal void Schedule(Action continuation, TimeSpan interval, CancellationToken token)
    {
        if (continuation is null)
        {
            throw new ArgumentNullException(nameof(continuation));
        }

        if (_disposed || !TryBindToken(token))
        {
            continuation();
            return;
        }

        Volatile.Write(ref _continuation, continuation);

        if (interval <= TimeSpan.Zero)
        {
            Fire();
            return;
        }

        if (_precise is not null)
        {
            if (_precise.Arm(interval))
            {
                _fallbackTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            else
            {
                (_fallbackTimer ??= new Timer(
                    static state => ((PreciseTimerWait)state!).Fire(),
                    this,
                    Timeout.Infinite,
                    Timeout.Infinite)).Change(interval, Timeout.InfiniteTimeSpan);
            }
        }
        else
        {
            _timer!.Change(interval, Timeout.InfiniteTimeSpan);
        }

        if (token.IsCancellationRequested)
        {
            Fire();
        }
    }

    internal Wait Await(TimeSpan interval, CancellationToken token) => new(this, interval, token);

    private bool TryBindToken(CancellationToken token)
    {
        if (_tokenBound)
        {
            return !token.IsCancellationRequested;
        }

        _tokenBound = true;
        if (!token.CanBeCanceled || token.IsCancellationRequested)
        {
            return !token.IsCancellationRequested;
        }

        _registration = token.Register(static state => ((PreciseTimerWait)state!).Fire(), this);
        return true;
    }

    private void Fire()
    {
        if (_disposed) return;

        if (_precise is not null) _precise.Cancel();
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        _fallbackTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }

    internal void CancelPending()
    {
        if (_disposed) return;
        if (_precise is not null) _precise.Cancel();
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        _fallbackTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        Interlocked.Exchange(ref _continuation, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _registration.Dispose();
        _registeredWait?.Unregister(null);
        _registeredWait = null;
        _timer?.Dispose();
        _fallbackTimer?.Dispose();
        _precise?.Dispose();

        Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }

    internal readonly struct Wait(PreciseTimerWait wait, TimeSpan interval, CancellationToken token) : INotifyCompletion
    {
        public Wait GetAwaiter() => this;

        public bool IsCompleted => false;

        public void GetResult() => token.ThrowIfCancellationRequested();

        public void OnCompleted(Action continuation) => wait.Schedule(continuation, interval, token);
    }
}
#endif
