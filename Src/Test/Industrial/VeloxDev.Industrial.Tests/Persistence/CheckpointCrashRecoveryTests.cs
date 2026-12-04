using System.Diagnostics;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// A real child process is killed after a durable checkpoint; the parent reloads that place and finishes the run.
/// </summary>
/// <remarks>
/// This is the process-level counterpart to the in-process cancellation tests: the helper is blocked inside a node,
/// so the checkpoint on disk is the only state that survives the kill.
/// </remarks>
[TestClass]
public sealed class CheckpointCrashRecoveryTests
{
    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// The helper writes its ready marker at the start of node 51 and blocks; node 50's checkpoint is already on
    /// disk. Killing it must leave a parseable checkpoint with 51 outputs, and resuming must skip exactly those.
    /// </summary>
    [TestMethod]
    public async Task AKilledRun_ResumesFromTheLastDurableCheckpoint()
    {
        const int count = 200;
        const int savedPrefix = 51;

        var directory = Scratch.Create();
        var checkpointPath = Path.Combine(directory, "run.json");
        var readyPath = Path.Combine(directory, "ready.txt");
        Process? process = null;

        try
        {
            var dll = typeof(VeloxDev.Industrial.CrashHost.Program).Assembly.Location;
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add(dll);
            start.ArgumentList.Add("--checkpoint");
            start.ArgumentList.Add(checkpointPath);
            start.ArgumentList.Add("--ready");
            start.ArgumentList.Add(readyPath);
            start.ArgumentList.Add("--nodes");
            start.ArgumentList.Add(count.ToString());

            process = Process.Start(start) ?? throw new InvalidOperationException("the crash helper did not start");

            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!File.Exists(readyPath) && !process.HasExited && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            if (!File.Exists(readyPath))
            {
                var error = process.HasExited ? await process.StandardError.ReadToEndAsync() : string.Empty;
                Assert.Fail($"the helper did not reach the block point (exited={process.HasExited}); {error}");
            }

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var store = new FileCheckpointStore(checkpointPath);
            var checkpoint = await store.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(checkpoint, "the killed process must leave a parseable checkpoint");
            Assert.HasCount(savedPrefix, checkpoint.Outputs, "only the prefix completed before the kill was written");

            var (graphStart, nodes) = BuildChain(count);
            var context = new RuntimeContext { MaxRetainedLogs = 0 };
            await new RuntimeEngine().RunAsync(
                ProbeGraph.Compile(graphStart), context, CancellationToken.None, checkpoint);

            Assert.AreEqual(RunOutcome.Completed, context.Outcome);
            for (var index = 0; index < savedPrefix; index++)
                Assert.AreEqual(0, nodes[index].Calls.Count, $"node {index} was already checkpointed");

            for (var index = savedPrefix; index < count; index++)
                Assert.AreEqual(1, nodes[index].Calls.Count, $"node {index} runs once on the resume");

            TestContext.WriteLine($"killed after {savedPrefix}/{count} nodes; resumed and completed");
        }
        finally
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            process?.Dispose();
            Scratch.Delete(directory);
        }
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
