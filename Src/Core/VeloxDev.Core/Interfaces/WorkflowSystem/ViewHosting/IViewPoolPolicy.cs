namespace VeloxDev.WorkflowSystem;

/// <summary>
/// The policy that bounds the pool: how many views one materialization batch may create, and how many
/// recycled views one type may keep.
/// </summary>
/// <remarks>
/// A non-positive <see cref="MaxRecycledViewsPerType"/> means unlimited. The policy is platform
/// configuration, not a platform primitive; the pool applies it without asking the adapter.
/// </remarks>
public interface IViewPoolPolicy
{
    /// <summary>Gets the maximum number of views one scheduled batch may materialize; values below one are treated as one.</summary>
    int BatchSize { get; }

    /// <summary>Gets the wall-clock budget for one batch in milliseconds; zero or negative means no time limit.</summary>
    /// <remarks>
    /// The pool stops a batch when either <see cref="BatchSize"/> is reached or this budget expires, then
    /// schedules the remaining work on the next dispatcher turn. A budget keeps one large viewport from
    /// monopolizing the UI thread while still cutting dispatcher round-trips.
    /// </remarks>
    double FrameBudgetMilliseconds { get; }

    /// <summary>Gets the maximum number of recycled views kept per runtime type; zero or negative means unlimited.</summary>
    int MaxRecycledViewsPerType { get; }

    /// <summary>Gets the maximum number of items that may hold an active view at once; zero or negative means unlimited.</summary>
    /// <remarks>
    /// <para>
    /// The default is unlimited, so every visible item is materialized and scrolling only recycles views. A positive
    /// value is an opt-in cap: once that many items are active, the remaining visible items wait in the pending queue
    /// and occupy a slot only after an active item leaves the visible set.
    /// </para>
    /// <para>
    /// The pool does not truncate the visible-item collection itself. Link rendering, hit testing and selection read
    /// that collection, so they keep working against the whole visible set; only view materialization is bounded.
    /// </para>
    /// </remarks>
    int MaxActiveViews { get; }
}
