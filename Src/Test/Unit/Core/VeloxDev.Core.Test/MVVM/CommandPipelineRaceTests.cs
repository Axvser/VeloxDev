using System.Reflection;
using System.Threading;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Deterministic regressions for command terminal ordering and dispose/completion races.</summary>
[TestClass]
public class CommandPipelineRaceTests
{
    [TestMethod]
    public async Task InterruptingACompletingBody_DoesNotRaiseCanceledAfterCompleted()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelEntered = new ManualResetEventSlim(false);
        var releaseCancel = new ManualResetEventSlim(false);
        var bodyReturned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        VeloxCommand command = null!;
        command = new VeloxCommand(async (_, ct) =>
        {
            ct.Register(() =>
            {
                cancelEntered.Set();
                releaseCancel.Wait(TimeSpan.FromSeconds(10));
            });
            bodyStarted.TrySetResult();
            await releaseBody.Task.ConfigureAwait(false);
            bodyReturned.TrySetResult();
        });
        var recorder = new CommandEventRecorder(command);
        var exitedOrTimeout = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        command.Exited += _ => exitedOrTimeout.TrySetResult(true);

        _ = command.ExecuteAsync(null);
        await bodyStarted.Task.WaitAsync(CommandTestKit.Timeout);

        var interrupting = Task.Run(() => command.InterruptAsync());
        Assert.IsTrue(cancelEntered.Wait(TimeSpan.FromSeconds(5)), "Interrupt did not reach the token callback");

        releaseBody.TrySetResult();
        await bodyReturned.Task.WaitAsync(CommandTestKit.Timeout);
        await Task.WhenAny(exitedOrTimeout.Task, Task.Delay(100));

        releaseCancel.Set();
        await interrupting.WaitAsync(CommandTestKit.Timeout);
        await exitedOrTimeout.Task.WaitAsync(CommandTestKit.Timeout);

        var types = recorder.Types;
        var completedIndex = Array.IndexOf(types, CommandEventType.Completed);
        var canceledIndex = Array.IndexOf(types, CommandEventType.Canceled);
        var exitedIndex = Array.IndexOf(types, CommandEventType.Exited);

        Assert.IsTrue(
            completedIndex < 0 || canceledIndex < completedIndex,
            $"Canceled must never arrive after Completed: [{string.Join(", ", types)}]");
        Assert.IsTrue(canceledIndex >= 0 && canceledIndex < exitedIndex,
            $"an interrupted execution must report Canceled before Exited: [{string.Join(", ", types)}]");
        Assert.HasCount(1, recorder.Of(CommandEventType.Canceled));
    }

    [TestMethod]
    public async Task DisposeRacingACompletingBody_ReleasesTheBusyCount()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task.ConfigureAwait(false);
        });
        command.Completed += _ => completed.TrySetResult();

        var stateLockField = typeof(CommandPipeline<object?, object?>)
            .GetField("_stateLock", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var stateLock = (SemaphoreSlim)stateLockField.GetValue(command)!;

        _ = command.ExecuteAsync(null);
        await bodyStarted.Task.WaitAsync(CommandTestKit.Timeout);

        stateLock.Wait(); // keep the completion path parked after its first disposed check
        try
        {
            releaseBody.TrySetResult();
            await completed.Task.WaitAsync(CommandTestKit.Timeout);
            await Task.Delay(50);

            command.Dispose();
        }
        finally
        {
            stateLock.Release();
        }

        var deadline = Environment.TickCount64 + 2_000;
        while (command.IsBusy && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }

        Assert.IsFalse(command.IsBusy, "a dispose racing completion must not leak the busy count");
        Assert.AreEqual(0, command.ActiveCount, "the finished item must leave the active set");
    }
}
