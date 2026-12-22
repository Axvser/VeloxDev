using System.Collections.Specialized;
using System.Runtime.CompilerServices;

namespace VeloxDev.MVVM;

/// <summary>
/// Ensures that <see cref="INotifyCollectionChanged.CollectionChanged"/> events
/// on ObservableCollection properties are subscribed even when the backing field
/// is initialized directly (e.g., <c>= []</c>), bypassing the generated setter.
/// </summary>
/// <remarks>
/// Uses a <see cref="ConditionalWeakTable{TKey,TValue}"/> so an entry disappears with its collection.
/// The subscribed-handler lookup is lock-free; subscribes and unsubscribes are serialized per collection.
/// </remarks>
public static class ObservableCollectionTracker
{
    private static readonly ConditionalWeakTable<object, Entry> _table = new();

    /// <summary>
    /// Called from the generated property getter. If <paramref name="collection"/>
    /// has not yet been subscribed for <paramref name="handler"/>, subscribes it.
    /// </summary>
    public static void EnsureSubscribed(
        object? collection,
        NotifyCollectionChangedEventHandler handler)
    {
        if (collection is not INotifyCollectionChanged notify)
            return;

        if (!_table.TryGetValue(collection, out var entry))
        {
            entry = _table.GetOrCreateValue(collection);
        }

        if (entry.IsSubscribed(handler))
            return;

        entry.Subscribe(notify, handler);
    }

    /// <summary>
    /// Called from the generated property setter when a collection is replaced.
    /// Detaches <paramref name="handler"/> from <paramref name="collection"/>.
    /// </summary>
    /// <remarks>
    /// The subscription is removed; a later <see cref="EnsureSubscribed"/> with the same handler
    /// subscribes to that collection again.
    /// </remarks>
    public static void Unsubscribe(
        object? collection,
        NotifyCollectionChangedEventHandler handler)
    {
        if (collection is not INotifyCollectionChanged notify)
            return;

        if (!_table.TryGetValue(collection, out var entry))
        {
            notify.CollectionChanged -= handler;
            return;
        }

        entry.Unsubscribe(notify, handler);
    }

    // 每个集合一份的 handler 状态；引用类型才能做 ConditionalWeakTable 的 value。
    private sealed class Entry
    {
        private readonly object _gate = new();
        private readonly Dictionary<NotifyCollectionChangedEventHandler, HandlerState> _states = new(MethodTargetEqualityComparer.Instance);
        private NotifyCollectionChangedEventHandler[] _subscribed = [];

        public bool IsSubscribed(NotifyCollectionChangedEventHandler handler)
        {
            // 读的是只替换不修改的数组快照：getter 热路径不取锁。
            var snapshot = Volatile.Read(ref _subscribed);
            for (var i = 0; i < snapshot.Length; i++)
            {
                if (MethodTargetEqualityComparer.Instance.Equals(snapshot[i], handler))
                    return true;
            }

            return false;
        }

        public void Subscribe(INotifyCollectionChanged notify, NotifyCollectionChangedEventHandler handler)
        {
            HandlerState state;
            long startVersion;

            lock (_gate)
            {
                if (!_states.TryGetValue(handler, out state!))
                {
                    state = new HandlerState();
                    _states.Add(handler, state);
                }

                // 同一 (方法, 目标) 同时只允许一次在途的 +=；等它结束后再看结果。
                while (state.Adding)
                {
                    state.Waiters++;
                    Monitor.Wait(_gate);
                    state.Waiters--;
                }

                if (state.Committed)
                    return;

                state.Adding = true;
                startVersion = state.Version;
            }

            try
            {
                notify.CollectionChanged += handler;
            }
            catch
            {
                lock (_gate)
                {
                    state.Adding = false;
                    if (state.Waiters > 0)
                        Monitor.PulseAll(_gate);
                    RemoveIfIdleLocked(handler, state);
                }

                throw;
            }

            lock (_gate)
            {
                var stillTracked = _states.TryGetValue(handler, out var currentState);
                if (!stillTracked || !ReferenceEquals(currentState, state))
                {
                    // 极端情况下状态被替换：不再认这次订阅，撤销自己刚挂上的那一份。
                    notify.CollectionChanged -= handler;
                }
                else if (state.Version != startVersion)
                {
                    // 在 += 期间有 Unsubscribe 发生：无论它先于还是后于这次挂接生效，这里都撤销自己的一份。
                    // 撤销在锁内执行，避免与新的订阅交叉删掉别人的挂接。
                    notify.CollectionChanged -= handler;
                }
                else
                {
                    state.Committed = true;
                    PublishSubscribedLocked();
                }

                state.Adding = false;
                if (state.Waiters > 0)
                    Monitor.PulseAll(_gate);

                RemoveIfIdleLocked(handler, state);
            }
        }

        public void Unsubscribe(INotifyCollectionChanged notify, NotifyCollectionChangedEventHandler handler)
        {
            lock (_gate)
            {
                if (_states.TryGetValue(handler, out var state))
                {
                    state.Version++;
                    if (state.Committed)
                    {
                        state.Committed = false;
                        PublishSubscribedLocked();
                    }

                    // 删除在锁内执行：它和 += 的完成检查排在同一把锁上，记录与事件挂接不会互相越过。
                    notify.CollectionChanged -= handler;
                    RemoveIfIdleLocked(handler, state);
                }
                else
                {
                    notify.CollectionChanged -= handler;
                }
            }
        }

        private void RemoveIfIdleLocked(NotifyCollectionChangedEventHandler handler, HandlerState state)
        {
            if (!state.Committed && !state.Adding && state.Waiters == 0)
            {
                _states.Remove(handler);
            }
        }

        private void PublishSubscribedLocked()
        {
            var count = 0;
            foreach (var pair in _states)
            {
                if (pair.Value.Committed)
                    count++;
            }

            if (count == 0)
            {
                Volatile.Write(ref _subscribed, []);
                return;
            }

            var snapshot = new NotifyCollectionChangedEventHandler[count];
            var index = 0;
            foreach (var pair in _states)
            {
                if (pair.Value.Committed)
                    snapshot[index++] = pair.Key;
            }

            Volatile.Write(ref _subscribed, snapshot);
        }

        private sealed class HandlerState
        {
            public long Version;
            public bool Committed;
            public bool Adding;
            public int Waiters;
        }
    }

    // 按 (Method, Target) 身份比较委托：同一目标上的同一方法视为同一个 handler。
    private sealed class MethodTargetEqualityComparer : IEqualityComparer<NotifyCollectionChangedEventHandler>
    {
        public static readonly MethodTargetEqualityComparer Instance = new();

        public bool Equals(NotifyCollectionChangedEventHandler? x, NotifyCollectionChangedEventHandler? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            return x.Method == y.Method && ReferenceEquals(x.Target, y.Target);
        }

        public int GetHashCode(NotifyCollectionChangedEventHandler obj)
        {
            var hash = obj.Method.GetHashCode();
            if (obj.Target is not null)
                hash = (hash * 397) ^ RuntimeHelpers.GetHashCode(obj.Target);
            return hash;
        }
    }
}
