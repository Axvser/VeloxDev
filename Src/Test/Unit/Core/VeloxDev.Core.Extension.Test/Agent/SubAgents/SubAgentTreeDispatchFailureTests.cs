using System;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.SubAgents;

namespace VeloxDev.Core.Extension.Test.Agent.SubAgents;

/// <summary>
/// The sub-agent tree coalesces a burst of scope changes into one posted rebuild. When that post throws,
/// the flag that coalesces them must be reset or every later change is dropped.
/// </summary>
[TestClass]
public class SubAgentTreeDispatchFailureTests
{
    /// <summary>
    /// The first posted rebuild throws; a second change must still reach the tree.
    /// </summary>
    [TestMethod]
    public async Task AFailedTreeRebuildPost_DoesNotLatchTheQueuedFlag()
    {
        await using var fx = new SubAgentFixture();
        var ui = new ThrowingOnceContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        SubAgentTreeViewModel tree;
        try
        {
            tree = new SubAgentTreeViewModel(fx.SubAgents);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (tree)
        {
            var rebuilds = 0;
            tree.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(tree.TotalCount))
                    Interlocked.Increment(ref rebuilds);
            };

            await Task.Run(() => fx.SubAgents.WithSpawnBudget(5));
            Assert.AreEqual(0, Volatile.Read(ref rebuilds), "the rebuild never ran, so nothing was rebuilt");

            await Task.Run(() => fx.SubAgents.WithSpawnBudget(7));
            Assert.AreEqual(1, Volatile.Read(ref rebuilds), "a later change must still rebuild");
        }
    }

    // 第一次投递抛出，之后直接执行回调。
    private sealed class ThrowingOnceContext : SynchronizationContext
    {
        private int _posted;

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (Interlocked.Exchange(ref _posted, 1) == 0)
                throw new InvalidOperationException("the dispatcher is shutting down");
            d(state);
        }
    }
}
