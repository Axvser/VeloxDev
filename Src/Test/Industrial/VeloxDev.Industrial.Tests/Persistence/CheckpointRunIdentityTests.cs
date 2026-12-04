using System.Diagnostics;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// A checkpoint belongs to one run: a store can reject another run's document, and a cross-process lock file
/// keeps two stores from writing the same path at once.
/// </summary>
[TestClass]
public sealed class CheckpointRunIdentityTests
{
    private readonly List<string> _directories = [];

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Removes scratch directories.</summary>
    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories) Scratch.Delete(directory);
        _directories.Clear();
    }

    /// <summary>A store with an expected run id refuses another run's save and load; its own still round-trips.</summary>
    [TestMethod]
    public async Task AStoreWithAnExpectedRunId_RefusesAnotherRun()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var first = new FileCheckpointStore(path, runId: "run-a");
        await first.SaveAsync(Checkpoint("run-a"), CancellationToken.None);

        var second = new FileCheckpointStore(path, runId: "run-b");
        var save = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => second.SaveAsync(Checkpoint("run-b"), CancellationToken.None));
        StringAssert.Contains(save.Message, "run-a");
        StringAssert.Contains(save.Message, "run-b");

        var load = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => second.LoadAsync(CancellationToken.None));
        StringAssert.Contains(load.Message, path);

        var loaded = await first.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(loaded);
        Assert.AreEqual("run-a", loaded.RunId);
    }

    /// <summary>Two runs cannot overwrite each other's file; the first run's document stays intact.</summary>
    [TestMethod]
    public async Task TwoRunStoresOnOnePath_KeepTheFirstRunsDocument()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var first = new FileCheckpointStore(path, runId: "run-a");
        var second = new FileCheckpointStore(path, runId: "run-b");
        await first.SaveAsync(Checkpoint("run-a"), CancellationToken.None);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => second.SaveAsync(Checkpoint("run-b"), CancellationToken.None));

        var loaded = await first.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(loaded);
        Assert.AreEqual("run-a", loaded.RunId);
    }

    /// <summary>A resumed run adopts the checkpoint's id; a different explicit id is refused before the session runs.</summary>
    [TestMethod]
    public async Task EngineResume_AdoptsTheCheckpointRunId_AndRefusesAMismatch()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var store = new FileCheckpointStore(path);
        var (start, _) = BuildChain(4);
        var graph = ProbeGraph.Compile(start);

        var first = new RuntimeContext { RunId = "run-a", CheckpointStore = store, MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(graph, first, CancellationToken.None);
        var checkpoint = await store.LoadAsync(CancellationToken.None);
        Assert.IsNotNull(checkpoint);
        Assert.AreEqual("run-a", checkpoint.RunId);

        var adopted = new RuntimeContext { MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(graph, adopted, CancellationToken.None, checkpoint);
        Assert.AreEqual("run-a", adopted.RunId, "a context without an id adopts the checkpoint's");

        var mismatched = new RuntimeContext { RunId = "run-b", MaxRetainedLogs = 0 };
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => new RuntimeEngine().RunAsync(graph, mismatched, CancellationToken.None, checkpoint));
        Assert.AreEqual("Idle", mismatched.Status, "the mismatch is refused before the session is touched");
        Assert.IsFalse(mismatched.IsRunning);
    }

    /// <summary>A lock held by another owner makes a save fail with a clear message instead of waiting forever.</summary>
    [TestMethod]
    public async Task AHeldLockFile_MakesASaveFailWithinTheRetryBudget()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "run.json");
        var store = new FileCheckpointStore(path);
        using var held = new FileStream(
            path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var clock = Stopwatch.StartNew();
        var exception = await Assert.ThrowsExactlyAsync<IOException>(
            () => store.SaveAsync(Checkpoint(null), CancellationToken.None));
        clock.Stop();

        StringAssert.Contains(exception.Message, ".lock");
        Assert.IsTrue(clock.Elapsed < TimeSpan.FromSeconds(10), $"the save waited {clock.Elapsed}");
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }

    private static ExecutionCheckpoint Checkpoint(string? runId, int entries = 10)
    {
        var outputs = new Dictionary<string, object?>(entries);
        for (var index = 0; index < entries; index++) outputs[$"n{index}"] = index;
        return new ExecutionCheckpoint
        {
            RunId = runId,
            Attempt = 1,
            Data = "root",
            Outputs = outputs,
            Shape = outputs.Keys.ToList(),
            Types = outputs.Keys.Select(_ => "ProbeNode").ToList(),
        };
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });

        for (var index = 0; index + 1 < count; index++)
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);

        return (nodes[0], nodes);
    }
}
