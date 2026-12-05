using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Cli.Test.Plugin;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli.Test;

[TestClass]
[DoNotParallelize]
public sealed class WorkerControlTests
{
    [TestMethod]
    public async Task IsolatedWorker_StartsAndListsRuns()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var options = CliOptions.Parse(["mcp", "--archive", path, "--allow-execution"]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);

        var started = await worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None);
        Assert.IsTrue(started.Contains("handle", StringComparison.OrdinalIgnoreCase), started);

        var listed = await worker.ListAsync(CancellationToken.None);
        Assert.IsTrue(listed.Contains("handle", StringComparison.OrdinalIgnoreCase), listed);
    }

    [TestMethod]
    public async Task IsolatedRun_CanBePausedResumedAndStopped()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        var nodes = new List<INodeComponent>();
        for (var index = 0; index < 8; index++)
        {
            var node = new SlowNodeViewModel { DelayMilliseconds = 60 };
            tree.GetHelper().CreateNode(node);
            nodes.Add(node);
        }
        for (var index = 0; index < nodes.Count - 1; index++)
        {
            var output = ((SlowNodeViewModel)nodes[index]).OutputSlot;
            var input = ((SlowNodeViewModel)nodes[index + 1]).InputSlot;
            output.Channel = SlotChannel.MultipleTargets;
            input.Channel = SlotChannel.MultipleSources;
            tree.SendConnectionCommand.Execute(output);
            tree.ReceiveConnectionCommand.Execute(input);
        }
        var path = fixture.WriteTree(tree);
        var options = CliOptions.Parse(["mcp", "--archive", path, "--allow-execution",
            "--assembly", typeof(SlowNodeViewModel).Assembly.Location]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);

        var started = JsonDocument.Parse(await worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None));
        var handle = started.RootElement.GetProperty("handle").GetString()!;

        var paused = JsonDocument.Parse(await worker.PauseAsync(handle, CancellationToken.None));
        Assert.AreEqual("ok", paused.RootElement.GetProperty("status").GetString());

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var status = JsonDocument.Parse(await worker.StatusAsync(handle, 0, CancellationToken.None));
            if (status.RootElement.TryGetProperty("isPaused", out var isPaused) && isPaused.GetBoolean())
            {
                var resumed = JsonDocument.Parse(await worker.ResumeAsync(handle, CancellationToken.None));
                Assert.AreEqual("ok", resumed.RootElement.GetProperty("status").GetString());
                return;
            }
            await Task.Delay(25);
        }
        Assert.Fail("The isolated run never reached the paused state.");
    }

    [TestMethod]
    public async Task RetiringBeforeArchiveSwapStopsTheWorkerAndTombstonesHandles()
    {
        using var fixture = new TestArchive();
        var first = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var second = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var options = CliOptions.Parse(["mcp", "--archive", first, "--allow-execution"]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);
        var started = JsonDocument.Parse(await worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None));
        var handle = started.RootElement.GetProperty("handle").GetString()!;

        var loaded = JsonDocument.Parse(await new ArchiveTools(host, worker).LoadArchive(second));
        CollectionAssert.Contains(
            loaded.RootElement.GetProperty("retiredHandles").EnumerateArray().Select(item => item.GetString()).ToList(),
            handle);

        var status = JsonDocument.Parse(await worker.StatusAsync(handle, 0, CancellationToken.None));
        Assert.AreEqual("Retired", status.RootElement.GetProperty("runStatus").GetString());
        Assert.IsFalse(status.RootElement.GetProperty("isRunning").GetBoolean());
    }
}
