using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// A <c>SynchronizationContext.Post</c> that throws is not a subscriber error: it runs inside the pipeline's state
/// machine, between adding an item to the active set and the code that releases it. These tests pin that such a
/// failure is reported without stranding a slot, freezing the borrowed lock, or emitting a terminal stage twice.
/// </summary>
[TestClass]
public class CommandDispatchFailureTests
{
    /// <summary>Started is dispatched before the body's try; a throwing Post must not keep the slot forever.</summary>
    [TestMethod]
    public async Task AThrowingStartedDispatch_DoesNotLeakTheSlot()
    {
        var command = new VeloxCommand(() => Task.CompletedTask)
        {
            EventContext = new ThrowingContext()
        };
        command.Started += _ => { };

        await command.ExecuteAsync(null);

        Assert.IsTrue(
            await WaitUntilAsync(() => command.ActiveCount == 0, 2_000),
            "the accepted execution was never released from the active set");
        Assert.IsTrue(command.CanExecute(null), "the command is still usable");
    }

    /// <summary>A body that already reported Completed must not be cancelled afterwards by Interrupt.</summary>
    [TestMethod]
    public async Task AFinishedExecution_IsNotCancelledAfterCompleted()
    {
        var completed = new TaskCompletionSource<CommandEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var canceled = 0;

        var command = new VeloxCommand(async (_, _) => { await Task.Yield(); });
        command.Completed += e =>
        {
            completed.TrySetResult(e);
            release.Wait();
        };
        command.Canceled += _ => Interlocked.Increment(ref canceled);

        command.Execute(null);
        _ = await completed.Task;

        // 体已结束、Completed 已经报过，但这一条还留在 _active 里（收尾在处理器返回之后）。
        await command.InterruptAsync();
        release.Set();

        await Task.Delay(100);
        Assert.AreEqual(0, Volatile.Read(ref canceled), "a finished execution must not report Canceled after Completed");
    }

    /// <summary>Interrupt borrows the lock; a throwing Canceled dispatch must still give it back.</summary>
    [TestMethod]
    public async Task Interrupt_WhenTheCanceledDispatchThrows_StillReleasesItsBorrowedLock()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task;
        })
        {
            EventContext = new ThrowingContext()
        };
        command.Canceled += _ => { };

        _ = command.ExecuteAsync(null);
        await bodyStarted.Task;

        await command.InterruptAsync();

        Assert.IsTrue(
            command.CanExecute(null),
            "Interrupt only borrows the lock; a throwing dispatch must not leave the command locked");

        releaseBody.TrySetResult();
        Assert.IsTrue(await WaitUntilAsync(() => command.ActiveCount == 0, 2_000), "the interrupted body never finished");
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

    private sealed class ThrowingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => throw new InvalidOperationException("the context is shut down");
    }
}
