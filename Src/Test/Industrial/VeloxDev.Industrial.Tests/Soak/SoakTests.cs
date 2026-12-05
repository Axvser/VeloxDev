using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using VeloxDev.Core.Test.WorkflowSystem.CompilerEx;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Industrial.Tests.Soak;

/// <summary>
/// A repeated mixed workload — engine run, tree serialization, checkpoint save/load — that must not grow the
/// managed heap or strand threads.
/// </summary>
/// <remarks>
/// The duration is <c>VELOXDEV_SOAK_SECONDS</c>; the default is short enough for a developer run, while the
/// nightly workflow sets it to thirty minutes. The pass/fail signal is retention after a full collection, not
/// the transient allocation of any one cycle.
/// </remarks>
[TestClass]
[TestCategory("Soak")]
public sealed class SoakTests
{
    private readonly List<string> _directories = [];

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Removes every scratch directory created by the soak.</summary>
    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories) Scratch.Delete(directory);
        _directories.Clear();
    }

    /// <summary>
    /// Runs the mixed workload for the configured duration and asserts that retained memory and thread count stay
    /// bounded.
    /// </summary>
    [TestMethod]
    public async Task MixedWorkload_DoesNotGrowTheHeapOrStrandThreads()
    {
        var seconds = ReadSeconds();
        var directory = NewDirectory();
        var checkpointPath = Path.Combine(directory, "soak-checkpoint.json");

        var (start, chainNodes) = BuildChain(100);
        var graph = ProbeGraph.Compile(start);

        // 预热：JIT、池、首次文件创建都不该算进保留量。
        for (var cycle = 0; cycle < 3; cycle++)
        {
            await RunCycleAsync(cycle, graph, checkpointPath);
            ResetProbeState(chainNodes);
        }

        var baselineHeap = ForceCollection();
        var baselineThreads = ThreadCount();
        var clock = Stopwatch.StartNew();
        var cycles = 0;
        var midCaptured = false;
        long midHeap = baselineHeap;
        var probes = new List<WeakReference>(64);
        var sampler = SoakSampler.ForEnvironment();

        sampler?.Write(clock.Elapsed, cycles, baselineHeap, ThreadCount(), probes);

        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            probes.Add(await RunCycleAsync(cycles + 3, graph, checkpointPath));
            ResetProbeState(chainNodes);
            if (probes.Count > 64) probes.RemoveAt(0);
            cycles++;

            if (!midCaptured && clock.Elapsed >= TimeSpan.FromSeconds(seconds / 2d))
            {
                midHeap = ForceCollection();
                midCaptured = true;
            }

            if (sampler is not null && sampler.IsDue(clock.Elapsed))
            {
                sampler.Write(clock.Elapsed, cycles, ForceCollection(), ThreadCount(), probes);
            }
        }

        clock.Stop();
        var endHeap = ForceCollection();
        sampler?.Write(clock.Elapsed, cycles, endHeap, ThreadCount(), probes);
        var retained = endHeap - baselineHeap;
        var secondHalfGrowth = endHeap - midHeap;
        var threadDelta = ThreadCount() - baselineThreads;
        var aliveProbes = probes.Count(probe => probe.IsAlive);
        var memory = GC.GetGCMemoryInfo();

        TestContext.WriteLine(
            $"soak {seconds}s: {cycles} cycles, baseline {baselineHeap / 1024d / 1024d:F2} MB, " +
            $"mid {midHeap / 1024d / 1024d:F2} MB, end {endHeap / 1024d / 1024d:F2} MB, " +
            $"retained {retained / 1024d / 1024d:F2} MB, second-half {secondHalfGrowth / 1024d / 1024d:F2} MB, " +
            $"heap {memory.HeapSizeBytes / 1024d / 1024d:F2} MB, fragmented {memory.FragmentedBytes / 1024d / 1024d:F2} MB, " +
            $"committed {memory.TotalCommittedBytes / 1024d / 1024d:F2} MB, thread delta {threadDelta}, " +
            $"live probes {aliveProbes}/{probes.Count}; {MachineProfile.Current.Describe()}");

        // 绝对保留量包含运行时/序列化器的固定缓存；真正会掩盖泄漏的是后半段还在线性增长。
        Assert.IsTrue(
            retained < 96L * 1024 * 1024,
            $"the soak retained {retained / 1024d / 1024d:F1} MB after {cycles} cycles (budget 96 MB)");
        Assert.IsTrue(
            secondHalfGrowth < 16L * 1024 * 1024,
            $"the second half retained another {secondHalfGrowth / 1024d / 1024d:F1} MB over {cycles} cycles (budget 16 MB)");
        Assert.IsTrue(
            Math.Abs(threadDelta) <= 16,
            $"thread count moved from {baselineThreads} to {baselineThreads + threadDelta}");
        // 最后一两个 cycle 的对象可能还在 JIT 栈帧里；真正的泄漏会让 64 个探针全部存活。
        Assert.IsTrue(
            aliveProbes <= 2,
            $"{aliveProbes}/{probes.Count} recent cycle trees are still rooted; a completed cycle must be collectable");
    }

    private static async Task<WeakReference> RunCycleAsync(int cycle, CompiledGraph graph, string checkpointPath)
    {
        var context = new RuntimeContext { MaxRetainedLogs = 0 };
        await new RuntimeEngine().RunAsync(graph, context, CancellationToken.None).ConfigureAwait(false);
        if (context.Outcome != RunOutcome.Completed)
        {
            Assert.Fail($"soak cycle {cycle} ended with {context.Outcome}");
        }

        var tree = BuildTree(100);
        var document = tree.Serialize();
        var restored = VeloxJsonSerializer.Deserialize<TreeDefaultViewModel>(document);
        Assert.IsNotNull(restored);
        Assert.HasCount(100, restored.Nodes);

        var store = new FileCheckpointStore(checkpointPath);
        await store.SaveAsync(Checkpoint(cycle, 50), CancellationToken.None).ConfigureAwait(false);
        var loaded = await store.LoadAsync(CancellationToken.None).ConfigureAwait(false);
        Assert.IsNotNull(loaded);
        Assert.HasCount(50, loaded.Outputs);

        return new WeakReference(restored);
    }

    private static TreeDefaultViewModel BuildTree(int count)
    {
        var tree = new TreeDefaultViewModel();
        for (var index = 0; index < count; index++)
        {
            var node = new NodeDefaultViewModel();
            tree.GetHelper().CreateNode(node);
            node.Anchor = new Anchor((index % 10) * 200d, (index / 10) * 120d, 0);
            node.Size = new Size(160d, 80d);
            node.CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneBoth });
        }

        return tree;
    }

    private static ExecutionCheckpoint Checkpoint(int attempt, int entries)
    {
        var outputs = new Dictionary<string, object?>(entries);
        for (var index = 0; index < entries; index++)
        {
            outputs[$"n{index}"] = index.ToString(CultureInfo.InvariantCulture);
        }

        return new ExecutionCheckpoint
        {
            Attempt = attempt,
            Data = "soak",
            Outputs = outputs,
            Shape = outputs.Keys.ToList(),
        };
    }

    // 探针节点会记录每次驱动并保留注入的会话；复用同一张图时不清空，这些记录本身就会伪装成泄漏。
    private static void ResetProbeState(List<ProbeNode> nodes)
    {
        foreach (var node in nodes)
        {
            node.Calls.Clear();
            node.ReceivedContexts.Clear();
        }
    }

    private static (ProbeNode Start, List<ProbeNode> Nodes) BuildChain(int count)
    {
        var nodes = new List<ProbeNode>(count);
        for (var index = 0; index < count; index++)
        {
            nodes.Add(new ProbeNode($"n{index}") { Handler = (_, _) => "ok" });
        }

        for (var index = 0; index + 1 < count; index++)
        {
            ProbeGraph.Wire(nodes[index], nodes[index + 1]);
        }

        return (nodes[0], nodes);
    }

    private static int ReadSeconds()
    {
        var text = Environment.GetEnvironmentVariable("VELOXDEV_SOAK_SECONDS");
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : 15;
    }

    private static long ForceCollection()
    {
        // 序列化文档常落在 LOH；不压实会把空闲段算成增长，看起来像泄漏。
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        for (var index = 0; index < 3; index++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static int ThreadCount() => Process.GetCurrentProcess().Threads.Count;

    // 采样只在设置 VELOXDEV_SOAK_SAMPLES 时开启；默认路径完全不碰文件。
    private sealed class SoakSampler
    {
        private readonly string _path;
        private readonly TimeSpan _interval;
        private TimeSpan _next;
        private bool _headerWritten;

        private SoakSampler(string path, TimeSpan interval)
        {
            _path = path;
            _interval = interval;
            _next = interval;
        }

        public static SoakSampler? ForEnvironment()
        {
            var path = Environment.GetEnvironmentVariable("VELOXDEV_SOAK_SAMPLES");
            if (string.IsNullOrWhiteSpace(path)) return null;

            var seconds = int.TryParse(
                Environment.GetEnvironmentVariable("VELOXDEV_SOAK_SAMPLE_SECONDS"),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                ? parsed
                : 5;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            return new SoakSampler(path, TimeSpan.FromSeconds(seconds));
        }

        public bool IsDue(TimeSpan elapsed) => elapsed >= _next;

        public void Write(TimeSpan elapsed, int cycles, long heap, int threads, List<WeakReference> probes)
        {
            while (_next <= elapsed) _next += _interval;

            var alive = probes.Count(probe => probe.IsAlive);
            var line = string.Join(',',
                elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture),
                cycles.ToString(CultureInfo.InvariantCulture),
                heap.ToString(CultureInfo.InvariantCulture),
                GC.CollectionCount(0).ToString(CultureInfo.InvariantCulture),
                GC.CollectionCount(1).ToString(CultureInfo.InvariantCulture),
                GC.CollectionCount(2).ToString(CultureInfo.InvariantCulture),
                threads.ToString(CultureInfo.InvariantCulture),
                alive.ToString(CultureInfo.InvariantCulture));

            if (!_headerWritten)
            {
                if (!File.Exists(_path) || new FileInfo(_path).Length == 0)
                {
                    File.AppendAllText(
                        _path,
                        "elapsed_seconds,cycles,heap_bytes,gen0,gen1,gen2,threads,live_probes" + Environment.NewLine);
                }

                _headerWritten = true;
            }

            File.AppendAllText(_path, line + Environment.NewLine);
        }
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }
}
