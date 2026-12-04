using System.Collections.ObjectModel;
using System.Collections.Specialized;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>
/// The tracker exists for exactly one reason: the generated property getters pass a method group, which creates
/// a FRESH delegate every time they are read. Dedupe therefore cannot be by delegate reference, and these tests
/// pin that down — along with the counter-intuitive consequence that <c>Unsubscribe</c> does not blacklist the
/// pair, so a later getter subscribes again.
/// </summary>
[TestClass]
public class ObservableCollectionTrackerTests
{
    [TestMethod]
    public void EnsureSubscribed_WithAFreshMethodGroupDelegate_SubscribesOnlyOnce()
    {
        var collection = new ObservableCollection<int>();
        var target = new TrackerProbe();

        for (var i = 0; i < 5; i++)
        {
            ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);
        }

        collection.Add(1);

        Assert.AreEqual(1, target.Calls,
            "a method group makes a new delegate each time, so reference equality would subscribe five times");
    }

    [TestMethod]
    public void EnsureSubscribed_ReportsEachChangeExactlyOnce()
    {
        var collection = new ObservableCollection<int>();
        var target = new TrackerProbe();

        ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);
        collection.Add(1);
        collection.Add(2);
        collection.Remove(1);

        Assert.AreEqual(3, target.Calls);
    }

    [TestMethod]
    public void Unsubscribe_DetachesTheHandler()
    {
        var collection = new ObservableCollection<int>();
        var target = new TrackerProbe();

        ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);
        ObservableCollectionTracker.Unsubscribe(collection, target.OnChanged);

        collection.Add(1);

        Assert.AreEqual(0, target.Calls);
    }

    [TestMethod]
    public void Unsubscribe_ThenEnsureSubscribed_SubscribesAgain()
    {
        var collection = new ObservableCollection<int>();
        var target = new TrackerProbe();

        ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);
        ObservableCollectionTracker.Unsubscribe(collection, target.OnChanged);
        ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);

        collection.Add(1);

        Assert.AreEqual(1, target.Calls,
            "Unsubscribe removes the subscription, not the record of it - a later getter re-subscribes");
    }

    [TestMethod]
    public void EnsureSubscribed_TreatsDistinctTargetsAsDistinctHandlers()
    {
        var collection = new ObservableCollection<int>();
        var first = new TrackerProbe();
        var second = new TrackerProbe();

        ObservableCollectionTracker.EnsureSubscribed(collection, first.OnChanged);
        ObservableCollectionTracker.EnsureSubscribed(collection, second.OnChanged);

        collection.Add(1);

        Assert.AreEqual(1, first.Calls, "same method, different targets are different handlers");
        Assert.AreEqual(1, second.Calls);
    }

    [TestMethod]
    public void EnsureSubscribed_OnSomethingThatCannotNotify_IsANoOp()
    {
        ObservableCollectionTracker.EnsureSubscribed(null, Noop);

        var notACollection = new object();
        ObservableCollectionTracker.EnsureSubscribed(notACollection, Noop);

        ObservableCollectionTracker.Unsubscribe(null, Noop);
        ObservableCollectionTracker.Unsubscribe(notACollection, Noop);
    }

    [TestMethod]
    public void Unsubscribe_OnACollectionNeverSubscribed_IsANoOp()
    {
        ObservableCollectionTracker.Unsubscribe(new ObservableCollection<int>(), Noop);
    }

    [TestMethod]
    public async Task ConcurrentEnsureSubscribed_SubscribesOnce()
    {
        var collection = new ObservableCollection<int>();
        var target = new TrackerProbe();

        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);
            }
        })));

        collection.Add(1);

        Assert.AreEqual(1, target.Calls,
            "concurrent getters must not each end up adding their own subscription");
    }

    [TestMethod]
    public async Task UnsubscribeThatRacesASlowSubscribe_DoesNotLeaveTheHandlerAttachedTwice()
    {
        var collection = new BlockingCollection();
        var target = new TrackerProbe();

        var subscribing = Task.Run(() => ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged));
        Assert.IsTrue(collection.AddEntered.Wait(TimeSpan.FromSeconds(5)), "the subscribe never reached the event add");

        // 这次摘订阅发生在 add 还卡着的时候：它必须与那次 add 排成同一条因果链，
        // 而不是「记录先被删掉、事件却仍然挂着」。摘订阅本身不会卡（它不碰那次未完成的 add）。
        var unsubscribing = Task.Run(() => ObservableCollectionTracker.Unsubscribe(collection, target.OnChanged));
        await unsubscribing.WaitAsync(TimeSpan.FromSeconds(5));

        collection.ReleaseAdd();
        await subscribing.WaitAsync(TimeSpan.FromSeconds(5));

        ObservableCollectionTracker.EnsureSubscribed(collection, target.OnChanged);

        Assert.AreEqual(1, collection.HandlerCount,
            "the handler must be attached exactly once — the earlier race left the record cleared but the event attached");
    }

    private static void Noop(object? sender, NotifyCollectionChangedEventArgs e)
    {
    }

    /// <summary>A collection whose first event add parks, so a subscribe can be held mid-attachment.</summary>
    private sealed class BlockingCollection : INotifyCollectionChanged
    {
        private readonly List<NotifyCollectionChangedEventHandler> _handlers = [];
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _addEntered = new(false);
        private readonly ManualResetEventSlim _releaseAdd = new(false);
        private int _blockAdd = 1;

        /// <summary>Set once the first add has entered; the test waits on it before racing the unsubscribe.</summary>
        public ManualResetEventSlim AddEntered => _addEntered;

        /// <summary>Lets the parked add finish.</summary>
        public void ReleaseAdd() => _releaseAdd.Set();

        /// <summary>How many handler instances are attached right now.</summary>
        public int HandlerCount
        {
            get { lock (_gate) return _handlers.Count; }
        }

        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                // 只拦第一次 add：被测的那次订阅，之后让所有 add 立即完成。
                if (Interlocked.Exchange(ref _blockAdd, 0) == 1)
                {
                    _addEntered.Set();
                    _releaseAdd.Wait(TimeSpan.FromSeconds(5));
                }

                lock (_gate) _handlers.Add(value!);
            }
            remove
            {
                lock (_gate) _handlers.Remove(value!);
            }
        }
    }

    private sealed class TrackerProbe
    {
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        internal void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => Interlocked.Increment(ref _calls);
    }
}
