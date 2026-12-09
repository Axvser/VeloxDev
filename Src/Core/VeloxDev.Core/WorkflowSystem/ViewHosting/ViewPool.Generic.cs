using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace VeloxDev.WorkflowSystem;


/// <summary>The default view pool: <see cref="ViewPoolCore{THost,TView,TItem,TPriorityCore}"/> with no further specialization.</summary>
/// <typeparam name="THost">The platform element that owns the views.</typeparam>
/// <typeparam name="TView">The platform element used as one item's view.</typeparam>
/// <typeparam name="TItem">The item type the pool tracks.</typeparam>
/// <typeparam name="TPriorityCore">The platform's dispatcher-priority type, or <c>NonPriority</c>.</typeparam>
public sealed class ViewPool<THost, TView, TItem, TPriorityCore>
    : ViewPoolCore<THost, TView, TItem, TPriorityCore>
    where THost : class
    where TView : class
    where TItem : class
{
    /// <summary>Creates a pool and starts tracking <paramref name="source"/>.</summary>
    /// <param name="hostElement">The host element the host materializes views into.</param>
    /// <param name="host">The composed platform layers.</param>
    /// <param name="source">The visible-item collection, usually <see cref="ITreeHelper.VisibleItems"/>.</param>
    public ViewPool(
        THost hostElement,
        IViewHost<THost, TView, TItem, TPriorityCore> host,
        INotifyCollectionChanged source)
        : base(hostElement, host, source)
    {
    }
}
