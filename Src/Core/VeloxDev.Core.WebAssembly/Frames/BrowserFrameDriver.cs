using System.Diagnostics;
using Microsoft.JSInterop;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{
    // 浏览器帧循环的宿主：持有 JS 模块句柄、已武装的等待项与最近一帧的时间戳。
    // JS 每帧只回调一次 OnBrowserFrame，再由这里派发给到期等待项；页面可见性变化也进时钟。
    internal sealed class BrowserFrameDriver : ITimerWaitScheduler
    {
        private readonly List<IBrowserFrameWait> _waits = new();
        private readonly List<IBrowserFrameWait> _due = new();
        private IJSObjectReference? _module;
        private bool _loopRequested;
        private bool _inFrame;
        private double _frameTimestampMs;
        private bool _hasFrame;
        private long _frameStopwatch;

        internal BrowserFrameClock Clock { get; } = new();

        internal void BindModule(IJSObjectReference module) => _module = module;

        ITimerWait ITimerWaitScheduler.CreateWait() => new BrowserTimerWait(this);

        // 帧时间戳是画面的边沿（requestAnimationFrame 的 timestamp）；等待项以它为等待基准。
        internal void OnFrame(double timestampMs)
        {
            _frameTimestampMs = timestampMs;
            _frameStopwatch = Stopwatch.GetTimestamp();
            _hasFrame = true;

            _inFrame = true;
            try
            {
                _due.Clear();
                for (var i = 0; i < _waits.Count; i++)
                {
                    if (_waits[i].CheckDue(timestampMs)) _due.Add(_waits[i]);
                }

                for (var i = 0; i < _due.Count; i++)
                {
                    var wait = _due[i];
                    // 前面的续体可能取消或释放了后面这个等待项。
                    if (wait.IsDue(timestampMs)) wait.OnDue();
                }
            }
            finally
            {
                _due.Clear();
                _inFrame = false;
                SyncLoop();
            }
        }

        internal void OnVisibilityChanged(bool hidden) => Clock.SetHidden(hidden);

        internal void Arm(IBrowserFrameWait wait)
        {
            if (!_waits.Contains(wait)) _waits.Add(wait);
            if (!_inFrame) SyncLoop();
        }

        internal void Disarm(IBrowserFrameWait wait)
        {
            _waits.Remove(wait);
            if (!_inFrame) SyncLoop();
        }

        // 帧内以当前帧时间戳为基准，帧外从最近一帧外推；还没收到过帧时返回 NaN，由等待项等第一帧再锚定。
        internal double BaseTimestampMs()
        {
            if (_inFrame) return _frameTimestampMs;
            if (!_hasFrame) return double.NaN;
            var elapsed = Stopwatch.GetTimestamp() - _frameStopwatch;
            return _frameTimestampMs + elapsed * 1000.0 / Stopwatch.Frequency;
        }

        // 循环按需起停：有已武装的等待项才转 rAF，全部 Disarm 后停掉，空页不再每帧跨界一次。
        private void SyncLoop()
        {
            var want = _waits.Count > 0;
            if (want == _loopRequested) return;
            _loopRequested = want;
            var module = _module;
            if (module is null) return;
            _ = InvokeLoopAsync(module, want ? "startFrameLoop" : "stopFrameLoop");
        }

        private static async Task InvokeLoopAsync(IJSObjectReference module, string identifier)
        {
            try
            {
                await module.InvokeVoidAsync(identifier).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 应用已销毁时没有可唤醒的对象；静默丢弃。
            }
        }
    }
}
