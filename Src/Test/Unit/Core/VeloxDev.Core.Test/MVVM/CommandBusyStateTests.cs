using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// <see cref="CommandPipeline{TParam,TResult}.IsBusy"/> covers the queued-to-active handoff: the old two-count
/// read could see both collections empty while an accepted execution was between them.
/// </summary>
[TestClass]
public class CommandBusyStateTests
{
    /// <summary>
    /// Holds the state machine between dequeue and activation, then asserts the accepted execution is still counted.
    /// </summary>
    [TestMethod]
    public async Task IsBusy_StaysTrueAcrossTheQueuedToActiveHandoff()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handoffEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handoffRelease = new ManualResetEventSlim();
        var calls = 0;

        var command = new VeloxCommand(async (_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
            }
            else
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task;
            }
        })
        {
            PendingActivationBarrier = () =>
            {
                handoffEntered.TrySetResult();
                handoffRelease.Wait();
            },
        };

        try
        {
            _ = command.ExecuteAsync(null);
            await firstStarted.Task;

            _ = command.ExecuteAsync(null);
            Assert.IsTrue(await WaitUntilAsync(() => command.PendingCount == 1, 2_000), "the second call was not queued");

            releaseFirst.TrySetResult();

            var entered = await Task.WhenAny(handoffEntered.Task, Task.Delay(2_000));
            Assert.AreSame(handoffEntered.Task, entered, "the queued item never reached the active handoff");

            Assert.IsTrue(command.IsBusy, "an accepted execution is in flight, but IsBusy read false during the handoff");

            handoffRelease.Set();
            await secondStarted.Task;

            Assert.IsTrue(command.IsBusy, "the second execution is running");
        }
        finally
        {
            command.PendingActivationBarrier = null;
            handoffRelease.Set();
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
            await WaitUntilAsync(() => !command.IsBusy, 2_000);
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
}
