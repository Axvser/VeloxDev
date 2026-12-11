using System.Collections.Concurrent;
using System.Globalization;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;
using VeloxDev.Serialization;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// File-backed checkpoint durability: a reader never sees a half-written document, corruption is reported rather
/// than silently treated as "no checkpoint", and independent store instances can share one path without leaving
/// a broken file.
/// </summary>
[TestClass]
public sealed class CheckpointDurabilityTests
{
    private const int TornReadEntries = 2_000;
    private const int TornReadSaves = 20;

    private readonly List<string> _directories = [];

    /// <summary>Gets the per-test output sink.</summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>Removes every scratch directory created by the test.</summary>
    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories) Scratch.Delete(directory);
        _directories.Clear();
    }

    /// <summary>
    /// A writer saving 2,000-entry checkpoints while a second store instance reads never exposes a partial
    /// document: every successful read is a complete, parseable checkpoint.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentSavesAndLoads_NeverExposeATornCheckpoint(bool offloadWrites)
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var writerStore = new FileCheckpointStore(path, offloadWrites);
        var readerStore = new FileCheckpointStore(path);

        await writerStore.SaveAsync(Checkpoint(0, TornReadEntries), CancellationToken.None);

        var errors = new ConcurrentBag<string>();
        var reads = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var writer = Task.Run(async () =>
        {
            for (var attempt = 1; attempt <= TornReadSaves; attempt++)
            {
                stop.Token.ThrowIfCancellationRequested();
                await writerStore.SaveAsync(Checkpoint(attempt, TornReadEntries), stop.Token).ConfigureAwait(false);
                await Task.Delay(1, stop.Token).ConfigureAwait(false);
            }
        });

        var reader = Task.Run(async () =>
        {
            while (!writer.IsCompleted && !stop.IsCancellationRequested)
            {
                try
                {
                    var loaded = await readerStore.LoadAsync(stop.Token).ConfigureAwait(false);
                    if (loaded is null)
                    {
                        errors.Add("a saved checkpoint read back as null");
                    }
                    else if (loaded.Outputs.Count != TornReadEntries)
                    {
                        errors.Add($"torn read: {loaded.Outputs.Count}/{TornReadEntries} entries");
                    }
                    else if (loaded.Attempt is < 0 or > TornReadSaves)
                    {
                        errors.Add($"impossible attempt {loaded.Attempt}");
                    }
                    else
                    {
                        Interlocked.Increment(ref reads);
                    }
                }
                catch (InvalidDataException exception)
                {
                    errors.Add("torn read threw: " + exception.Message);
                }
                catch (IOException exception)
                {
                    errors.Add("read failed: " + exception.Message);
                }

                await Task.Delay(1, stop.Token).ConfigureAwait(false);
            }
        });

        await Task.WhenAll(writer, reader);

        Assert.IsEmpty(errors.ToArray(), string.Join(Environment.NewLine, errors.Take(5)));
        Assert.IsTrue(reads > 0, "the reader never observed a saved checkpoint");

        TestContext.WriteLine(
            $"parallel reads={reads}, saves={TornReadSaves}, entries={TornReadEntries}, offload={offloadWrites}");
    }

    /// <summary>
    /// A load that starts while a save holds the lock and the target is transiently absent — the window in which
    /// <c>File.Replace</c> moves the directory entry — must wait for the save, not report the checkpoint as never
    /// saved. Regression for a pre-lock <c>File.Exists</c> fast path that read that window as "no checkpoint".
    /// </summary>
    [TestMethod]
    public async Task LoadDuringSave_WaitsWhenTheTargetIsTransientlyAbsent()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var saved = Checkpoint(1, entries: 5);

        await new FileCheckpointStore(path).SaveAsync(saved, CancellationToken.None);

        // 模拟保存方的替换窗口：它已创建并持有 .lock，而目标文件此刻不可见。
        Task<ExecutionCheckpoint?> load;
        using (var saveInProgress = new FileStream(
                   path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            File.Delete(path);

            load = new FileCheckpointStore(path).LoadAsync(CancellationToken.None);
            await Task.Delay(150);

            Assert.IsFalse(
                load.IsCompleted,
                "a load must wait for the in-progress save instead of reporting the target as never saved");

            await File.WriteAllTextAsync(path, saved.SerializeCheckpoint());
        }

        var loaded = await load;
        Assert.IsNotNull(loaded);
        Assert.AreEqual(saved.Outputs.Count, loaded.Outputs.Count);
    }

    /// <summary>
    /// A file with content that is not a checkpoint is corruption and must be reported, not returned as
    /// <see langword="null"/>.
    /// </summary>
    [TestMethod]
    public async Task TruncatedFile_IsReportedAsCorrupt()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var complete = Checkpoint(1, entries: 10).SerializeCheckpoint();
        await File.WriteAllTextAsync(path, complete[..(complete.Length / 2)]);

        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(path).LoadAsync(CancellationToken.None));

        StringAssert.Contains(exception.Message, path, "the failure must name the file a host has to inspect");
    }

    /// <summary>An empty file means nothing was saved yet; it is not corruption.</summary>
    [TestMethod]
    public async Task EmptyFile_MeansNothingWasSaved()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        await File.WriteAllTextAsync(path, string.Empty);

        var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

        Assert.IsNull(loaded);
    }

    /// <summary>Text that is not JSON is corruption, and the file store says so.</summary>
    [TestMethod]
    public async Task UnrelatedText_IsReportedAsCorrupt()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        await File.WriteAllTextAsync(path, "not a checkpoint");

        await Assert.ThrowsExactlyAsync<InvalidDataException>(
            () => new FileCheckpointStore(path).LoadAsync(CancellationToken.None));
    }

    /// <summary>
    /// Two store instances — the shape of two processes sharing one checkpoint path — never leave a broken file;
    /// the last complete save wins whole.
    /// </summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TwoStoresOnOnePath_LeaveAWholeCheckpoint(bool offloadWrites)
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var first = new FileCheckpointStore(path, offloadWrites);
        var second = new FileCheckpointStore(path, offloadWrites);

        for (var attempt = 0; attempt < 50; attempt++)
        {
            await first.SaveAsync(Checkpoint(1, entries: 100), CancellationToken.None);
            await second.SaveAsync(Checkpoint(2, entries: 100), CancellationToken.None);
        }

        var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);

        Assert.IsNotNull(loaded);
        Assert.AreEqual(100, loaded.Outputs.Count, "the winning document is complete");
        Assert.IsTrue(loaded.Attempt is 1 or 2, $"the winner is one whole save, not a mix; got attempt {loaded.Attempt}");
    }

    /// <summary>
    /// The offloaded-write mode produces the same document; it exists so a UI host can keep its thread free.
    /// </summary>
    [TestMethod]
    public async Task OffloadedWrites_ProduceTheSameCheckpoint()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var checkpoint = Checkpoint(7, entries: 500);

        var store = new FileCheckpointStore(path, offloadWrites: true);
        Assert.IsTrue(store.OffloadWrites);
        await store.SaveAsync(checkpoint, CancellationToken.None);

        var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);
        Assert.IsNotNull(loaded);
        Assert.AreEqual(checkpoint.Outputs.Count, loaded.Outputs.Count);
        Assert.AreEqual(checkpoint.Attempt, loaded.Attempt);
    }

    /// <summary>
    /// The offloaded path serializes before it yields, so mutating the checkpoint after the call must not change
    /// what reaches the file.
    /// </summary>
    [TestMethod]
    public async Task OffloadedWrite_CapturesTheSnapshotAtCallTime()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var checkpoint = Checkpoint(1, entries: 100);
        var store = new FileCheckpointStore(path, offloadWrites: true);

        var save = store.SaveAsync(checkpoint, CancellationToken.None);
        checkpoint.Outputs["late"] = "late";
        await save;

        var loaded = await new FileCheckpointStore(path).LoadAsync(CancellationToken.None);
        Assert.IsNotNull(loaded);
        Assert.IsFalse(loaded.Outputs.ContainsKey("late"), "a later mutation must not reach the saved document");
    }

    /// <summary>The two write modes must produce byte-identical documents.</summary>
    [TestMethod]
    public async Task BothWriteModes_ProduceTheSameBytes()
    {
        var directory = NewDirectory();
        var streaming = Path.Combine(directory, "streaming.json");
        var offloaded = Path.Combine(directory, "offloaded.json");
        var checkpoint = Checkpoint(3, entries: 200);

        await new FileCheckpointStore(streaming).SaveAsync(checkpoint, CancellationToken.None);
        await new FileCheckpointStore(offloaded, offloadWrites: true).SaveAsync(checkpoint, CancellationToken.None);

        CollectionAssert.AreEqual(File.ReadAllBytes(streaming), File.ReadAllBytes(offloaded));
    }

    /// <summary>The pooled offload path must not fall back to a whole-document per-save allocation.</summary>
    [TestMethod]
    public async Task OffloadedLargeCheckpoint_StaysWithinAllocationBudget()
    {
        const int entries = 10_000;
        var path = Path.Combine(NewDirectory(), "run.json");
        var store = new FileCheckpointStore(path, offloadWrites: true);
        var checkpoint = Checkpoint(1, entries, characters: 64);

        // 第一次把池撑到文档大小；测量的是复用后的稳态分配。
        await store.SaveAsync(checkpoint, CancellationToken.None);
        var measurement = await Measure.RunAsync(() => store.SaveAsync(checkpoint, CancellationToken.None));

        Assert.IsTrue(
            measurement.BytesPer(entries) < 256,
            $"offloaded write allocated {measurement.BytesPer(entries):F0} B/entry (budget 256); {measurement.Describe(entries)}");
        TestContext.WriteLine($"offloaded: {measurement.Describe(entries)}");
    }

    /// <summary>A successful save leaves only the checkpoint file, never its temporary sibling.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Saves_LeaveNoTemporaryFilesBehind(bool offloadWrites)
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "run.json");
        var store = new FileCheckpointStore(path, offloadWrites);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            await store.SaveAsync(Checkpoint(attempt, entries: 50), CancellationToken.None);
        }

        var files = Directory.GetFiles(directory).Select(Path.GetFullPath).ToArray();
        CollectionAssert.AreEquivalent(
            new[] { Path.GetFullPath(path), Path.GetFullPath(path + ".lock") },
            files,
            "only the checkpoint and its lock file may remain");
        Assert.IsFalse(files.Any(file => file.EndsWith(".tmp", StringComparison.Ordinal)));
    }

    /// <summary>A 10,000-entry checkpoint round-trips as one document inside the calibrated budget.</summary>
    [TestMethod]
    public async Task LargeCheckpoint_RoundTripsWithinBudget()
    {
        var path = Path.Combine(NewDirectory(), "run.json");
        var store = new FileCheckpointStore(path);
        var checkpoint = Checkpoint(7, entries: 10_000, characters: 64);

        var write = await Measure.RunAsync(() => store.SaveAsync(checkpoint, CancellationToken.None));
        var read = await Measure.RunAsync(async () =>
        {
            var loaded = await store.LoadAsync(CancellationToken.None);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(10_000, loaded.Outputs.Count);
        });

        Assert.IsTrue(
            write.Elapsed < MachineProfile.Budget(10_000),
            $"writing 10,000 entries took {write.Elapsed.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");
        Assert.IsTrue(
            read.Elapsed < MachineProfile.Budget(10_000),
            $"reading 10,000 entries took {read.Elapsed.TotalSeconds:F1} s; {MachineProfile.Current.Describe()}");

        // 保存/读取都走流；先拼整份 string 或 byte[] 会让每条文档再复制两份。
        Assert.IsTrue(
            write.BytesPer(10_000) < 128,
            $"writing 10,000 entries allocated {write.BytesPer(10_000):F0} B/entry (budget 128); {write.Describe(10_000)}");
        Assert.IsTrue(
            read.BytesPer(10_000) < 600,
            $"reading 10,000 entries allocated {read.BytesPer(10_000):F0} B/entry (budget 600); {read.Describe(10_000)}");

        TestContext.WriteLine($"write: {write.Describe(10_000)}; read: {read.Describe(10_000)}");
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }

    private static ExecutionCheckpoint Checkpoint(int attempt, int entries = 100, int characters = 128)
    {
        var outputs = new Dictionary<string, object?>(entries);
        for (var index = 0; index < entries; index++)
        {
            outputs[$"n{index}"] = string.Create(
                characters,
                index,
                static (span, value) =>
                {
                    for (var position = 0; position < span.Length; position++)
                    {
                        span[position] = (char)('a' + (value + position) % 26);
                    }
                });
        }

        return new ExecutionCheckpoint
        {
            Attempt = attempt,
            Data = "root",
            Outputs = outputs,
            Shape = outputs.Keys.ToList(),
            Types = outputs.Keys.Select(key => key + "#type").ToList(),
        };
    }
}
