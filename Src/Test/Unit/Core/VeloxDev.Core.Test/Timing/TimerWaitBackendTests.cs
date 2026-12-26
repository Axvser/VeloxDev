using VeloxDev.Timing;

namespace VeloxDev.Core.Test.Timing;

/// <summary>
/// The registered wait backend: a host that owns a frame source takes over the completion of the timing module's
/// internal waits, while cancellation and release stay with <see cref="PreciseTimerWait"/>.
/// </summary>
[TestClass]
[DoNotParallelize]
public class TimerWaitBackendTests
{

    [TestMethod]
    public void DefaultWait_IsBuiltOnTheRegisteredBackend()
    {
        var scheduler = new FakeScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        try
        {
            using var wait = new PreciseTimerWait();
            Assert.AreEqual(1, scheduler.CreateCount);

            var fired = 0;
            wait.Schedule(() => fired++, TimeSpan.FromMilliseconds(12), CancellationToken.None);

            Assert.AreEqual(1, scheduler.Last.ScheduleCount);
            Assert.AreEqual(TimeSpan.FromMilliseconds(12), scheduler.Last.LastInterval);
            Assert.AreEqual(0, fired);

            scheduler.Last.Fire();
            Assert.AreEqual(1, fired);
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void ExplicitFallbackWait_IgnoresTheRegisteredBackend()
    {
        var scheduler = new FakeScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        try
        {
            using var wait = new PreciseTimerWait((PreciseTimerScheduler?)null);
            Assert.AreEqual(0, scheduler.CreateCount);

            wait.Schedule(() => { }, TimeSpan.FromMilliseconds(1), CancellationToken.None);
            Assert.AreEqual(0, scheduler.CreateCount);
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void Cancellation_ReleasesImmediatelyAndCancelsTheBackend()
    {
        var scheduler = new FakeScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        try
        {
            using var wait = new PreciseTimerWait();
            using var cts = new CancellationTokenSource();
            var fired = 0;

            wait.Schedule(() => fired++, TimeSpan.FromSeconds(30), cts.Token);
            Assert.AreEqual(0, fired);

            cts.Cancel();

            Assert.AreEqual(1, fired, "cancellation must release the continuation without waiting for a frame");
            Assert.IsTrue(scheduler.Last.CancelCount >= 1);
            scheduler.Last.Fire();
            Assert.AreEqual(1, fired, "the cancelled wait must not fire again");
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void CancelPending_DropsTheContinuationWithoutReleasingIt()
    {
        var scheduler = new FakeScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        try
        {
            using var wait = new PreciseTimerWait();
            var fired = 0;

            wait.Schedule(() => fired++, TimeSpan.FromSeconds(30), CancellationToken.None);
            wait.CancelPending();

            Assert.IsFalse(scheduler.Last.Armed);
            scheduler.Last.Fire();
            Assert.AreEqual(0, fired);

            wait.Schedule(() => fired++, TimeSpan.FromSeconds(30), CancellationToken.None);
            scheduler.Last.Fire();
            Assert.AreEqual(1, fired, "re-arming after CancelPending must still complete");
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void Dispose_ReleasesThePendingContinuationOnceAndDisposesTheBackend()
    {
        var scheduler = new FakeScheduler();
        TimerCore.RegisterTimerWaitScheduler(scheduler);
        try
        {
            var wait = new PreciseTimerWait();
            var fired = 0;
            wait.Schedule(() => fired++, TimeSpan.FromSeconds(30), CancellationToken.None);

            wait.Dispose();

            Assert.AreEqual(1, fired);
            Assert.AreEqual(1, scheduler.Last.DisposeCount);
            wait.Dispose();
            Assert.AreEqual(1, fired, "a second Dispose must not release the continuation again");
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }

    [TestMethod]
    public void Registration_IsLastWriterWinsAndCanBeRemoved()
    {
        var first = new FakeScheduler();
        var second = new FakeScheduler();

        TimerCore.RegisterTimerWaitScheduler(first);
        try
        {
            Assert.IsTrue(TimerCore.RegisterTimerWaitScheduler(second));
            using (var wait = new PreciseTimerWait())
            {
                Assert.AreEqual(0, first.CreateCount);
                Assert.AreEqual(1, second.CreateCount);
            }

            Assert.IsTrue(TimerCore.UnregisterTimerWaitScheduler());
            Assert.IsFalse(TimerCore.UnregisterTimerWaitScheduler());
            Assert.ThrowsExactly<ArgumentNullException>(() => TimerCore.RegisterTimerWaitScheduler(null!));
        }
        finally
        {
            TimerCore.UnregisterTimerWaitScheduler();
        }
    }
}
