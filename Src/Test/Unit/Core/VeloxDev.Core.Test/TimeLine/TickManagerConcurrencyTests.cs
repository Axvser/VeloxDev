using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Timing;
using VeloxDev.TimeLine;

namespace VeloxDev.Core.Test.TimeLine;

/// <summary>
/// The channel's lifecycle and its per-frame state are shared by the caller and the loop threads. A single run rarely
/// shows a lost update, so these tests race the public entry points and then read the state they should have set.
/// </summary>
/// <remarks>
/// The double-start test is a stress test: the check-to-set window in <c>LoopChannel.Start</c> is a few instructions,
/// so the race has to be attempted repeatedly. It fails only when two update loops both tick the recording behavior.
/// </remarks>
[TestClass]
public class TickManagerConcurrencyTests
{
    /// <summary>Two callers racing <see cref="TickManager.Start(string)"/> must still end up with one update loop.</summary>
    [TestMethod]
    public async Task ConcurrentStart_DoesNotStartASecondUpdateLoop()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var channel = $"conc-start-{attempt}-{Guid.NewGuid():N}";
            var tickable = new RecordingTickable();
            TickManager.RegisterBehaviour(tickable, channel);

            using (var barrier = new Barrier(2))
            {
                var first = Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    TickManager.Start(channel);
                });
                var second = Task.Run(() =>
                {
                    barrier.SignalAndWait();
                    TickManager.Start(channel);
                });

                await Task.WhenAll(first, second);
            }

            var deadline = Stopwatch.StartNew();
            while (tickable.Ticks < 2 && deadline.ElapsedMilliseconds < 500)
            {
                await Task.Delay(10);
            }

            await TickManager.StopAsync(channel);

            Assert.AreEqual(
                1,
                tickable.ThreadIds.Count,
                $"attempt {attempt}: Start() raced into a second update loop on channel '{channel}'");
            Assert.IsTrue(tickable.Ticks > 0, $"attempt {attempt}: the loop never ticked");
        }
    }

    /// <summary>Setting the fixed step while the loop runs must apply the latest value, not the first one.</summary>
    [TestMethod]
    public async Task SettingFixedIntervalWhileRunning_AppliesTheLatestValue()
    {
        var channel = $"conc-interval-{Guid.NewGuid():N}";
        TickManager.SetFixedUpdateInterval(15, channel);
        TickManager.Start(channel);
        try
        {
            Assert.IsTrue(
                await WaitUntilAsync(() => ReadFixedStepMilliseconds(channel) == 15d, 2_000),
                "the first interval was never applied");

            TickManager.SetFixedUpdateInterval(31, channel);
            Assert.IsTrue(
                await WaitUntilAsync(() => ReadFixedStepMilliseconds(channel) == 31d, 2_000),
                "the latest interval was never applied");
        }
        finally
        {
            await TickManager.StopAsync(channel);
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.ElapsedMilliseconds < timeoutMilliseconds)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }

        return condition();
    }

    // 读渠道的固定采样器：SetFixedUpdateInterval 的交接在私有循环里完成，公开面看不到它。
    private static double ReadFixedStepMilliseconds(string channel)
    {
        var channels = typeof(TickManager)
            .GetField("_channels", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

        var tryGetValue = channels.GetType().GetMethod("TryGetValue")!;
        var arguments = new object?[] { channel, null };
        if (tryGetValue.Invoke(channels, arguments) is not true)
        {
            return double.NaN;
        }

        var loop = arguments[1]!;
        var sampler = (ICompensatingTimeSampler)loop
            .GetType()
            .GetField("_fixedSampler", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(loop)!;

        return sampler.Step.TotalMilliseconds;
    }

    private sealed class RecordingTickable : ITickable
    {
        private readonly ConcurrentDictionary<int, byte> _threads = new();
        private int _ticks;

        public ICollection<int> ThreadIds => _threads.Keys;

        public int Ticks => Volatile.Read(ref _ticks);

        public void InitializeTickable() { }

        public void CloseTickable() { }

        public void InvokeAwake() { }

        public void InvokeStart() { }

        public void InvokeUpdate(FrameEventArgs e)
        {
            _threads.TryAdd(Environment.CurrentManagedThreadId, 0);
            Interlocked.Increment(ref _ticks);
        }

        public void InvokeLateUpdate(FrameEventArgs e) { }

        public void InvokeFixedUpdate(FrameEventArgs e) { }

        public void InvokeFixedBatch(FixedBatchEventArgs e) { }
    }
}
