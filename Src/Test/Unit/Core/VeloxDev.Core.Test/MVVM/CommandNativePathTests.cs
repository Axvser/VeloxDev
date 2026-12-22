using System.Collections.Concurrent;
using System.Threading;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Native-path contract regressions: FIFO queue fairness, terminal ordering and wait allocation.</summary>
[TestClass]
public class CommandNativePathTests
{
    [TestMethod]
    public async Task NewCall_DoesNotOvertakeAnAlreadyQueuedExecution()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseThird = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseExited = new ManualResetEventSlim();
        var order = new ConcurrentQueue<int>();

        var command = new VeloxCommand(async (parameter, _) =>
        {
            var id = (int)parameter!;
            order.Enqueue(id);
            if (id == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else if (id == 2)
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task.ConfigureAwait(false);
            }
            else
            {
                thirdStarted.TrySetResult();
                await releaseThird.Task.ConfigureAwait(false);
            }
        }, semaphore: 1);

        command.Exited += e =>
        {
            if ((int)e.Parameter! == 1)
            {
                firstExited.TrySetResult();
                releaseExited.Wait();
            }
        };

        command.Execute(1);
        await firstStarted.Task.WaitAsync(CommandTestKit.Timeout);

        command.Execute(2);
        await CommandTestKit.WaitUntilAsync(() => command.PendingCount == 1);

        releaseFirst.TrySetResult();
        await firstExited.Task.WaitAsync(CommandTestKit.Timeout);

        // 1 已完成并从 _active 移除，但 Exited 处理器还堵在窗口里；此时 3 不该越过队列里的 2。
        command.Execute(3);

        Assert.IsFalse(thirdStarted.Task.IsCompleted, "a new call must not start while an older call is queued");
        Assert.HasCount(0, order.Where(id => id == 3), "3 must not enter its body before 2");

        releaseExited.Set();
        await secondStarted.Task.WaitAsync(CommandTestKit.Timeout);
        await CommandTestKit.WaitUntilAsync(() => command.ActiveCount == 1);
        releaseSecond.TrySetResult();
        await thirdStarted.Task.WaitAsync(CommandTestKit.Timeout);
        releaseThird.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);

        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, order.ToArray());
    }

    [TestMethod]
    public async Task BlockingCanceledHandler_StallsOnlyItsOwnExited_AndInterruptReturnsBeforeHandler()
    {
        var bodyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceledEntered = new ManualResetEventSlim();
        using var releaseCanceled = new ManualResetEventSlim();
        var order = new ConcurrentQueue<string>();
        var canceledOnce = 0;

        var command = new VeloxCommand(async (_, _) =>
        {
            bodyStarted.TrySetResult();
            await releaseBody.Task.ConfigureAwait(false);
        });
        command.Canceled += _ =>
        {
            if (Interlocked.Increment(ref canceledOnce) == 1)
            {
                order.Enqueue("canceled-enter");
                canceledEntered.Set();
                releaseCanceled.Wait();
                order.Enqueue("canceled-exit");
            }
        };
        command.Exited += _ =>
        {
            order.Enqueue("exited");
            exited.TrySetResult();
        };

        command.Execute(null);
        await bodyStarted.Task.WaitAsync(CommandTestKit.Timeout);

        await command.InterruptAsync().WaitAsync(CommandTestKit.Timeout);
        Assert.IsTrue(canceledEntered.Wait(TimeSpan.FromSeconds(2)), "Canceled handler never entered");

        releaseBody.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => command.ActiveCount == 0);

        // 严格的事件顺序要求 Exited 等同一次执行的 Canceled handler 返回；等待时不自旋。
        Assert.IsFalse(exited.Task.IsCompleted, "Exited must wait for the Canceled handler of the same execution");

        releaseCanceled.Set();
        await exited.Task.WaitAsync(CommandTestKit.Timeout);
        Assert.AreEqual(1, Volatile.Read(ref canceledOnce));
        CollectionAssert.AreEqual(
            new[] { "canceled-enter", "canceled-exit", "exited" },
            order.ToArray());
    }

    [TestMethod]
    public async Task BlockingCanceledHandler_DoesNotStallAnotherExecution()
    {
        var started1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBody2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceled1Entered = new ManualResetEventSlim();
        using var releaseCanceled1 = new ManualResetEventSlim();
        var canceled2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();

        var command = new VeloxCommand(async (parameter, _) =>
        {
            if ((int)parameter! == 1)
            {
                started1.TrySetResult();
                await releaseBody1.Task.ConfigureAwait(false);
            }
            else
            {
                started2.TrySetResult();
                await releaseBody2.Task.ConfigureAwait(false);
            }
        }, semaphore: 2);

        command.Canceled += e =>
        {
            var id = (int)e.Parameter!;
            order.Enqueue($"canceled-{id}-enter");
            if (id == 1)
            {
                canceled1Entered.Set();
                releaseCanceled1.Wait();
                order.Enqueue($"canceled-{id}-exit");
            }
            else
            {
                canceled2.TrySetResult();
            }
        };
        command.Exited += e =>
        {
            var id = (int)e.Parameter!;
            order.Enqueue($"exited-{id}");
            if (id == 1) exited1.TrySetResult();
            else exited2.TrySetResult();
        };

        command.Execute(1);
        command.Execute(2);
        await started1.Task.WaitAsync(CommandTestKit.Timeout);
        await started2.Task.WaitAsync(CommandTestKit.Timeout);

        // Clear 只负责声明取消、把事件排进各自 lane、取消 token；不等任何 handler。
        await command.ClearAsync().WaitAsync(CommandTestKit.Timeout);
        Assert.IsTrue(canceled1Entered.Wait(TimeSpan.FromSeconds(2)), "first Canceled handler never entered");
        await canceled2.Task.WaitAsync(CommandTestKit.Timeout);

        releaseBody2.TrySetResult();
        await exited2.Task.WaitAsync(CommandTestKit.Timeout);
        Assert.IsFalse(exited1.Task.IsCompleted, "1 is blocked in its own Canceled handler");

        releaseBody1.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => command.ActiveCount == 0);
        Assert.IsFalse(exited1.Task.IsCompleted);

        releaseCanceled1.Set();
        await exited1.Task.WaitAsync(CommandTestKit.Timeout);
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);

        var recorded = order.ToArray();
        var enter1 = Array.IndexOf(recorded, "canceled-1-enter");
        var exit1 = Array.IndexOf(recorded, "exited-1");
        var enter2 = Array.IndexOf(recorded, "canceled-2-enter");
        var exit2 = Array.IndexOf(recorded, "exited-2");
        Assert.IsTrue(enter1 >= 0 && enter1 < exit1, $"execution 1 order: [{string.Join(", ", recorded)}]");
        Assert.IsTrue(enter2 >= 0 && enter2 < exit2, $"execution 2 order: [{string.Join(", ", recorded)}]");
    }

    [TestMethod]
    public async Task ExternalCancel_CanceledLaneWaitsForInFlightStartedHandler_AndSkipsBody()
    {
        using var startedEntered = new ManualResetEventSlim();
        using var releaseStarted = new ManualResetEventSlim();
        using var canceledEntered = new ManualResetEventSlim();
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();

        var command = new VeloxCommand(() =>
        {
            order.Enqueue("body");
            return Task.CompletedTask;
        });
        command.Started += _ =>
        {
            order.Enqueue("started-enter");
            startedEntered.Set();
            releaseStarted.Wait();
            order.Enqueue("started-exit");
        };
        command.Canceled += _ =>
        {
            order.Enqueue("canceled");
            canceledEntered.Set();
        };
        command.Exited += _ =>
        {
            order.Enqueue("exited");
            exited.TrySetResult();
        };

        var executing = Task.Run(() => command.Execute(null));
        Assert.IsTrue(startedEntered.Wait(TimeSpan.FromSeconds(2)), "Started handler never entered");

        await command.InterruptAsync().WaitAsync(CommandTestKit.Timeout);
        Assert.IsFalse(canceledEntered.Wait(100), "Canceled must wait for the in-flight Started handler to finish");

        releaseStarted.Set();
        await exited.Task.WaitAsync(CommandTestKit.Timeout);
        await executing.WaitAsync(CommandTestKit.Timeout);

        CollectionAssert.AreEqual(
            new[] { "started-enter", "started-exit", "canceled", "exited" },
            order.ToArray());
    }


    [TestMethod]
    public async Task BlockingEnqueuedHandler_HoldsDequeuedUntilAnnouncementReturns()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var enqueuedEntered = new ManualResetEventSlim();
        using var releaseEnqueued = new ManualResetEventSlim();
        var order = new ConcurrentQueue<string>();

        var command = new VeloxCommand(async (parameter, _) =>
        {
            if ((int)parameter! == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else
            {
                secondStarted.TrySetResult();
            }
        }, semaphore: 1);

        command.Enqueued += e =>
        {
            if ((int)e.Parameter! == 2)
            {
                order.Enqueue("enqueued-enter");
                enqueuedEntered.Set();
                releaseEnqueued.Wait();
                order.Enqueue("enqueued-exit");
            }
        };
        command.Dequeued += e =>
        {
            if ((int)e.Parameter! == 2) order.Enqueue("dequeued");
        };
        command.Started += e =>
        {
            if ((int)e.Parameter! == 2) order.Enqueue("started");
        };

        command.Execute(1);
        await firstStarted.Task.WaitAsync(CommandTestKit.Timeout);

        var secondExecute = Task.Run(() => command.Execute(2));
        Assert.IsTrue(enqueuedEntered.Wait(TimeSpan.FromSeconds(2)), "Enqueued handler never entered");

        // 第一个执行结束腾出槽位；2 的 Enqueued 还没返回，Dequeued/Started 必须等它。
        releaseFirst.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => command.ActiveCount == 0);
        Assert.IsFalse(secondStarted.Task.IsCompleted, "2 must not start before its Enqueued handler returns");
        CollectionAssert.AreEqual(new[] { "enqueued-enter" }, order.ToArray());

        releaseEnqueued.Set();
        await secondStarted.Task.WaitAsync(CommandTestKit.Timeout);
        await secondExecute.WaitAsync(CommandTestKit.Timeout);
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);
        CollectionAssert.AreEqual(
            new[] { "enqueued-enter", "enqueued-exit", "dequeued", "started" },
            order.ToArray());
    }

    [TestMethod]
    public async Task LargeSynchronousQueue_DrainsWithoutRecursion()
    {
        const int queued = 20_000;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var command = new VeloxCommand((parameter, _) =>
        {
            if ((int)parameter! == 0)
                return gate.Task;

            Interlocked.Increment(ref ran);
            if (Volatile.Read(ref ran) == 2) secondBody.TrySetResult();
            return Task.CompletedTask;
        }, semaphore: 1);

        command.Execute(0);
        for (var i = 1; i <= queued; i++)
        {
            command.Execute(i);
        }

        await CommandTestKit.WaitUntilAsync(() => command.PendingCount == queued);
        gate.TrySetResult();

        await secondBody.Task.WaitAsync(CommandTestKit.Timeout);
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);
        Assert.AreEqual(queued, Volatile.Read(ref ran));
    }


    [TestMethod]
    public async Task ClearFromDequeuedHandler_DoesNotStartTheDequeuedBody()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRan = 0;
        VeloxCommand? command = null;

        command = new VeloxCommand(async (parameter, _) =>
        {
            if ((int)parameter! == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else
            {
                Interlocked.Increment(ref secondRan);
            }
        }, semaphore: 1);

        command.Dequeued += e =>
        {
            if ((int)e.Parameter! == 2)
            {
                command.ClearAsync().GetAwaiter().GetResult();
            }
        };

        command.Execute(1);
        await firstStarted.Task.WaitAsync(CommandTestKit.Timeout);

        var second = command.ExecuteAndWaitAsync(2);
        await CommandTestKit.WaitUntilAsync(() => command.PendingCount == 1);
        releaseFirst.TrySetResult();

        var completion = await second.WaitAsync(CommandTestKit.Timeout);
        Assert.AreEqual(CommandOutcome.Canceled, completion.Outcome);
        Assert.AreEqual(0, Volatile.Read(ref secondRan), "a body cleared from its Dequeued handler must never start");
    }

    [TestMethod]
    public async Task NewCallDuringDrainWithFreeCapacity_QueuesBehindAlreadyDequeuedItem()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseThird = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<int>();
        VeloxCommand? command = null;

        command = new VeloxCommand(async (parameter, _) =>
        {
            var id = (int)parameter!;
            order.Enqueue(id);
            if (id == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }
            else if (id == 2)
            {
                await releaseSecond.Task.ConfigureAwait(false);
            }
            else if (id == 3)
            {
                await releaseThird.Task.ConfigureAwait(false);
            }
        }, semaphore: 1);

        command.Dequeued += e =>
        {
            if ((int)e.Parameter! == 2)
            {
                command.Execute(3);
            }
        };

        command.Execute(1);
        await firstStarted.Task.WaitAsync(CommandTestKit.Timeout);
        command.Execute(2);
        await CommandTestKit.WaitUntilAsync(() => command.PendingCount == 1);

        // 容量提升后 2 正在被排空，此时 active=2 < max=3 仍有空位；3 必须排在 2 之后启动。
        await command.ChangeSemaphoreAsync(3);

        releaseFirst.TrySetResult();
        releaseSecond.TrySetResult();
        releaseThird.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, order.ToArray());
    }

    [TestMethod]
    public async Task CommandCompletionAsResultType_DoesNotCollideWithBoxedWaitSink()
    {
        var inner = new CommandCompletion(CommandOutcome.Failed, new InvalidOperationException("inner"), "payload");
        var typedGate = new TaskCompletionSource<CommandCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        var typedCommand = new VeloxCommand<int, CommandCompletion>((_, _) => typedGate.Task);

        var typedTask = typedCommand.ExecuteAsync(1, CancellationToken.None);
        typedGate.TrySetResult(inner);
        var typedResult = await typedTask.WaitAsync(CommandTestKit.Timeout);
        Assert.AreEqual(inner.Outcome, typedResult.Outcome);
        Assert.AreSame(inner.Exception, typedResult.Exception);
        Assert.AreEqual(inner.Result, typedResult.Result);

        var boxedGate = new TaskCompletionSource<CommandCompletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        var boxedCommand = new VeloxCommand<int, CommandCompletion>((_, _) => boxedGate.Task);
        var boxedTask = ((IVeloxCommandCompletion)boxedCommand).ExecuteAndWaitAsync(1);
        boxedGate.TrySetResult(inner);
        var boxedResult = await boxedTask.WaitAsync(CommandTestKit.Timeout);
        Assert.AreEqual(CommandOutcome.Completed, boxedResult.Outcome);
        Assert.AreEqual(inner, boxedResult.Result);
    }


    [TestMethod]
    public async Task FreeCapacity_WhileDrainerIsInsideSynchronousBody_StillAcceptsNewWork()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseSecond = new ManualResetEventSlim();
        var thirdRan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var command = new VeloxCommand((parameter, _) =>
        {
            var id = (int)parameter!;
            if (id == 1)
            {
                firstStarted.TrySetResult();
                return releaseFirst.Task;
            }

            if (id == 2)
            {
                secondStarted.TrySetResult();
                releaseSecond.Wait();
                return Task.CompletedTask;
            }

            thirdRan.TrySetResult();
            releaseSecond.Set();
            return Task.CompletedTask;
        }, semaphore: 1);

        command.Execute(1);
        await firstStarted.Task.WaitAsync(CommandTestKit.Timeout);
        command.Execute(2);
        await CommandTestKit.WaitUntilAsync(() => command.PendingCount == 1);

        // 提高容量后排空线程同步进入 2 的阻塞体；此时仍有空槽，新调用必须能直接启动，不能被排空标志卡死。
        var changeSemaphore = Task.Run(() => command.ChangeSemaphoreAsync(3));
        await secondStarted.Task.WaitAsync(CommandTestKit.Timeout);

        var third = command.ExecuteAsync(3);
        await third.WaitAsync(CommandTestKit.Timeout);
        await thirdRan.Task.WaitAsync(CommandTestKit.Timeout);

        await changeSemaphore.WaitAsync(CommandTestKit.Timeout);
        releaseFirst.TrySetResult();
        await CommandTestKit.WaitUntilAsync(() => !command.IsBusy);
    }

    [TestMethod]
    public void SyncTypedWait_DoesNotAllocateACompletionSourceForASynchronousBody()
    {
        var command = VeloxCommand.CreateTypedTaskOnlyWithParameter<int>(static _ => Task.CompletedTask);
        for (var i = 0; i < 256; i++)
        {
            _ = command.ExecuteAsync(42, CancellationToken.None).GetAwaiter().GetResult();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 4096; i++)
        {
            _ = command.ExecuteAsync(42, CancellationToken.None).GetAwaiter().GetResult();
        }

        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 4096;
        Assert.IsTrue(bytes <= 136, $"a synchronous typed wait allocated {bytes} B per execution");
    }

    [TestMethod]
    public void SyncUntypedWait_DoesNotAllocateACompletionSourceForASynchronousBody()
    {
        var command = new VeloxCommand(() => { });
        for (var i = 0; i < 256; i++)
        {
            _ = command.ExecuteAndWaitAsync(null).GetAwaiter().GetResult();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 4096; i++)
        {
            _ = command.ExecuteAndWaitAsync(null).GetAwaiter().GetResult();
        }

        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 4096;
        Assert.IsTrue(bytes <= 160, $"a synchronous untyped wait allocated {bytes} B per execution");
    }
}
