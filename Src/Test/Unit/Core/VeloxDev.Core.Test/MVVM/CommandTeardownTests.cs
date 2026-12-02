using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// Teardown and the typed result: <see cref="CommandPipeline{TParam,TResult}.Dispose"/> rejects work that has not
/// finished, and the terminal events see the value the body returned.
/// </summary>
[TestClass]
public class CommandTeardownTests
{
    /// <summary>Queued calls are completed with the disposal exception instead of waiting forever.</summary>
    [TestMethod]
    public async Task DisposingWithAQueuedCall_FailsThatCallWithObjectDisposed()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task;
        });

        _ = command.ExecuteAsync(null);
        await bodyStarted.Task;

        var queued = command.ExecuteAndWaitAsync(null);
        Assert.IsTrue(await WaitUntilAsync(() => command.PendingCount == 1, 2_000), "the second call was not queued");

        command.Dispose();

        var completion = await queued;
        Assert.AreEqual(CommandOutcome.Failed, completion.Outcome);
        Assert.IsInstanceOfType<ObjectDisposedException>(completion.Exception);

        releaseBody.TrySetResult();
        Assert.IsTrue(await WaitUntilAsync(() => command.ActiveCount == 0, 2_000),
            "the in-flight body is still counted as active");
    }

    /// <summary>A disposed command refuses new calls instead of silently queuing them.</summary>
    [TestMethod]
    public async Task ExecutingAfterDispose_ThrowsObjectDisposed()
    {
        var command = new VeloxCommand(() => Task.CompletedTask);
        command.Dispose();

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => command.ExecuteAndWaitAsync(null));
    }

    /// <summary>The origin captured at Created carries the result by the time Completed is raised.</summary>
    [TestMethod]
    public async Task TypedResult_IsVisibleToTheTerminalEvents()
    {
        var command = new VeloxCommand<int, int>((value, _) => Task.FromResult(value * 2));
        IVeloxCommandEvents<int, int> events = command;
        CommandEventArgs<int, int>? origin = null;
        var seen = -1;

        events.Created += e => origin = e;
        events.Completed += _ => seen = origin!.TypedResult;

        var result = await command.ExecuteAsync(21, CancellationToken.None);

        Assert.AreEqual(42, result);
        Assert.AreEqual(42, seen, "the origin captured at Created must carry the result when Completed is raised");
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
