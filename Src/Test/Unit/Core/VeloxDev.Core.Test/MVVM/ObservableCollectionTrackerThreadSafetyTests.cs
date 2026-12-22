using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using VeloxDev.MVVM;

namespace VeloxDev.Core.Test.MVVM;

/// <summary>Concurrency and retention guards for <see cref="ObservableCollectionTracker"/>.</summary>
[TestClass]
public class ObservableCollectionTrackerThreadSafetyTests
{
    [TestMethod]
    public async Task UnsubscribeRacingASubscribeThatAlreadyAttached_DoesNotStrandAnOrphanRecord()
    {
        var collection = new AttachThenBlockCollection();
        var target = new ProbeTarget();
        NotifyCollectionChangedEventHandler handler = target.OnChanged;

        var subscribing = Task.Run(() => ObservableCollectionTracker.EnsureSubscribed(collection, handler));
        Assert.IsTrue(collection.AddEntered.Wait(TimeSpan.FromSeconds(5)), "subscribe never reached the event add");

        var unsubscribing = Task.Run(() => ObservableCollectionTracker.Unsubscribe(collection, handler));
        await unsubscribing.WaitAsync(TimeSpan.FromSeconds(5));

        collection.ReleaseAdd.Set();
        await subscribing.WaitAsync(TimeSpan.FromSeconds(5));

        ObservableCollectionTracker.EnsureSubscribed(collection, handler);
        collection.Raise();
        collection.Raise();

        Assert.AreEqual(1, collection.HandlerCount, "the handler must be attached exactly once after the race");
        Assert.AreEqual(2, target.Calls, "a subsequent EnsureSubscribed must reattach the handler");
    }

    [TestMethod]
    public void Unsubscribe_DoesNotKeepTheTargetAliveThroughTrackerState()
    {
        var collection = new System.Collections.ObjectModel.ObservableCollection<int>();
        var weak = SubscribeAndDrop(collection);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.IsFalse(weak.IsAlive, "no committed handler may remain reachable after Unsubscribe");
        _ = collection;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeAndDrop(System.Collections.ObjectModel.ObservableCollection<int> collection)
    {
        var target = new ProbeTarget();
        NotifyCollectionChangedEventHandler handler = target.OnChanged;
        ObservableCollectionTracker.EnsureSubscribed(collection, handler);
        ObservableCollectionTracker.Unsubscribe(collection, handler);
        return new WeakReference(target);
    }

    private sealed class ProbeTarget
    {
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        internal void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => Interlocked.Increment(ref _calls);
    }

    private sealed class AttachThenBlockCollection : INotifyCollectionChanged
    {
        private readonly object _gate = new();
        private NotifyCollectionChangedEventHandler? _handlers;
        private int _blockAdd = 1;

        public ManualResetEventSlim AddEntered { get; } = new(false);
        public ManualResetEventSlim ReleaseAdd { get; } = new(false);

        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add
            {
                lock (_gate) _handlers += value;
                if (Interlocked.Exchange(ref _blockAdd, 0) == 1)
                {
                    AddEntered.Set();
                    ReleaseAdd.Wait(TimeSpan.FromSeconds(5));
                }
            }
            remove
            {
                lock (_gate) _handlers -= value;
            }
        }

        public int HandlerCount
        {
            get
            {
                lock (_gate) return _handlers?.GetInvocationList().Length ?? 0;
            }
        }

        public void Raise()
        {
            NotifyCollectionChangedEventHandler? handlers;
            lock (_gate) handlers = _handlers;
            handlers?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
