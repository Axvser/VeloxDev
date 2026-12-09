using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Thread-safe weak registry of <see cref="ICompileEntryPoint"/> instances with a per-tree valid table.
/// </summary>
/// <remarks>
/// <para>
/// Components register during <see cref="IWorkflowComponent.InitializeWorkflow"/>; registration only records the
/// instance and subscribes to <see cref="INodeComponent.Parent"/>. The registry does not evaluate
/// <see cref="ICompileEntryPoint.IsEntryPoint"/> there.
/// </para>
/// <para>
/// <see cref="SnapshotAsync"/> evaluates only the entries still pending for that tree and returns the cached valid
/// table; later compiles call no <c>IsEntryPoint</c> unless something invalidated an entry. A parent change moves the
/// entry to the new tree's pending set. Call <see cref="NotifyChangedAsync"/> when the result may have changed for
/// another reason: it invalidates that one entry, evaluates it once, and moves it in or out of the valid table.
/// </para>
/// <para>
/// Membership lookup is O(1) and registration is idempotent. Buckets and the global list hold weak references;
/// snapshots prune collected entries.
/// </para>
/// </remarks>
public static class CompileEntryPointRegistry
{
    private static readonly object gate = new();
    private static readonly List<WeakReference<ICompileEntryPoint>> entries = [];
    private static readonly ConditionalWeakTable<ICompileEntryPoint, EntryState> states = new();
    private static readonly ConditionalWeakTable<ITreeComponent, TreeBucket> trees = new();
    private static readonly ConditionalWeakTable<ICompileEntryPoint, object> membership = new();
    private static readonly object marker = new();

    /// <summary>Registers <paramref name="entry"/>; repeated calls for the same instance are no-ops.</summary>
    /// <param name="entry">The component to register.</param>
    public static void Register(ICompileEntryPoint entry)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));

        lock (gate)
        {
            if (membership.TryGetValue(entry, out _)) return;
            membership.Add(entry, marker);
            entries.Add(new WeakReference<ICompileEntryPoint>(entry));

            var state = new EntryState();
            states.Add(entry, state);
            if (entry is INodeComponent node)
            {
                node.PropertyChanged += OnEntryPropertyChanged;
                MoveToTree(entry, state, node.Parent);
            }
        }
    }

    /// <summary>Whether <paramref name="entry"/> is registered.</summary>
    /// <param name="entry">The component to look up.</param>
    /// <returns><see langword="true"/> when the instance registered itself.</returns>
    public static bool Contains(ICompileEntryPoint entry)
        => entry is not null && membership.TryGetValue(entry, out _);

    /// <summary>Returns the tree's cached valid entries, evaluating only entries pending for it.</summary>
    /// <param name="tree">The tree whose valid table is read.</param>
    /// <param name="ct">Cancels pending entry-point evaluation.</param>
    /// <returns>The entries whose last evaluation returned <see langword="true"/>.</returns>
    public static async Task<IReadOnlyList<ICompileEntryPoint>> SnapshotAsync(
        ITreeComponent tree,
        CancellationToken ct = default)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (!trees.TryGetValue(tree, out var bucket)) return Array.Empty<ICompileEntryPoint>();

        List<ICompileEntryPoint> pending;
        lock (gate) pending = Materialize(bucket.Pending);

        foreach (var entry in pending)
            await RefreshAsync(entry, ct).ConfigureAwait(false);

        lock (gate) return Materialize(bucket.Valid);
    }

    /// <summary>Invalidates one entry, evaluates it once and moves it in or out of its tree's valid table.</summary>
    /// <param name="entry">The component whose entry status may have changed.</param>
    /// <param name="ct">Cancels the evaluation.</param>
    /// <remarks>
    /// Call this when <see cref="ICompileEntryPoint.IsEntryPoint"/> can return a different value without a parent
    /// change. Entries not registered with <see cref="Register"/> are ignored.
    /// </remarks>
    public static async Task NotifyChangedAsync(ICompileEntryPoint entry, CancellationToken ct = default)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));
        if (!states.TryGetValue(entry, out var state)) return;

        lock (gate) Invalidate(entry, state);
        await RefreshAsync(entry, ct).ConfigureAwait(false);
    }

    /// <summary>The live registered entries in registration order, regardless of their cached validity.</summary>
    /// <returns>A snapshot that stays valid after later registrations.</returns>
    public static IReadOnlyList<ICompileEntryPoint> Snapshot()
    {
        List<ICompileEntryPoint> live;
        lock (gate)
        {
            live = new List<ICompileEntryPoint>(entries.Count);
            for (var index = entries.Count - 1; index >= 0; index--)
            {
                if (entries[index].TryGetTarget(out var target)) live.Add(target);
                else entries.RemoveAt(index);
            }
        }

        live.Reverse();
        return live;
    }

    private static void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(INodeComponent.Parent)) return;
        if (sender is not ICompileEntryPoint entry || sender is not INodeComponent node) return;
        if (!states.TryGetValue(entry, out var state)) return;

        lock (gate) MoveToTree(entry, state, node.Parent);
    }

    private static async Task RefreshAsync(ICompileEntryPoint entry, CancellationToken ct)
    {
        if (!states.TryGetValue(entry, out var state)) return;

        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            long version;
            lock (gate)
            {
                if (state.Valid is not null) return;
                version = state.Version;
            }

            var isEntry = await entry.IsEntryPoint().ConfigureAwait(false);

            lock (gate)
            {
                if (state.Version != version) return;
                state.Valid = isEntry;
                Complete(entry, state, isEntry);
            }
        }
        finally
        {
            state.Gate.Release();
        }
    }

    // 调用方持有 gate。状态已成功算完，把条目从 pending 移到有效表或移出。
    private static void Complete(ICompileEntryPoint entry, EntryState state, bool isEntry)
    {
        if (state.Tree is not { } weak || !weak.TryGetTarget(out var tree) || !trees.TryGetValue(tree, out var bucket))
            return;

        Remove(bucket.Pending, entry);
        if (isEntry) Add(bucket.Valid, entry);
        else Remove(bucket.Valid, entry);
    }

    // 调用方持有 gate。版本递增让在途求值作废，并重新排队。
    private static void Invalidate(ICompileEntryPoint entry, EntryState state)
    {
        state.Version++;
        state.Valid = null;

        if (state.Tree is not { } weak || !weak.TryGetTarget(out var tree) || !trees.TryGetValue(tree, out var bucket))
            return;

        Remove(bucket.Valid, entry);
        Add(bucket.Pending, entry);
    }

    // 调用方持有 gate。Parent 变化时把条目从旧树的表里摘掉，再排进新树。
    private static void MoveToTree(ICompileEntryPoint entry, EntryState state, ITreeComponent? tree)
    {
        if (state.Tree is { } current && current.TryGetTarget(out var currentTree) && ReferenceEquals(currentTree, tree))
        {
            Invalidate(entry, state);
            return;
        }

        if (state.Tree is { } previous && previous.TryGetTarget(out var oldTree) && trees.TryGetValue(oldTree, out var oldBucket))
        {
            Remove(oldBucket.Pending, entry);
            Remove(oldBucket.Valid, entry);
        }

        state.Tree = tree is null ? null : new WeakReference<ITreeComponent>(tree);
        state.Version++;
        state.Valid = null;

        if (tree is null) return;

        if (!trees.TryGetValue(tree, out var bucket))
        {
            bucket = new TreeBucket();
            trees.Add(tree, bucket);
        }

        Add(bucket.Pending, entry);
    }

    // 调用方持有 gate。同一实例在表里最多一份。
    private static void Add(List<WeakReference<ICompileEntryPoint>> list, ICompileEntryPoint entry)
    {
        for (var index = list.Count - 1; index >= 0; index--)
        {
            if (!list[index].TryGetTarget(out var target))
            {
                list.RemoveAt(index);
                continue;
            }

            if (ReferenceEquals(target, entry)) return;
        }

        list.Add(new WeakReference<ICompileEntryPoint>(entry));
    }

    // 调用方持有 gate。顺手清掉已回收的弱引用。
    private static void Remove(List<WeakReference<ICompileEntryPoint>> list, ICompileEntryPoint entry)
    {
        for (var index = list.Count - 1; index >= 0; index--)
        {
            if (!list[index].TryGetTarget(out var target) || ReferenceEquals(target, entry))
                list.RemoveAt(index);
        }
    }

    // 调用方持有 gate。
    private static List<ICompileEntryPoint> Materialize(List<WeakReference<ICompileEntryPoint>> list)
    {
        var live = new List<ICompileEntryPoint>(list.Count);
        for (var index = list.Count - 1; index >= 0; index--)
        {
            if (list[index].TryGetTarget(out var target)) live.Add(target);
            else list.RemoveAt(index);
        }

        live.Reverse();
        return live;
    }

    private sealed class EntryState
    {
        public WeakReference<ITreeComponent>? Tree;
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long Version;
        public bool? Valid;
    }

    private sealed class TreeBucket
    {
        public List<WeakReference<ICompileEntryPoint>> Pending { get; } = [];
        public List<WeakReference<ICompileEntryPoint>> Valid { get; } = [];
    }
}
