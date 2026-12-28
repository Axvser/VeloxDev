using VeloxDev.Timing;
using VeloxDev.TransitionSystem;
using VeloxDev.WebAssembly;

namespace VeloxDev.Core.WebAssembly.Test;

[TestClass]
public sealed class BrowserFrameTests
{
    [TestMethod]
    public void Clock_FreezesTheTimelineWhileHiddenAndResumesWithNoGap()
    {
        var clock = new BrowserFrameClock();
        var source = new BrowserFrameTimeSource(clock);

        var start = source.Ticks;
        Thread.Sleep(30);
        Assert.IsTrue(source.Ticks > start);
        Assert.IsTrue(source.IsAdvancing);

        clock.SetHidden(true);
        var frozen = source.Ticks;
        Assert.IsFalse(source.IsAdvancing);
        Assert.IsTrue(clock.IsHidden);

        Thread.Sleep(80);
        Assert.AreEqual(frozen, source.Ticks, "a hidden page must not advance the timeline");

        clock.SetHidden(false);
        Assert.IsFalse(clock.IsHidden);
        Assert.IsTrue(source.IsAdvancing);
        var resumed = source.Ticks;
        var caughtUp = (resumed - frozen) / (double)source.TicksPerSecond;
        Assert.IsTrue(resumed >= frozen && caughtUp < 0.02d,
            "resuming must continue from the frozen position, not jump across the hidden gap");

        Thread.Sleep(30);
        Assert.IsTrue(source.Ticks > resumed);
    }

    [TestMethod]
    public void Pacer_AnchorsOnTheFirstFrameAndFiresWhenDue()
    {
        var driver = new BrowserFrameDriver();
        var pacer = new BrowserFramePacer(driver);
        var fired = 0;

        pacer.Schedule(() => fired++, TimeSpan.FromMilliseconds(16), CancellationToken.None);
        driver.OnFrame(1000);
        Assert.AreEqual(0, fired);
        driver.OnFrame(1015);
        Assert.AreEqual(0, fired);
        driver.OnFrame(1016);
        Assert.AreEqual(1, fired);
        pacer.Dispose();
    }

    [TestMethod]
    public void TimerWait_ReArmingInsideTheCallbackSchedulesTheNextWait()
    {
        var driver = new BrowserFrameDriver();
        var wait = new BrowserTimerWait(driver);
        var first = 0;
        var second = 0;

        wait.Schedule(TimeSpan.FromMilliseconds(16), () =>
        {
            first++;
            wait.Schedule(TimeSpan.FromMilliseconds(16), () => second++);
        });

        driver.OnFrame(1000);
        driver.OnFrame(1016);
        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second);
        driver.OnFrame(1032);
        Assert.AreEqual(1, second);
        wait.Dispose();
    }

    [TestMethod]
    public void FrameDispatch_WithNoWaitingPacers_AllocatesNothing()
    {
        var driver = new BrowserFrameDriver();
        driver.OnFrame(0d); // warm the JIT path once

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            driver.OnFrame(i * 16.666d);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated, "an idle browser frame tick must not allocate");
    }

    [TestMethod]
    public void BrowserFrames_IsNotAttachedInANonBrowserHost()
    {
        Assert.IsFalse(BrowserFrames.IsAttached);
        Assert.IsNull(BrowserFrames.CreateFramePacer());
        Assert.ThrowsExactly<ArgumentNullException>(() => BrowserFrames.AttachAsync(null!));
    }

    [TestMethod]
    public void Driver_ExposesTheRegisteredWaitSchedulerContract()
    {
        ITimerWaitScheduler scheduler = new BrowserFrameDriver();
        var wait = scheduler.CreateWait();
        Assert.IsInstanceOfType<BrowserTimerWait>(wait);
        wait.Dispose();
    }
}
