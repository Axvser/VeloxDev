using System.Diagnostics;
using VeloxDev.Timing;

namespace VeloxDev.WebAssembly
{

    // 可见性时钟：把隐藏期间累计的时长从机器钟里扣掉，活跃区间首尾相接，恢复时位置连续。
    internal sealed class BrowserFrameClock
    {
        private readonly object _gate = new();
        private readonly List<WeakReference<BrowserFrameTimeSource>> _sources = new();
        private bool _hidden;
        private long _hiddenTicks;
        private long _hiddenAt;
        private long _frozenStamp;

        internal bool IsHidden
        {
            get { lock (_gate) return _hidden; }
        }

        internal long Stamp()
        {
            lock (_gate)
            {
                return _hidden ? _frozenStamp : Stopwatch.GetTimestamp() - _hiddenTicks;
            }
        }

        internal void Track(BrowserFrameTimeSource source)
        {
            lock (_gate)
            {
                PruneLocked();
                _sources.Add(new WeakReference<BrowserFrameTimeSource>(source));
                if (!_hidden) return;
            }

            source.SetFeeding(false);
        }

        internal void SetHidden(bool hidden)
        {
            List<BrowserFrameTimeSource> live;
            lock (_gate)
            {
                if (_hidden == hidden) return;

                if (hidden)
                {
                    // 同一个时间戳定住位置与起算隐藏时长，分开读会让恢复点比冻结点晚几个 tick。
                    var now = Stopwatch.GetTimestamp();
                    _frozenStamp = now - _hiddenTicks;
                    _hiddenAt = now;
                    _hidden = true;
                }
                else
                {
                    _hiddenTicks += Stopwatch.GetTimestamp() - _hiddenAt;
                    _hidden = false;
                }

                live = CollectLiveLocked();
            }

            // 完成 park gate 会同步跑续体，所以放在锁外通知。
            foreach (var source in live) source.SetFeeding(!hidden);
        }

        private void PruneLocked()
        {
            for (var i = _sources.Count - 1; i >= 0; i--)
            {
                if (!_sources[i].TryGetTarget(out _)) _sources.RemoveAt(i);
            }
        }

        private List<BrowserFrameTimeSource> CollectLiveLocked()
        {
            var live = new List<BrowserFrameTimeSource>(_sources.Count);
            for (var i = _sources.Count - 1; i >= 0; i--)
            {
                if (_sources[i].TryGetTarget(out var source)) live.Add(source);
                else _sources.RemoveAt(i);
            }

            return live;
        }
    }
}
