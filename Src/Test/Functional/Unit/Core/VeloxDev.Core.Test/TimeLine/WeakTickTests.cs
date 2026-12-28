using System.Diagnostics;
using System.Runtime.CompilerServices;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

/// <summary>
/// Weak registration is the model-lifecycle guarantee: a discarded tree helper must not be rooted by the
/// static channel. Like <see cref="TickManagerTests"/>, this touches shared static state and cannot run in parallel.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class WeakTickTests
{
    [TestMethod]
    public async Task WeakRegistrationLetsTheBehaviorBeCollected()
    {
        var channel = $"MBBTest_WeakCollect_{Guid.NewGuid():N}";
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var weak = CreateRegisteredWeak(channel, started);

        TickManager.Start(channel);
        try
        {
            var finished = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.AreSame(started.Task, finished, "a weakly registered behavior must still run while its owner holds it");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.IsFalse(weak.IsAlive, "the tick registry must not root a weakly registered behavior");
            Assert.AreEqual(0, TickManager.ActiveBehaviorCount(channel));
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [TestMethod]
    public async Task WeakRegistrationStillDrivesUpdate()
    {
        var channel = $"MBBTest_WeakUpdate_{Guid.NewGuid():N}";
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = new ProbeTick(started);
        TickManager.RegisterBehaviourWeak(tick, channel);

        TickManager.Start(channel);
        try
        {
            var finished = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.AreSame(started.Task, finished);

            var stopwatch = Stopwatch.StartNew();
            while (Volatile.Read(ref tick.Updates) == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(20);
            }

            Assert.IsTrue(Volatile.Read(ref tick.Updates) > 0, "a weak behavior must still receive updates");
            Assert.AreEqual(1, TickManager.ActiveBehaviorCount(channel));
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateRegisteredWeak(string channel, TaskCompletionSource started)
    {
        var tick = new ProbeTick(started);
        TickManager.RegisterBehaviourWeak(tick, channel);
        return new WeakReference(tick);
    }

    private sealed class ProbeTick(TaskCompletionSource started) : ITick
    {
        public long Updates;

        public void InitializeTick()
        {
        }

        public void CloseTick()
        {
        }

        public void InvokeAwake()
        {
        }

        public void InvokeStart() => started.TrySetResult();

        public void InvokeUpdate(FrameEventArgs e) => Interlocked.Increment(ref Updates);

        public void InvokeLateUpdate(FrameEventArgs e)
        {
        }

        public void InvokeFixedUpdate(FrameEventArgs e)
        {
        }

        public void InvokeFixedBatch(FixedBatchEventArgs e)
        {
        }
    }
}
