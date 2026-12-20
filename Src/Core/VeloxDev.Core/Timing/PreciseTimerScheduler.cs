#if NET5_0_OR_GREATER
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VeloxDev.Timing;

// 进程级高分辨率定时调度器：一条后台线程、一个最小堆，所有 PreciseTimerWait 共用。
// Windows 用高分辨率可等待定时器 + 信号事件等待最早截止点；Unix 用 Monitor.Wait 粗等 + 最后一段
// Thread.Sleep 精确收尾（Linux 的 Thread.Sleep 走 nanosleep，亚毫秒精度）。
// 到期条目交线程池执行，调度线程本身不做业务回调。
internal sealed class PreciseTimerScheduler
{
    internal sealed class Entry
    {
        internal PreciseTimerWait Owner = null!;
        internal long Deadline;
        internal int HeapIndex = -1;
    }

    private static readonly Lazy<PreciseTimerScheduler?> LazyInstance = new(
        Create,
        LazyThreadSafetyMode.ExecutionAndPublication);

    internal static PreciseTimerScheduler? Instance => LazyInstance.Value;

    private readonly object _gate = new();
    private readonly bool _isWindows;
    private readonly PreciseWaitableTimer? _winTimer;
    private readonly AutoResetEvent? _signal;
    private readonly IntPtr[]? _winHandles;
    private Entry[] _heap = new Entry[16];
    private int _count;

    private static PreciseTimerScheduler? Create()
    {
        if (!ShouldCreate(OperatingSystem.IsBrowser())) return null;

        if (OperatingSystem.IsWindows())
        {
            var timer = PreciseWaitableTimer.TryCreate();
            return timer is null ? null : new PreciseTimerScheduler(timer);
        }

        return new PreciseTimerScheduler(null);
    }

    // 浏览器 WASM 单线程没有 Thread：调度器不可用，PreciseTimerWait 退回 System.Threading.Timer。
    internal static bool ShouldCreate(bool isBrowser) => !isBrowser;

    private PreciseTimerScheduler(PreciseWaitableTimer? winTimer)
    {
        _isWindows = winTimer is not null;
        _winTimer = winTimer;
        if (_isWindows)
        {
            _signal = new AutoResetEvent(false);
            _winHandles =
            [
                winTimer!.SafeWaitHandle.DangerousGetHandle(),
                _signal.SafeWaitHandle.DangerousGetHandle(),
            ];
        }

        var thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "VeloxDev.PreciseTimer",
        };
        thread.Start();
    }

    // 安排或改期一个条目。只有堆顶截止点变了才唤醒等待中的调度线程。
    internal void Schedule(Entry entry, long deadline)
    {
        bool headChanged;
        lock (_gate)
        {
            var oldHead = _count > 0 ? _heap[0].Deadline : long.MaxValue;
            InsertOrUpdate(entry, deadline);
            var newHead = _heap[0].Deadline;
            headChanged = newHead != oldHead;
            if (headChanged && !_isWindows) Monitor.Pulse(_gate);
        }

        if (headChanged && _isWindows) _signal!.Set();
    }

    // 取消一个条目；已到期弹出（HeapIndex < 0）时是空操作。
    internal void Cancel(Entry entry)
    {
        bool headChanged;
        lock (_gate)
        {
            var oldHead = _count > 0 ? _heap[0].Deadline : long.MaxValue;
            Remove(entry);
            var newHead = _count > 0 ? _heap[0].Deadline : long.MaxValue;
            headChanged = newHead != oldHead;
            if (headChanged && !_isWindows) Monitor.Pulse(_gate);
        }

        if (headChanged && _isWindows) _signal!.Set();
    }

    private void Loop()
    {
        var due = new Entry[16];
        while (true)
        {
            var dueCount = 0;
            bool hasEntries;
            long headDeadline = 0;
            lock (_gate)
            {
                var now = Stopwatch.GetTimestamp();
                while (_count > 0 && _heap[0].Deadline <= now)
                {
                    var entry = RemoveRoot();
                    if (dueCount == due.Length) Array.Resize(ref due, due.Length * 2);
                    due[dueCount++] = entry;
                }

                hasEntries = _count > 0;
                if (hasEntries) headDeadline = _heap[0].Deadline;
            }

            for (var i = 0; i < dueCount; i++)
            {
                var owner = due[i].Owner;
                due[i] = null!;
                owner.OnSchedulerDue();
            }

            if (_isWindows)
            {
                WaitWindows(hasEntries, headDeadline);
            }
            else
            {
                WaitUnix(hasEntries, headDeadline);
            }
        }
    }

    private void WaitWindows(bool hasEntries, long headDeadline)
    {
        if (!hasEntries)
        {
            _signal!.WaitOne();
            return;
        }

        var remainingTicks = headDeadline - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0) return;
        _winTimer!.Arm(TimeConversion.TicksToTimeSpan(remainingTicks, TimeConversion.DefaultTicksPerSecond));
        WaitForMultipleObjects(2, _winHandles!, false, INFINITE);
    }

    private void WaitUnix(bool hasEntries, long headDeadline)
    {
        if (!hasEntries)
        {
            lock (_gate)
            {
                if (_count == 0) Monitor.Wait(_gate);
            }

            return;
        }

        TimeSpan sleep = default;
        lock (_gate)
        {
            if (_count == 0) return;

            var remainingTicks = _heap[0].Deadline - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0) return;

            var remaining = TimeConversion.TicksToTimeSpan(remainingTicks, TimeConversion.DefaultTicksPerSecond);
            var waitMs = (int)Math.Floor(remaining.TotalMilliseconds);
            if (waitMs >= 1)
            {
                Monitor.Wait(_gate, waitMs);
                return;
            }

            sleep = remaining;
        }

        if (sleep > TimeSpan.Zero) PreciseSleep.Sleep(sleep);
    }

    private void InsertOrUpdate(Entry entry, long deadline)
    {
        if (entry.HeapIndex >= 0)
        {
            entry.Deadline = deadline;
            SiftUp(entry.HeapIndex);
            SiftDown(entry.HeapIndex);
            return;
        }

        if (_count == _heap.Length) Array.Resize(ref _heap, _heap.Length * 2);
        var index = _count++;
        _heap[index] = entry;
        entry.HeapIndex = index;
        entry.Deadline = deadline;
        SiftUp(index);
    }

    private void Remove(Entry entry)
    {
        var index = entry.HeapIndex;
        if (index < 0) return;

        entry.HeapIndex = -1;
        _count--;
        if (index == _count)
        {
            _heap[index] = null!;
            return;
        }

        var moved = _heap[_count];
        _heap[index] = moved;
        moved.HeapIndex = index;
        _heap[_count] = null!;
        SiftUp(index);
        SiftDown(index);
    }

    private Entry RemoveRoot()
    {
        var root = _heap[0];
        root.HeapIndex = -1;
        _count--;
        if (_count == 0)
        {
            _heap[0] = null!;
            return root;
        }

        var moved = _heap[_count];
        _heap[0] = moved;
        moved.HeapIndex = 0;
        _heap[_count] = null!;
        SiftDown(0);
        return root;
    }

    private void SiftUp(int index)
    {
        var entry = _heap[index];
        while (index > 0)
        {
            var parentIndex = (index - 1) >> 1;
            var parent = _heap[parentIndex];
            if (parent.Deadline <= entry.Deadline) break;
            _heap[index] = parent;
            parent.HeapIndex = index;
            index = parentIndex;
        }

        _heap[index] = entry;
        entry.HeapIndex = index;
    }

    private void SiftDown(int index)
    {
        var entry = _heap[index];
        var count = _count;
        while (true)
        {
            var left = index * 2 + 1;
            if (left >= count) break;

            var right = left + 1;
            var childIndex = right < count && _heap[right].Deadline < _heap[left].Deadline ? right : left;
            var child = _heap[childIndex];
            if (child.Deadline >= entry.Deadline) break;

            _heap[index] = child;
            child.HeapIndex = index;
            index = childIndex;
        }

        _heap[index] = entry;
        entry.HeapIndex = index;
    }

    private const uint INFINITE = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount,
        IntPtr[] lpHandles,
        [MarshalAs(UnmanagedType.Bool)] bool bWaitAll,
        uint dwMilliseconds);
}
#endif
