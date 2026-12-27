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
public sealed class WeakTickableTests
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
        var tickable = new ProbeTickable(started);
        TickManager.RegisterBehaviourWeak(tickable, channel);

        TickManager.Start(channel);
        try
        {
            var finished = await Task.WhenAny(started.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.AreSame(started.Task, finished);

            var stopwatch = Stopwatch.StartNew();
            while (Volatile.Read(ref tickable.Updates) == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(20);
            }

            Assert.IsTrue(Volatile.Read(ref tickable.Updates) > 0, "a weak behavior must still receive updates");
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
        var tickable = new ProbeTickable(started);
        TickManager.RegisterBehaviourWeak(tickable, channel);
        return new WeakReference(tickable);
    }

    private sealed class ProbeTickable(TaskCompletionSource started) : ITickable
    {
        public long Updates;

        public void InitializeTickable()
        {
        }

        public void CloseTickable()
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
