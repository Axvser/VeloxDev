using System.Collections.Concurrent;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Industrial.Tests.Support;

namespace VeloxDev.Industrial.Tests.Persistence;

/// <summary>
/// The effect ledger a node uses with <see cref="IIdempotentTaskContext.CurrentIdempotencyKey"/>: in-memory
/// deduplication, one winner per key under concurrency, and one durable file across instances.
/// </summary>
[TestClass]
public sealed class IdempotencyLedgerTests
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

    /// <summary>A completed key cannot be claimed again; abandoning a claim lets a later attempt retry it.</summary>
    [TestMethod]
    public void ATryBegin_HasOneWinner_AndAbandonMakesItAvailableAgain()
    {
        var ledger = new IdempotencyLedger();
        const string key = "run:order";

        Assert.IsTrue(ledger.TryBegin(key));
        Assert.IsFalse(ledger.TryBegin(key), "a claimed key is not available twice");
        Assert.IsFalse(ledger.IsCompleted(key));

        ledger.Abandon(key);
        Assert.IsTrue(ledger.TryBegin(key), "an abandoned effect may be retried");

        ledger.MarkCompleted(key);
        Assert.IsTrue(ledger.IsCompleted(key));
        Assert.IsFalse(ledger.TryBegin(key), "a completed key stays closed");
    }

    /// <summary>Many threads claiming the same key produce exactly one winner.</summary>
    [TestMethod]
    public void ConcurrentTryBegin_OnOneKey_HasOneWinner()
    {
        var ledger = new IdempotencyLedger();
        var winners = 0;

        Parallel.For(0, 128, _ =>
        {
            if (ledger.TryBegin("same")) Interlocked.Increment(ref winners);
        });

        Assert.AreEqual(1, winners);
    }

    /// <summary>Distinct keys are all recorded, concurrently.</summary>
    [TestMethod]
    public void ConcurrentMarkCompleted_OnDistinctKeys_KeepsEveryKey()
    {
        var ledger = new IdempotencyLedger();
        Parallel.For(0, 512, index => ledger.MarkCompleted($"key-{index}"));

        Assert.HasCount(512, ledger.Completed);
        Assert.IsTrue(ledger.IsCompleted("key-511"));
    }

    /// <summary>A second ledger over the same file sees the completed keys, and saves atomically.</summary>
    [TestMethod]
    public void FileLedger_RoundTripsAcrossInstances()
    {
        var directory = NewDirectory();
        var path = Path.Combine(directory, "ledger.json");
        var first = new IdempotencyLedger(path);
        first.MarkCompleted("a");
        first.MarkCompleted("b");

        var second = new IdempotencyLedger(path);

        Assert.IsTrue(second.IsCompleted("a"));
        Assert.IsTrue(second.IsCompleted("b"));
        Assert.HasCount(2, second.Completed);
        Assert.IsFalse(Directory.GetFiles(directory).Any(file => file.EndsWith(".tmp", StringComparison.Ordinal)));
    }

    /// <summary>An empty or missing file is an empty ledger; unrelated content is corruption.</summary>
    [TestMethod]
    public void FileLedger_EmptyIsEmpty_AndMalformedIsReported()
    {
        var directory = NewDirectory();
        var empty = Path.Combine(directory, "empty.json");
        File.WriteAllText(empty, string.Empty);
        Assert.IsEmpty(new IdempotencyLedger(empty).Completed);

        var malformed = Path.Combine(directory, "malformed.json");
        File.WriteAllText(malformed, "not a ledger");
        Assert.ThrowsExactly<InvalidDataException>(() => new IdempotencyLedger(malformed));
    }

    private string NewDirectory()
    {
        var directory = Scratch.Create();
        _directories.Add(directory);
        return directory;
    }
}
