using System.Diagnostics;
using VeloxDev.Core.Test.TimeLine;
using VeloxDev.TransitionSystem;
using VeloxDev.TransitionSystem.Abstractions;
using VeloxDev.Timing;

namespace VeloxDev.Core.Test.TransitionSystem;

/// <summary>
/// Contract of <see cref="HostFramePacer"/>: host frames are quantized to the sampling loop's deadline grid, the
/// firing path allocates nothing, and the driver is attached once and detached on dispose.
/// </summary>
[TestClass]
[DoNotParallelize]
public class HostFramePacerTests
{
    private sealed class ManualClock
    {
        public long Now;

        public long Read() => Now;
    }

    private static long Ms(double milliseconds)
        => (long)Math.Round(milliseconds * Stopwatch.Frequency / 1000.0);

    private static int Simulate(int targetFps, int hostHz, int hostFrames, bool jitter)
    {
        var driver = new FakeFrameDriver();
        var clock = new ManualClock { Now = 10_000_000_000L };
        var pacer = new HostFramePacer(driver, clock.Read);
        var frequency = Stopwatch.Frequency;
        var targetTicks = TimeConversion.SpanToTicks(TimeSpan.FromMilliseconds(1000.0 / targetFps), frequency);
        if (targetTicks < 1) targetTicks = 1;
        var hostPeriod = frequency / (double)hostHz;
        var jitterPatternMs = new[] { 0d, 3d, -2d, -1d };

        var start = clock.Now;
        var nextDeadline = start + targetTicks;
        var fires = 0;
        var stopped = false;

        void OnFire()
        {
            if (stopped) return;
            fires++;
            var now = clock.Now;
            nextDeadline += targetTicks;
            var wait = nextDeadline - now;
            if (wait > 0)
            {
                pacer.Schedule(OnFire, TimeConversion.TicksToTimeSpan(wait, frequency), CancellationToken.None);
            }
            else
            {
                nextDeadline = now;
                pacer.Schedule(OnFire, TimeSpan.FromMilliseconds(1), CancellationToken.None);
            }
        }

        try
        {
            pacer.Schedule(
                OnFire,
                TimeConversion.TicksToTimeSpan(targetTicks, frequency),
                CancellationToken.None);

            for (var frame = 1; frame <= hostFrames; frame++)
            {
                var offset = frame * hostPeriod;
                if (jitter)
                {
                    offset += Ms(jitterPatternMs[(frame - 1) % jitterPatternMs.Length]);
                }

                var timestamp = start + (long)Math.Round(offset);
                if (timestamp <= clock.Now) timestamp = clock.Now + 1;
                clock.Now = timestamp;
                driver.Fire();
            }
        }
        finally
        {
            stopped = true;
            pacer.Dispose();
        }

        return fires;
    }

    [TestMethod]
    public void SixtyFpsOnSixtyHertzHostProducesSixtyFramesPerSecond()
    {
        var fires = Simulate(targetFps: 60, hostHz: 60, hostFrames: 600, jitter: false);
        Assert.IsTrue(fires is >= 595 and <= 605, $"expected about 600 fires over 10s, got {fires}");
    }

    [TestMethod]
    public void ThirtyFpsOnSixtyHertzHostProducesThirtyFramesPerSecond()
    {
        var fires = Simulate(targetFps: 30, hostHz: 60, hostFrames: 600, jitter: false);
        Assert.IsTrue(fires is >= 295 and <= 305, $"expected about 300 fires over 10s, got {fires}");
    }

    [TestMethod]
    public void SixtyFpsOnOneFortyFourHertzHostAveragesSixtyFramesPerSecond()
    {
        var fires = Simulate(targetFps: 60, hostHz: 144, hostFrames: 1440, jitter: false);
        Assert.IsTrue(fires is >= 585 and <= 615, $"expected about 600 fires over 10s, got {fires}");
    }

    [TestMethod]
    public void TargetFasterThanTheHostIsLimitedToTheHostRate()
    {
        var fires = Simulate(targetFps: 120, hostHz: 60, hostFrames: 600, jitter: false);
        Assert.IsTrue(fires is >= 595 and <= 605, $"expected about 600 host-limited fires over 10s, got {fires}");
    }

    [TestMethod]
    public void SixtyFpsOnSixtyHertzHostHoldsCadenceUnderJitter()
    {
        var fires = Simulate(targetFps: 60, hostHz: 60, hostFrames: 600, jitter: true);
        Assert.IsTrue(fires is >= 590 and <= 610, $"expected about 600 fires over 10s under jitter, got {fires}");
    }

    [TestMethod]
    public void FireIsInvokedOnceAndDuplicateCallbacksAreIgnored()
    {
        var driver = new FakeFrameDriver();
        var clock = new ManualClock { Now = 1_000_000 };
        var pacer = new HostFramePacer(driver, clock.Read);
        var ran = 0;
        try
        {
            pacer.Schedule(() => ran++, TimeSpan.FromMilliseconds(16), CancellationToken.None);

            // 首帧建立宿主时间戳；同一时刻的重复回调不推进。
            driver.Fire();
            driver.Fire();
            Assert.AreEqual(0, ran, "the deadline is still in the future");

            clock.Now += Ms(16);
            driver.Fire();
            Assert.AreEqual(1, ran, "a due host frame fires the continuation once");

            // 未重新 Arm 时，后续回调不得再放行。
            clock.Now += Ms(16);
            driver.Fire();
            Assert.AreEqual(1, ran, "one continuation, however many host frames");
        }
        finally
        {
            pacer.Dispose();
        }

        Assert.AreEqual(1, driver.DetachCount, "dispose must detach the driver exactly once");
        Assert.IsFalse(driver.IsAttached);
    }

    [TestMethod]
    public void ReArmedContinuationIsHonouredFromInsideFire()
    {
        var driver = new FakeFrameDriver();
        var clock = new ManualClock { Now = 10_000_000 };
        var pacer = new HostFramePacer(driver, clock.Read);
        var fires = 0;
        Action? continuation = null;
        continuation = () =>
        {
            fires++;
            if (fires < 3)
                pacer.Schedule(continuation!, TimeSpan.FromMilliseconds(16), CancellationToken.None);
        };

        try
        {
            pacer.Schedule(continuation, TimeSpan.FromMilliseconds(16), CancellationToken.None);
            for (var i = 0; i < 4; i++)
            {
                clock.Now += Ms(16);
                driver.Fire();
            }
        }
        finally
        {
            pacer.Dispose();
        }

        Assert.AreEqual(3, fires, "each synchronous re-arm must run once until the continuation stops arming");
    }

    [TestMethod]
    public void DisposeReleasesPendingContinuationAndIgnoresLateFrames()
    {
        var driver = new FakeFrameDriver();
        var clock = new ManualClock { Now = 20_000_000 };
        var pacer = new HostFramePacer(driver, clock.Read);
        var ran = 0;

        pacer.Schedule(() => ran++, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.AreEqual(0, ran);

        pacer.Dispose();
        Assert.AreEqual(1, ran, "disposing a pacer releases a pending continuation");
        Assert.AreEqual(1, driver.DetachCount, "dispose must detach the driver");
        Assert.IsFalse(driver.IsAttached);

        clock.Now += Ms(10_000);
        Assert.IsTrue(driver.FireStale(), "precondition: the fake driver still holds the callback");
        Assert.AreEqual(1, ran, "callbacks after detach/dispose must be ignored");

        pacer.Dispose();
        Assert.AreEqual(1, driver.DetachCount, "dispose and detach are idempotent");
    }

    private sealed class Box
    {
        public double Value;
    }

    private sealed class AllocationTarget
    {
        public Box Value { get; set; } = new();
    }

    private sealed class BoxSampler : ISampler
    {
        public object? NormalizeStart(object? start, object? end, object? options) => start;
        public object? NormalizeEnd(object? start, object? end, object? options) => end;

        public void InsertFrame(
            object target,
            ITransitionProperty property,
            ref object? working,
            object? start,
            object? end,
            object? options,
            double t)
        {
            if (start is not Box from || end is not Box to) return;

            var scratch = working as Box;
            if (scratch is null || ReferenceEquals(scratch, from) || ReferenceEquals(scratch, to))
            {
                scratch = new Box();
                working = scratch;
            }

            scratch.Value = from.Value + (to.Value - from.Value) * t;
            property.SetValue(target, scratch);
        }
    }

    private sealed class TestInterpolator : InterpolatorCore
    {
    }

    private sealed class HostPacerInterpreter : TransitionInterpreterCore<TransitionEffectCore>
    {
        public static FakeFrameDriver? Driver;

        protected override FramePacerCore? CreateFramePacer(object target, IThreadAffinity affinity)
            => new HostFramePacer(Driver!);
    }

    [TestMethod]
    public async Task HostDrivenSamplingLoopDoesNotAllocatePerFrame()
    {
        var target = new AllocationTarget { Value = new Box { Value = 0d } };
        var state = new StateCore();
        state.SetValue<AllocationTarget, Box>(t => t.Value, new Box { Value = 100d });
        state.SetInterpolator<AllocationTarget, Box>(t => t.Value, new BoxSampler());

        var effect = new TransitionEffectCore { Duration = TimeSpan.FromSeconds(30), FPS = 1000 };
        var frameSet = new TestInterpolator().Prepare(target, state, effect, new ImmediateHost());
        var driver = new FakeFrameDriver();
        HostPacerInterpreter.Driver = driver;
        var interpreter = new HostPacerInterpreter();
        using var cts = new CancellationTokenSource();

        var loop = interpreter.Execute(target, frameSet, effect, cts);
        try
        {
            Assert.IsTrue(driver.IsAttached, "the interpreter must create a HostFramePacer and attach the driver");

            // Warm up the JIT, sampler scratch and pacer interval estimate.
            for (var i = 0; i < 40; i++)
            {
                Thread.Sleep(2);
                Assert.IsTrue(driver.Fire(), "a warm-up host frame must be delivered");
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            var noisyFrames = 0;
            for (var i = 0; i < 50; i++)
            {
                Thread.Sleep(2);
                var frameBefore = GC.GetAllocatedBytesForCurrentThread();
                Assert.IsTrue(driver.Fire(), "a host frame must be delivered");
                var delta = GC.GetAllocatedBytesForCurrentThread() - frameBefore;
                if (delta != 0) noisyFrames++;
            }
            var after = GC.GetAllocatedBytesForCurrentThread();

            Assert.IsTrue(target.Value.Value > 0d, "frames must have been drawn, or this measures nothing");
            Assert.IsTrue(
                noisyFrames == 0 && before == after,
                $"host-driven sampling frames must not allocate; observed {after - before} B on {noisyFrames} of 50 frames");
        }
        finally
        {
            cts.Cancel();
            Thread.Sleep(2);
            driver.Fire();
            interpreter.Dispose();
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (TimeoutException)
            {
            }

            HostPacerInterpreter.Driver = null;
        }
    }
}
