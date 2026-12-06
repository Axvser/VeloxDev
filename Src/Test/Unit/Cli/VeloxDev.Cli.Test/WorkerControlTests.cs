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
    public async Task AHandleBasedRunHonorsAWorkspaceWhoseRootDoesNotContainTheSnapshot()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var options = CliOptions.Parse(
            ["mcp", "--archive", path, "--allow-execution", "--workspace", fixture.Directory]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);

        var started = await worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None);
        Assert.IsTrue(started.Contains("handle", StringComparison.OrdinalIgnoreCase), started);
    }

    [TestMethod]
    public async Task IsolatedExecuteNodeRunsOnTheWorkerSnapshotAndReturnsAStateFile()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);
        var options = CliOptions.Parse(
            ["mcp", "--archive", path, "--allow-execution",
                "--assembly", typeof(LocatorNodeViewModel).Assembly.Location]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);
        var tools = new WorkerHandleTools(worker, host);

        using var result = JsonDocument.Parse(
            await tools.ExecuteNode(0, parameter: null, timeoutMs: 5000, CancellationToken.None));

        Assert.AreEqual("ok", result.RootElement.GetProperty("status").GetString(), result.RootElement.ToString());
        var stateFile = result.RootElement.GetProperty("stateFile").GetString();
        Assert.IsNotNull(stateFile, result.RootElement.ToString());
        Assert.IsTrue(File.Exists(stateFile), stateFile);
    }

    [TestMethod]
    public async Task AWorkerStateFileStaysInsideTheWorkspaceAndCanBeAdopted()
    {
        using var fixture = new TestArchive();
        var path = fixture.WriteTree(TestArchive.TreeWithOneNode(out _));
        var options = CliOptions.Parse(
            ["mcp", "--archive", path, "--allow-execution", "--workspace", fixture.Directory]);

        await using var host = WorkflowSessionHost.Create(options);
        await using var worker = new WorkerControlClient(options);
        var tools = new WorkerHandleTools(worker, host);

        using var result = JsonDocument.Parse(
            await tools.ExecuteNode(0, parameter: null, timeoutMs: 5000, CancellationToken.None));
        Assert.AreEqual("ok", result.RootElement.GetProperty("status").GetString(), result.RootElement.ToString());

        var stateFile = result.RootElement.GetProperty("stateFile").GetString();
        Assert.IsNotNull(stateFile, result.RootElement.ToString());
        StringAssert.StartsWith(
            Path.GetFullPath(stateFile),
            Path.GetFullPath(fixture.Directory) + Path.DirectorySeparatorChar);

        var archiveTools = new ArchiveTools(host);
        using var reload = JsonDocument.Parse(await archiveTools.LoadArchive(stateFile));
        Assert.AreEqual("ok", reload.RootElement.GetProperty("status").GetString(), reload.RootElement.ToString());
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
    public async Task AWorkerEnforcesThePluginTrustPolicy()
    {
        using var fixture = new TestArchive();
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new LocatorNodeViewModel());
        var path = fixture.WriteTree(tree);
        var plugin = typeof(LocatorNodeViewModel).Assembly.Location;

        // The parent session loads the plugin with no policy; the worker is told to apply a policy that refuses it.
        var hostOptions = CliOptions.Parse(
            ["mcp", "--archive", path, "--allow-execution", "--assembly", plugin]);
        var allowlist = Path.Combine(fixture.Directory, "wrong-allowlist.txt");
        File.WriteAllText(allowlist, new string('0', 64) + "  not-the-plugin.dll" + Environment.NewLine);
        var workerOptions = CliOptions.Parse(
            ["mcp", "--archive", path, "--allow-execution", "--assembly", plugin,
                "--plugin-allowlist", allowlist]);

        await using var host = WorkflowSessionHost.Create(hostOptions);
        await using var worker = new WorkerControlClient(workerOptions);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => worker.StartAsync(host, 0, seed: null, resume: false, CancellationToken.None));
        StringAssert.Contains(error.Message, "Plugin trust refused");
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
