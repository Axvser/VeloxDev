using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Thread-safe weak registry of <see cref="ICompileEntryPoint"/> instances, indexed by parent tree.
/// </summary>
/// <remarks>
/// <para>
/// Components register during <see cref="IWorkflowComponent.InitializeWorkflow"/>; the generated lifecycle emits the
/// call when the interface is present on the class or its base chain. Membership lookup is O(1) and registration is
/// idempotent.
/// </para>
/// <para>
/// A registered node is indexed under its current <see cref="INodeComponent.Parent"/>. The registry subscribes to the
/// node's <see cref="INotifyPropertyChanged.PropertyChanged"/> and moves it when <c>Parent</c> changes, so
/// <see cref="Snapshot(ITreeComponent)"/> reads the bucket directly instead of scanning every entry and comparing
/// parents. Buckets and the global list hold weak references; <see cref="Snapshot()"/> prunes collected entries.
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
                Index(entry, state, node.Parent);
            }
        }
    }

    /// <summary>Whether <paramref name="entry"/> is registered.</summary>
    /// <param name="entry">The component to look up.</param>
    /// <returns><see langword="true"/> when the instance registered itself.</returns>
    public static bool Contains(ICompileEntryPoint entry)
        => entry is not null && membership.TryGetValue(entry, out _);

    /// <summary>The live entries currently parented by <paramref name="tree"/>, in mount order.</summary>
    /// <param name="tree">The tree whose bucket is read.</param>
    /// <returns>The entries; empty when nothing is mounted on the tree.</returns>
    public static IReadOnlyList<ICompileEntryPoint> Snapshot(ITreeComponent tree)
    {
        if (tree is null) throw new ArgumentNullException(nameof(tree));
        if (!trees.TryGetValue(tree, out var bucket)) return Array.Empty<ICompileEntryPoint>();

        var live = new List<ICompileEntryPoint>(bucket.Entries.Count);
        lock (gate)
        {
            for (var index = bucket.Entries.Count - 1; index >= 0; index--)
            {
                if (bucket.Entries[index].TryGetTarget(out var target)) live.Add(target);
                else bucket.Entries.RemoveAt(index);
            }
        }

        live.Reverse();
        return live;
    }

    /// <summary>The live registered entries in registration order.</summary>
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

        lock (gate) Index(entry, state, node.Parent);
    }

    // 调用方持有 gate。Parent 变到同一棵树时不重复搬运。
    private static void Index(ICompileEntryPoint entry, EntryState state, ITreeComponent? tree)
    {
        var previous = state.Tree;
        if (previous is not null && previous.TryGetTarget(out var oldTree) && ReferenceEquals(oldTree, tree))
            return;

        if (previous is not null)
        {
            if (previous.TryGetTarget(out oldTree) && trees.TryGetValue(oldTree, out var oldBucket))
                Remove(oldBucket, entry);
            state.Tree = null;
        }

        if (tree is null) return;

        if (!trees.TryGetValue(tree, out var bucket))
        {
            bucket = new TreeBucket();
            trees.Add(tree, bucket);
        }

        bucket.Entries.Add(new WeakReference<ICompileEntryPoint>(entry));
        state.Tree = new WeakReference<ITreeComponent>(tree);
    }

    private static void Remove(TreeBucket bucket, ICompileEntryPoint entry)
    {
        for (var index = bucket.Entries.Count - 1; index >= 0; index--)
        {
            if (!bucket.Entries[index].TryGetTarget(out var target) || ReferenceEquals(target, entry))
                bucket.Entries.RemoveAt(index);
        }
    }

    private sealed class EntryState
    {
        public WeakReference<ITreeComponent>? Tree;
    }

    private sealed class TreeBucket
    {
        public List<WeakReference<ICompileEntryPoint>> Entries { get; } = [];
    }
}
