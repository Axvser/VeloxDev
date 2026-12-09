using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The per-tree hit index, created on first use and kept as long as the tree lives — the same shape
/// <see cref="WorkflowInput"/> uses for its route.
/// </summary>
internal static class LinkHitIndexCache
{
    private static readonly ConditionalWeakTable<ITreeComponent, LinkHitIndex> Instances = new();

    internal static LinkHitIndex For(ITreeComponent tree)
        => Instances.GetValue(tree, static _ => new LinkHitIndex());
}
