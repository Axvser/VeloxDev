using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// A run's session is shared by every branch of a fan-out, and a checkpoint save reads its registries after every
/// node. These tests pin that the registries stay coherent when a branch writes while something else reads.
/// </summary>
/// <remarks>
/// The channel's log test covers <see cref="RuntimeContext.SnapshotLogs"/>; this file covers the output registry,
/// the completed list and the log sequence. The premise that a fan-out is single-threaded interleaving is not
/// enforced by the engine: a host without a <see cref="SynchronizationContext"/>, or any <c>ConfigureAwait(false)</c>
/// in a node, resumes branches on the thread pool.
/// </remarks>
[TestClass]
public class ConcurrentRuntimeStateTests
{
    /// <summary>
    /// <see cref="RuntimeContext.Snapshot"/> enumerates the output registry. First-time registrations from another
    /// thread change the dictionary's version, so an unserialised enumeration throws.
    /// </summary>
    [TestMethod]
    public async Task SnapshottingWhileDistinctOutputsAreRegistered_NeverThrows()
    {
        var context = new RuntimeContext();
        var anchor = new PlainNode();
        context.CheckpointNodes = [(anchor, "anchor")];

        using var start = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));

        var writer = Task.Run(() =>
        {
            start.Wait();
            // 每个节点都是新键：只有首次插入才改变字典的结构版本，覆写同一个键不会。
            for (var i = 0; i < 5_000 && !stop.IsCancellationRequested; i++)
            {
                context.RegisterOutput(new PlainNode(), i);
            }
        });

        var reader = Task.Run(() =>
        {
            start.Wait();
            var reads = 0;
            while (!stop.IsCancellationRequested)
            {
                _ = context.Snapshot();
                reads++;
            }

            return reads;
        });

        start.Set();
        try
        {
            await Task.WhenAll(writer, reader);
        }
        finally
        {
            stop.Cancel();
        }

        Assert.IsTrue(reader.Result > 0, "the reader never ran");
    }

    /// <summary>
    /// The sequence prefix and the append are one operation: two threads logging concurrently must not produce lines
    /// whose prefixes disagree with the order they were appended in.
    /// </summary>
    [TestMethod]
    public async Task LogSequencePrefixes_StayMonotonicUnderTwoWriters()
    {
        var context = new RuntimeContext();
        using var barrier = new Barrier(2);

        void Write(string tag)
        {
            barrier.SignalAndWait();
            for (var i = 0; i < 50_000; i++)
            {
                context.Log(tag);
            }
        }

        await Task.WhenAll(Task.Run(() => Write("a")), Task.Run(() => Write("b")));

        var lines = context.SnapshotLogs();
        Assert.AreEqual(100_000, lines.Length);

        var previous = 0;
        foreach (var line in lines)
        {
            var dot = line.IndexOf('.');
            Assert.IsTrue(dot > 0, $"unexpected log line: {line}");
            var sequence = int.Parse(line.AsSpan(0, dot), CultureInfo.InvariantCulture);
            Assert.IsTrue(sequence > previous, $"log lines are out of sequence order at '{line}'");
            previous = sequence;
        }
    }
}
