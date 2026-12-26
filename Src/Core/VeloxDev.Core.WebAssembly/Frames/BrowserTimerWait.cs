using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{
    // ITimerWait 在共享 rAF 循环上的实现：到期判定与 BrowserFramePacer 同一套帧时间戳基准。
    internal sealed class BrowserTimerWait : ITimerWait, IBrowserFrameWait
    {
        private readonly BrowserFrameDriver _driver;
        private double _intervalMs;
        private double _deadlineMs;
        private bool _armed;
        private bool _anchored;
        private bool _disposed;
        private Action? _callback;

        internal BrowserTimerWait(BrowserFrameDriver driver)
        {
            _driver = driver;
        }

        public void Schedule(TimeSpan interval, Action callback)
        {
            if (callback is null) throw new ArgumentNullException(nameof(callback));
            if (_disposed) return;
            if (interval <= TimeSpan.Zero) interval = TimeSpan.FromTicks(1);

            _callback = callback;
            _intervalMs = interval.TotalMilliseconds;
            var baseMs = _driver.BaseTimestampMs();
            _anchored = !double.IsNaN(baseMs);
            if (_anchored) _deadlineMs = baseMs + _intervalMs;
            _armed = true;
            _driver.Arm(this);
        }

        public void Cancel()
        {
            if (!_armed) return;
            _armed = false;
            _callback = null;
            _driver.Disarm(this);
        }

        public void Dispose()
        {
            _disposed = true;
            Cancel();
        }

        bool IBrowserFrameWait.CheckDue(double timestampMs)
        {
            if (!_armed) return false;
            if (_anchored) return timestampMs >= _deadlineMs;
            _deadlineMs = timestampMs + _intervalMs;
            _anchored = true;
            return false;
        }

        bool IBrowserFrameWait.IsDue(double timestampMs) => _armed && _anchored && timestampMs >= _deadlineMs;

        void IBrowserFrameWait.OnDue()
        {
            // 先摘掉自己再放行：续体可能立刻重新 Schedule 下一次等待。
            var callback = _callback;
            _armed = false;
            _callback = null;
            _driver.Disarm(this);
            callback?.Invoke();
        }
    }
}
