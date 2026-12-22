using System.Collections.Concurrent;
using System.Threading;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Extreme contention checks for the per-execution serialized event lane.</summary>
[TestClass]
[DoNotParallelize]
public class CommandLaneStressTests
{
    [TestMethod]
    public async Task ConcurrentCancelAndCompletion_PreservesPerExecutionOrderAndReleasesAll()
    {
        const int producers = 6;
        const int perProducer = 1200;
        const int total = producers * perProducer;

        var command = new VeloxCommand(async (parameter, ct) =>
        {
            var id = (int)parameter!;
            if ((id % 3) == 0) await Task.Yield();
            if ((id % 7) == 0) await Task.Delay(0, ct);
            if ((id % 11) == 0) ct.ThrowIfCancellationRequested();
            if ((id % 13) == 0) await Task.Yield();
        }, semaphore: 3);

        var lastRank = new int[total];
        Array.Fill(lastRank, -1);
        var flags = new int[total];
        var inHandler = new int[total];
        var recordGate = new object();
        var errors = new ConcurrentQueue<string>();

        void Record(CommandEventArgs e)
        {
            if (e.Parameter is not int id || id < 0 || id >= total)
            {
                errors.Enqueue($"bad parameter: {e.Parameter}");
                return;
            }

            if (Interlocked.Exchange(ref inHandler[id], 1) != 0)
                errors.Enqueue($"concurrent events for {id}: {e.EventType}");

            try
            {
                var rank = RankOf(e.EventType);
                var bit = 1 << (int)e.EventType;
                lock (recordGate)
                {
                    if (lastRank[id] >= rank)
                        errors.Enqueue($"order {id}: rank {lastRank[id]} -> {rank} ({e.EventType})");
                    else
                        lastRank[id] = rank;

                    var current = flags[id];
                    if ((current & bit) != 0)
                        errors.Enqueue($"duplicate {id}: {e.EventType}");
                    else
                        flags[id] = current | bit;

                    if (e.EventType == CommandEventType.Exited &&
                        (flags[id] & (1 << (int)CommandEventType.Started)) == 0)
                    {
                        errors.Enqueue($"Exited before Started for {id}");
                    }
                }
            }
            finally
            {
                Volatile.Write(ref inHandler[id], 0);
            }
        }

        command.Created += Record;
        command.Enqueued += Record;
        command.Dequeued += Record;
        command.Started += Record;
        command.Completed += Record;
        command.Failed += Record;
        command.Canceled += Record;
        command.Exited += Record;

        var producerTasks = new Task[producers];
        for (var producer = 0; producer < producers; producer++)
        {
            var start = producer * perProducer;
            producerTasks[producer] = Task.Run(() =>
            {
                for (var i = 0; i < perProducer; i++)
                    command.Execute(start + i);
            });
        }

        var stopController = 0;
        var controller = Task.Run(async () =>
        {
            var random = new Random(20261222);
            var iteration = 0;
            while (Volatile.Read(ref stopController) == 0)
            {
                switch (iteration++ % 6)
                {
                    case 0:
                    case 1:
                        command.Interrupt();
                        break;
                    case 2:
                        command.Clear();
                        break;
                    case 3:
                        command.Lock();
                        command.Unlock();
                        break;
                    case 4:
                        _ = command.ChangeSemaphoreAsync(random.Next(1, 5));
                        break;
                    default:
                        _ = command.ContinueAsync();
                        break;
                }

                await Task.Yield();
            }
        });

        await Task.WhenAll(producerTasks).WaitAsync(CommandTestKit.Timeout);
        Volatile.Write(ref stopController, 1);
        await controller.WaitAsync(CommandTestKit.Timeout);

        command.Unlock();
        command.Clear();
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);
        await CommandTestKit.WaitUntilAsync(() =>
        {
            for (var id = 0; id < total; id++)
            {
                var state = Volatile.Read(ref flags[id]);
                var terminal = state & (1 << (int)CommandEventType.Completed)
                               | state & (1 << (int)CommandEventType.Failed)
                               | state & (1 << (int)CommandEventType.Canceled);
                if ((state & (1 << (int)CommandEventType.Started)) != 0)
                {
                    if ((state & (1 << (int)CommandEventType.Exited)) == 0)
                        return false;
                }
                else if (terminal == 0)
                {
                    return false;
                }
            }

            return true;
        });

        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors.Take(20)));
        Assert.AreEqual(total, flags.Count(state => (state & (1 << (int)CommandEventType.Created)) != 0));
    }

    [TestMethod]
    public async Task DisposeWhileCanceledHandlerIsBlocked_ReleasesBusyAndCompletesWait()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceledEntered = new ManualResetEventSlim();
        using var releaseCanceled = new ManualResetEventSlim();

        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task.ConfigureAwait(false);
        });
        command.Canceled += _ =>
        {
            canceledEntered.Set();
            releaseCanceled.Wait();
        };

        var waiting = command.ExecuteAndWaitAsync(null);
        await bodyStarted.Task.WaitAsync(CommandTestKit.Timeout);
        await command.InterruptAsync().WaitAsync(CommandTestKit.Timeout);
        Assert.IsTrue(canceledEntered.Wait(TimeSpan.FromSeconds(2)), "Canceled handler never entered");

        command.Dispose();
        releaseBody.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => command.ActiveCount == 0 && !command.IsBusy);

        releaseCanceled.Set();
        var completion = await waiting.WaitAsync(CommandTestKit.Timeout);
        Assert.AreEqual(CommandOutcome.Canceled, completion.Outcome);
    }

    [TestMethod]
    public async Task EventContext_PostsCanceledBeforeExitedForExternalCancel()
    {
        var context = new PumpableContext();
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task.ConfigureAwait(false);
        })
        {
            EventContext = context
        };
        var recorder = new CommandEventRecorder(command);

        command.Execute(null);
        await bodyStarted.Task.WaitAsync(CommandTestKit.Timeout);
        await command.InterruptAsync().WaitAsync(CommandTestKit.Timeout);

        await CommandTestKit.WaitUntilAsync(() =>
        {
            context.Pump();
            return recorder.Of(CommandEventType.Canceled).Length == 1;
        });

        releaseBody.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() =>
        {
            context.Pump();
            return recorder.Of(CommandEventType.Exited).Length == 1;
        });

        var types = recorder.Types;
        var canceled = Array.IndexOf(types, CommandEventType.Canceled);
        var exited = Array.IndexOf(types, CommandEventType.Exited);
        Assert.IsTrue(canceled >= 0 && canceled < exited, $"order: [{string.Join(", ", types)}]");
    }

    private static int RankOf(CommandEventType type) => type switch
    {
        CommandEventType.Created => 0,
        CommandEventType.Enqueued => 1,
        CommandEventType.Dequeued => 2,
        CommandEventType.Started => 3,
        CommandEventType.Completed or CommandEventType.Failed or CommandEventType.Canceled => 4,
        CommandEventType.Exited => 5,
        _ => 6,
    };
}
