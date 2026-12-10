using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace VeloxDev.WorkflowSystem;

/// <summary>Thread-safe weak registry of compile-entry candidates with a per-tree open table.</summary>
/// <remarks>
/// <para>
/// Components register during <see cref="IWorkflowComponent.InitializeWorkflow"/>; registration only records the
/// instance and subscribes to <see cref="INodeComponent.Parent"/>. The initial state is closed.
/// </para>
/// <para>
/// <see cref="CompileEntryPointExtensions.OpenEntryPoint"/> adds the entry to its tree's open table and
/// <see cref="CompileEntryPointExtensions.CloseEntryPoint"/> removes it. A parent change moves the entry to the new
/// tree's table while preserving its open state; it never re-evaluates anything.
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

    /// <summary>Whether <paramref name="entry"/> is currently open.</summary>
    /// <param name="entry">The component to inspect.</param>
    /// <returns><see langword="true"/> when the entry participates in compilation.</returns>
    public static bool IsOpen(ICompileEntryPoint entry)
    {
        if (entry is null) return false;
        return states.TryGetValue(entry, out var state) && state.Open;
    }

    /// <summary>Returns the tree's open entries.</summary>
    /// <param name="tree">The tree whose open table is read.</param>
    /// <returns>The entries whose state is open, in registration order.</returns>
    public static IReadOnlyList<ICompileEntryPoint> Snapshot(ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (!trees.TryGetValue(tree, out var bucket)) return Array.Empty<ICompileEntryPoint>();

        lock (gate) return Materialize(bucket.Open);
    }

    /// <summary>Returns the tree's open entries.</summary>
    /// <param name="tree">The tree whose open table is read.</param>
    /// <param name="ct">Unused; kept for call-site compatibility.</param>
    /// <returns>The entries whose state is open, in registration order.</returns>
    public static Task<IReadOnlyList<ICompileEntryPoint>> SnapshotAsync(
        ITreeComponent tree,
        CancellationToken ct = default)
        => Task.FromResult(Snapshot(tree));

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

    // 扩展方法唯一的写口：先保证已登记，再改状态并同步当前树的 open 表。
    internal static void SetOpen(ICompileEntryPoint entry, bool open)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));
        Register(entry);

        lock (gate)
        {
            if (!states.TryGetValue(entry, out var state)) return;
            state.Open = open;

            if (state.Tree is not { } weak || !weak.TryGetTarget(out var tree))
                return;

            if (!trees.TryGetValue(tree, out var bucket))
            {
                if (!open) return;
                bucket = new TreeBucket();
                trees.Add(tree, bucket);
            }

            if (open) Add(bucket.Open, entry);
            else Remove(bucket.Open, entry);
        }
    }

    private static void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(INodeComponent.Parent)) return;
        if (sender is not ICompileEntryPoint entry || sender is not INodeComponent node) return;
        if (!states.TryGetValue(entry, out var state)) return;

        lock (gate) MoveToTree(entry, state, node.Parent);
    }

    // 调用方持有 gate。Parent 变化只迁移，不改 Open；换树后 open 仍是 open。
    private static void MoveToTree(ICompileEntryPoint entry, EntryState state, ITreeComponent? tree)
    {
        if (state.Tree is { } current && current.TryGetTarget(out var currentTree) && ReferenceEquals(currentTree, tree))
            return;

        if (state.Tree is { } previous && previous.TryGetTarget(out var oldTree) &&
            trees.TryGetValue(oldTree, out var oldBucket))
            Remove(oldBucket.Open, entry);

        state.Tree = tree is null ? null : new WeakReference<ITreeComponent>(tree);

        if (tree is null || !state.Open) return;

        if (!trees.TryGetValue(tree, out var bucket))
        {
            bucket = new TreeBucket();
            trees.Add(tree, bucket);
        }

        Add(bucket.Open, entry);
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
        public bool Open;
    }

    private sealed class TreeBucket
    {
        public List<WeakReference<ICompileEntryPoint>> Open { get; } = [];
    }
}
