using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem.Transactions;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx.Plan;

/// <summary>
/// Part 3/4: the durable file-backed transaction store. One file per transaction, atomic replace without temp
/// leftovers, a held-handle recovery lease, and a per-run cross-instance lock around writes and run-wide reads.
/// </summary>
[TestClass]
public class FileTransactionStoreTests
{
    // 工具启动的进程可能写不进 %TEMP%：与其它探针一致，把临时目录放在测试程序集旁边。
    private static string NewDirectory()
        => Path.Combine(AppContext.BaseDirectory, "veloxdev-txn-tests", Guid.NewGuid().ToString("N"));

    private static void Delete(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static TransactionRecord Record(string id, TransactionState state = TransactionState.Open)
        => new()
        {
            TransactionId = id,
            RunId = "run",
            IdempotencyKey = "run:0:0:1",
            NodeKey = "ProbeNode#0",
            Order = 0,
            RegionPath = "",
            Iteration = 0,
            PassEpoch = 1,
            State = state,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            Attempt = 1,
        };

    [TestMethod]
    public async Task FileStore_SaveThenLoad_ReturnsLatestRecordAtomically()
    {
        var directory = NewDirectory();
        try
        {
            var store = new FileTransactionStore(directory);
            var record = Record("run:0:0:1:1:abc");

            await store.SaveAsync(record, CancellationToken.None);
            var loaded = await store.LoadAsync("run", record.TransactionId, CancellationToken.None);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(TransactionState.Open, loaded!.State);
            Assert.AreEqual(record.NodeKey, loaded.NodeKey);

            record.State = TransactionState.Committing;
            record.UpdatedUtc = DateTime.UtcNow;
            await store.SaveAsync(record, CancellationToken.None);

            loaded = await store.LoadAsync("run", record.TransactionId, CancellationToken.None);
            Assert.AreEqual(TransactionState.Committing, loaded!.State, "the replace publishes the new state");
            Assert.HasCount(1, Directory.GetFiles(Path.Combine(directory, "run"), "*.txn"));
            Assert.IsEmpty(Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories),
                "an atomic save leaves no temporary file behind");
        }
        finally
        {
            Delete(directory);
        }
    }

    [TestMethod]
    public async Task FileStore_LoadOpen_ReturnsEveryNonTerminalRecord()
    {
        var directory = NewDirectory();
        try
        {
            var store = new FileTransactionStore(directory);
            await store.SaveAsync(Record("run:0:0:1:1:a", TransactionState.Open), CancellationToken.None);
            await store.SaveAsync(Record("run:0:0:1:2:b", TransactionState.Committed), CancellationToken.None);
            await store.SaveAsync(Record("run:0:0:1:3:c", TransactionState.RolledBack), CancellationToken.None);
            await store.SaveAsync(Record("run:0:0:1:4:d", TransactionState.Failed), CancellationToken.None);

            var open = await store.LoadOpenAsync("run", CancellationToken.None);

            Assert.HasCount(2, open, "terminal records are swept; Committed stays visible for replay and merge");
            var states = new HashSet<TransactionState>();
            foreach (var record in open) states.Add(record.State);
            CollectionAssert.AreEquivalent(
                new[] { TransactionState.Open, TransactionState.Committed },
                new List<TransactionState>(states));
        }
        finally
        {
            Delete(directory);
        }
    }

    [TestMethod]
    public async Task FileStore_LoadOpen_IgnoresTemporaryFiles()
    {
        var directory = NewDirectory();
        try
        {
            var store = new FileTransactionStore(directory);
            await store.SaveAsync(Record("run:0:0:1:1:a"), CancellationToken.None);

            var runDirectory = Path.Combine(directory, "run");
            Directory.CreateDirectory(runDirectory);
            await File.WriteAllTextAsync(Path.Combine(runDirectory, "orphan.tmp"), "{ half a record");

            var open = await store.LoadOpenAsync("run", CancellationToken.None);
            Assert.HasCount(1, open, "a crashed temporary file is not a transaction record");
        }
        finally
        {
            Delete(directory);
        }
    }

    [TestMethod]
    public async Task FileStore_Lease_IsExclusiveUntilReleased()
    {
        var directory = NewDirectory();
        try
        {
            var first = new FileTransactionStore(directory);
            var second = new FileTransactionStore(directory);

            Assert.IsTrue(await first.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None));
            Assert.IsTrue(
                await first.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None),
                "the holder re-enters its own lease");
            Assert.IsFalse(
                await second.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None));

            await ((ITransactionRecoveryLease)first).ReleaseRecoveryLeaseAsync("run", CancellationToken.None);

            Assert.IsTrue(
                await second.TryAcquireRecoveryLeaseAsync("run", TimeSpan.FromMinutes(1), CancellationToken.None),
                "a released lease is available to the next caller");
            await ((ITransactionRecoveryLease)second).ReleaseRecoveryLeaseAsync("run", CancellationToken.None);
        }
        finally
        {
            Delete(directory);
        }
    }

    [TestMethod]
    public async Task FileStore_ConcurrentWriters_AreSerializedByTheRunLock()
    {
        var directory = NewDirectory();
        try
        {
            var first = new FileTransactionStore(directory);
            var second = new FileTransactionStore(directory);
            var records = new List<TransactionRecord>();
            var writes = new List<Task>();

            for (var index = 0; index < 24; index++)
            {
                var record = Record("run:0:0:1:" + index + ":" + Guid.NewGuid().ToString("N"));
                records.Add(record);
                writes.Add((index % 2 == 0 ? first : second).SaveAsync(record, CancellationToken.None));
            }

            await Task.WhenAll(writes);

            var open = await first.LoadOpenAsync("run", CancellationToken.None);
            Assert.HasCount(records.Count, open, "every concurrent save produced a complete record");
            Assert.IsEmpty(Directory.GetFiles(directory, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            Delete(directory);
        }
    }
}
