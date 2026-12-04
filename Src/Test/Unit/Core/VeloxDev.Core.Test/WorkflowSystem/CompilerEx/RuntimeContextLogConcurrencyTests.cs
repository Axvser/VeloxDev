using System.Collections;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.Core.WorkflowSystem.CompilerEx;

namespace VeloxDev.Core.Test.WorkflowSystem.CompilerEx;

/// <summary>
/// The run keeps writing log lines while something else reads them — a host's UI, and the Agent's
/// <c>GetCompiledRunStatus</c>, which polls a run that is still going.
/// <para>
/// That read is what broke: <c>Logs</c> is an <see cref="System.Collections.ObjectModel.ObservableCollection{T}"/>,
/// and enumerating it across a write throws — <c>Enumerable.ToList</c> sizes its array from <c>Count</c> and then
/// <c>CopyTo</c>s, so a line appended (or, with <see cref="RuntimeContext.MaxRetainedLogs"/>, removed) in between
/// leaves the destination array too small:
/// <c>ArgumentOutOfRangeException: Source array was not long enough … (Parameter 'sourceArray')</c>.
/// Wrapped as a failed tool call, that made a <em>finished</em> run look like one that never ends.
/// </para>
/// <para>
/// The trim is turned on here on purpose: dropping the oldest line is what shrinks the collection under a reader,
/// and an append-only list hides half the race.
/// </para>
/// </summary>
[TestClass]
public class RuntimeContextLogConcurrencyTests
{
    [TestMethod]
    public async Task SnapshottingWhileTheRunLogs_NeverThrows()
    {
        var context = new RuntimeContext { MaxRetainedLogs = 16 };
        using var stop = new CancellationTokenSource();

        var writer = Task.Run(() =>
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                context.Log("line " + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        });

        var reads = 0;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            // 快照必须能在写入进行中被反复取到，且永远不抛。
            _ = context.SnapshotLogs().Length;
            reads++;
        }

        stop.Cancel();
        await writer;

        Assert.IsTrue(reads > 0, "the reader has to have actually run");
        Assert.IsTrue(context.SnapshotLogs().Length <= 16, "the cap still holds under contention");
    }

    /// <summary>
    /// The other side of the same coin: enumerating the live <see cref="RuntimeContext.Logs"/> collection while
    /// the run appends is unsafe. The blocking enumerator pins the exact mutation point, so the failure is
    /// deterministic rather than a stress race.
    /// </summary>
    [TestMethod]
    public void EnumeratingTheLiveCollectionAcrossAMutation_Throws()
    {
        var context = new RuntimeContext();
        var collection = new BlockingLogCollection();
        context.Logs = collection;
        context.Log("one");
        context.Log("two");

        Exception? observed = null;
        var reader = new Thread(() =>
        {
            try
            {
                // 不用 ToList()：它会走 ICollection<T> 的 Count/CopyTo 快路径，绕过这里的枚举器。
                foreach (var _ in (IEnumerable<string>)collection)
                {
                }
            }
            catch (Exception ex) { observed = ex; }
        })
        {
            // 测试失败时也必须让测试宿主退出：前台线程会一直等在 Continue 上，整个 dotnet test 随之挂住。
            IsBackground = true,
        };

        reader.Start();
        var entered = collection.FirstMoveNext.Wait(TimeSpan.FromSeconds(10));
        bool joined;
        try
        {
            if (entered) context.Log("three");
        }
        finally
        {
            // 无论断言是否走到，都放行枚举器；否则这条线程会留在进程里。
            collection.Continue.Set();
            joined = reader.Join(TimeSpan.FromSeconds(10));
        }

        Assert.IsTrue(entered, "the reader never started enumerating");
        Assert.IsTrue(joined, "the reader never left the blocking enumerator");
        Assert.IsInstanceOfType<InvalidOperationException>(observed,
            "enumerating the live Logs collection across an append must throw; SnapshotLogs is the safe path");
    }

    // 枚举到第一项后停下，让测试在枚举中途追加一行；内层仍是 Collection<T> 的版本检查枚举器。
    private sealed class BlockingLogCollection : ObservableCollection<string>, IEnumerable<string>
    {
        public readonly ManualResetEventSlim FirstMoveNext = new();
        public readonly ManualResetEventSlim Continue = new();

        IEnumerator<string> IEnumerable<string>.GetEnumerator() => Enumerate(base.GetEnumerator());

        IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<string>)this).GetEnumerator();

        private IEnumerator<string> Enumerate(IEnumerator<string> inner)
        {
            using (inner)
            {
                if (inner.MoveNext()) yield return inner.Current;
                FirstMoveNext.Set();
                Continue.Wait();
                while (inner.MoveNext()) yield return inner.Current;
            }
        }
    }
}
