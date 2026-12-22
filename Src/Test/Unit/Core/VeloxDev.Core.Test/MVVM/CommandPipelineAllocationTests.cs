using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Exact per-execution allocation ceilings for the command pipeline fast paths.</summary>
[TestClass]
[DoNotParallelize]
public class CommandPipelineAllocationTests
{
    private const int Iterations = 50_000;

    [TestMethod]
    public void Execute_NoSubscribers_AllocatesAtMostSeventyTwoBytes()
    {
        var command = new VeloxCommand(() => { });

        var bytes = MeasurePerExecution(command);

        Assert.IsTrue(
            bytes <= 72,
            $"a bare execution allocated {bytes} B; the accepted ceiling is the settled CommandEventArgs size");
    }

    [TestMethod]
    public void Execute_AllEventsSubscribed_AllocatesAtMostTheItemPlusThreeCopies()
    {
        var command = new VeloxCommand(() => { });
        command.Created += Noop;
        command.Enqueued += Noop;
        command.Dequeued += Noop;
        command.Started += Noop;
        command.Completed += Noop;
        command.Failed += Noop;
        command.Canceled += Noop;
        command.Exited += Noop;

        var bytes = MeasurePerExecution(command);

        Assert.IsTrue(
            bytes <= 288,
            $"an execution with every event subscribed allocated {bytes} B");
    }

    [TestMethod]
    public void LockUnlock_AllocatesNothing()
    {
        var command = new VeloxCommand(() => { });

        var bytes = MeasurePerOperation(() =>
        {
            command.Lock();
            command.Unlock();
        });

        Assert.AreEqual(0L, bytes, "idle control calls must not allocate");
    }

    [TestMethod]
    public void Clear_Idle_AllocatesNothing()
    {
        var command = new VeloxCommand(() => { });

        var bytes = MeasurePerOperation(command.Clear);

        Assert.AreEqual(0L, bytes, "clearing an idle command must not allocate");
    }

    [TestMethod]
    public void InterruptAndContinue_Idle_AllocateNothing()
    {
        var command = new VeloxCommand(() => { });

        var bytes = MeasurePerOperation(() =>
        {
            command.Interrupt();
            command.Continue();
        });

        Assert.AreEqual(0L, bytes, "idle interrupt/continue must not allocate");
    }

    private static long MeasurePerExecution(VeloxCommand command)
    {
        for (var i = 0; i < 64; i++) command.Execute(null);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++) command.Execute(null);
        var after = GC.GetAllocatedBytesForCurrentThread();
        Assert.IsFalse(command.IsBusy, "the synchronous body must finish inline for this measurement to be valid");
        return (after - before) / Iterations;
    }

    private static long MeasurePerOperation(Action operation)
    {
        for (var i = 0; i < 1024; i++) operation();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++) operation();
        var after = GC.GetAllocatedBytesForCurrentThread();
        return (after - before) / Iterations;
    }

    private static void Noop(CommandEventArgs e) => _ = e;
}
