using System.Collections.Concurrent;
using System.Diagnostics;
using VeloxDev.TransitionSystem;

namespace VeloxDev.Core.Test.TransitionSystem;

/// <summary>
/// Contract of the shared <see cref="DispatchedFramePacer"/>: it waits on the high-resolution scheduler before
/// posting to the adapter's dispatcher, rejects a post superseded by a re-arm, and runs inline when the queue
/// refuses a post. Platform adapters only supply the dispatcher.
/// </summary>
[TestClass]
[DoNotParallelize]
public class DispatchedFramePacerTests
{
    private sealed class QueuePacer : DispatchedFramePacer
    {
        private readonly ConcurrentQueue<Action> _queue = new();
        private int _posted;

        public bool Accept { get; set; } = true;

        public long PostedTimestamp;

        public int PendingCount => _queue.Count;

        public int PostCount => Volatile.Read(ref _posted);

        protected override bool TryPost(Action action)
        {
            if (!Accept) return false;
            PostedTimestamp = Stopwatch.GetTimestamp();
            _queue.Enqueue(action);
            Interlocked.Increment(ref _posted);
            return true;
        }

        public void Pump()
        {
            while (_queue.TryDequeue(out var action)) action();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(2);
        }

        Assert.IsTrue(condition(), "condition was not reached in time");
    }

    [TestMethod]
    public async Task WaitsForTheInterval_ThenPostsAndFires()
    {
        using var pacer = new QueuePacer();
        var interval = TimeSpan.FromMilliseconds(20);
        var fired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = Stopwatch.GetTimestamp();

        pacer.Schedule(() => fired.TrySetResult(true), interval, CancellationToken.None);

        await WaitForAsync(() => pacer.PostedTimestamp != 0);
        var postedMs = (pacer.PostedTimestamp - start) * 1000.0 / Stopwatch.Frequency;
        Assert.IsTrue(postedMs >= interval.TotalMilliseconds - 2, $"posted after only {postedMs:F2}ms");
        Assert.IsFalse(fired.Task.IsCompleted, "the continuation must run only after the posted action is pumped");

        pacer.Pump();
        await fired.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [TestMethod]
    public async Task ASupersededPost_DoesNotFireTheNewContinuationEarly()
    {
        using var pacer = new QueuePacer();
        var first = 0;
        var second = 0;

        pacer.Schedule(() => Interlocked.Increment(ref first), TimeSpan.FromMilliseconds(5), CancellationToken.None);
        await WaitForAsync(() => pacer.PendingCount >= 1);

        pacer.Schedule(() => Interlocked.Increment(ref second), TimeSpan.FromMilliseconds(200), CancellationToken.None);
        pacer.Pump();
        Assert.AreEqual(0, first, "a superseded continuation must not run");
        Assert.AreEqual(0, second, "an old post must not fire the new continuation before its deadline");

        await WaitForAsync(() => pacer.PendingCount >= 1);
        pacer.Pump();
        Assert.AreEqual(0, first);
        Assert.AreEqual(1, second);
    }

    [TestMethod]
    public async Task ARefusedPost_RunsTheContinuationInline()
    {
        using var pacer = new QueuePacer { Accept = false };
        var fired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        pacer.Schedule(() => fired.TrySetResult(true), TimeSpan.FromMilliseconds(5), CancellationToken.None);

        await fired.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
