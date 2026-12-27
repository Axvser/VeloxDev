using System.Diagnostics;
using VeloxDev.TimeLine;
using VeloxDev.Timing;

namespace VeloxDev.TransitionSystem;

/// <summary>
/// A <see cref="FramePacerCore"/> that paces a sampling loop from a host-owned render or vsync frame source.
/// </summary>
/// <remarks>
/// <para>
/// The pacer attaches to the supplied <see cref="ITickFrameDriver"/> once and runs each due frame synchronously on the
/// host frame thread, without posting to a dispatcher. Steady-state frames allocate nothing: the callback handed to
/// the driver is created once per pacer and each host frame only updates a few fields.
/// </para>
/// <para>
/// <b>Quantization rule.</b> The sampling loop keeps the timeline and its absolute deadline grid as the timing
/// authority; <see cref="Arm"/> records only the next deadline, and the target period is implicit in the spacing of
/// successive deadlines the loop arms. Host frames are quantized to that grid: the pacer tracks the host frame
/// interval from consecutive callbacks with a decaying average and fires when
/// <c>now + hostInterval / 2 &gt;= deadline</c>, i.e. when the current host frame is at least as close to the
/// deadline as the next one. Before any interval has been observed it fires only when <c>now &gt;= deadline</c>. The
/// tolerance is therefore half a host frame interval: a target rate equal to the host refresh fires every host frame
/// despite phase and jitter, a target whose period is an integer number of host frames fires every such number of
/// host frames, and a target between host multiples fires on the nearest host frame to each deadline — its average
/// rate matches the target while individual intervals can differ by up to one host frame (<c>now</c> can also be
/// slightly before the deadline). A target faster than the host is limited to the host rate. An observed interval
/// much longer than four times the tracked average (a hitch or a pause) is ignored when updating the average.
/// </para>
/// <para>
/// The driver is attached on construction and detached by <see cref="Dispose"/>. Callbacks that arrive after disposal
/// are ignored, a duplicate callback with the same timestamp is dropped, and a continuation that re-arms the pacer
/// synchronously from inside the callback is honoured. The driver must deliver callbacks on the thread that owns the
/// sampling loop.
/// </para>
/// </remarks>
public sealed class HostFramePacer : FramePacerCore
{
    private readonly ITickFrameDriver _driver;
    private readonly Action _onFrame;
    private readonly Func<long>? _clock;
    private long _deadline = long.MaxValue;
    // 宿主线程独占：观测到的帧间隔估计与上一帧时间戳。
    private long _hostInterval;
    private long _lastHostTimestamp;
    private bool _hasLastHostTimestamp;
    private int _detached;

    /// <summary>Creates a pacer driven by <paramref name="driver"/> and attaches to it immediately.</summary>
    /// <param name="driver">The host frame source whose callbacks advance the sampling loop.</param>
    /// <exception cref="ArgumentNullException"><paramref name="driver"/> is <see langword="null"/>.</exception>
    public HostFramePacer(ITickFrameDriver driver)
        : this(driver, null)
    {
    }

    // 时间源仅供测试注入；公共构造走 Stopwatch。
    internal HostFramePacer(ITickFrameDriver driver, Func<long>? clock)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _clock = clock;
        _onFrame = OnHostFrame;
        _driver.Attach(_onFrame);
    }

    private long Now() => _clock is null ? Stopwatch.GetTimestamp() : _clock();

    /// <inheritdoc />
    protected override void Arm(TimeSpan interval)
    {
        if (Volatile.Read(ref _detached) != 0)
        {
            Fire();
            return;
        }

        if (interval <= TimeSpan.Zero) interval = TimeSpan.FromTicks(1);
        var delta = TimeConversion.SpanToTicks(interval, TimeConversion.DefaultTicksPerSecond);
        if (delta <= 0) delta = 1;

        Volatile.Write(ref _deadline, Now() + delta);
    }

    /// <inheritdoc />
    protected override void Disarm()
    {
        Volatile.Write(ref _deadline, long.MaxValue);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _detached, 1) != 0) return;

        try
        {
            _driver.Detach();
        }
        catch (Exception)
        {
            // 摘除失败不能阻止基类放行挂着的续体；驱动实现约定 Detach 不抛。
        }

        base.Dispose();
    }

    private void OnHostFrame()
    {
        if (Volatile.Read(ref _detached) != 0) return;

        var now = Now();
        if (_hasLastHostTimestamp)
        {
            var observed = now - _lastHostTimestamp;
            if (observed <= 0) return; // 同一时刻的重复回调不推进帧
            ObserveHostInterval(observed);
        }
        else
        {
            _hasLastHostTimestamp = true;
        }

        _lastHostTimestamp = now;

        var deadline = Volatile.Read(ref _deadline);
        if (deadline == long.MaxValue) return;

        var tolerance = _hostInterval > 0 ? _hostInterval / 2 : 0;
        if (now + tolerance < deadline) return;

        // 先清截止点再放行：续体可能在 Fire 里同步重新 Arm，之后这里不再碰状态。
        Volatile.Write(ref _deadline, long.MaxValue);
        Fire();
    }

    private void ObserveHostInterval(long observed)
    {
        var current = _hostInterval;
        if (current <= 0)
        {
            _hostInterval = observed;
            return;
        }

        if (observed > current * 4)
        {
            // 停滞或卡顿造成的单次长间隔不拉高容差。
            return;
        }

        if (observed <= current / 4)
        {
            // 明显更短的间隔直接收敛，避免长期保留偏大的估计。
            _hostInterval = observed;
            return;
        }

        _hostInterval = current + (observed - current) / 4;
    }
}
