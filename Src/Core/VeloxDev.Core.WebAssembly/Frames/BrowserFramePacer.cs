using VeloxDev.TransitionSystem;

namespace VeloxDev.WebAssembly
{
    // 浏览器帧 pacer：到期由共享 rAF 循环驱动，等待基准是帧时间戳（画面的边沿）而不是回调时刻，
    // 按帧率算出的截止点才不会因为采样/派发耗时被系统性推到下一帧之后。
    internal sealed class BrowserFramePacer : FramePacerCore, IBrowserFrameWait
    {
        private readonly BrowserFrameDriver _driver;
        private double _intervalMs;
        private double _deadlineMs;
        private bool _armed;
        private bool _anchored;

        internal BrowserFramePacer(BrowserFrameDriver driver)
        {
            _driver = driver;
        }

        protected override void Arm(TimeSpan interval)
        {
            if (interval <= TimeSpan.Zero) interval = TimeSpan.FromTicks(1);

            _intervalMs = interval.TotalMilliseconds;
            var baseMs = _driver.BaseTimestampMs();
            _anchored = !double.IsNaN(baseMs);
            if (_anchored) _deadlineMs = baseMs + _intervalMs;
            _armed = true;
            _driver.Arm(this);
        }

        protected override void Disarm()
        {
            if (!_armed) return;
            _armed = false;
            _driver.Disarm(this);
        }

        // 还没锚定（武装时循环里一帧都还没到）就拿这一帧当基准，下一帧起才可能到期。
        bool IBrowserFrameWait.CheckDue(double timestampMs) => CheckDue(timestampMs);

        bool IBrowserFrameWait.IsDue(double timestampMs) => _armed && _anchored && timestampMs >= _deadlineMs;

        void IBrowserFrameWait.OnDue() => Fire();

        private bool CheckDue(double timestampMs)
        {
            if (!_armed) return false;
            if (_anchored) return timestampMs >= _deadlineMs;
            _deadlineMs = timestampMs + _intervalMs;
            _anchored = true;
            return false;
        }
    }
}
