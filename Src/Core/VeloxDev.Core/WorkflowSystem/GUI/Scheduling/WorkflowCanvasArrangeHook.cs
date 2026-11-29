namespace VeloxDev.WorkflowSystem;

/// <summary>
/// Fans one platform post-canvas-arrange signal out to every node view that shares a coordinate host.
/// </summary>
/// <remarks>
/// <para>
/// A coordinate host (the canvas a workflow's node views live on) arranges its children after each node's own
/// subtree layout. WinUI raises <c>LayoutUpdated</c> per element, so a node's own handler can still read the node's
/// pre-arrange position; the host has to signal again <b>after</b> it arranges. Subscribing every node view directly
/// to the host makes that signal O(nodes) in platform event dispatch.
/// </para>
/// <para>
/// This hook gives the platform one subscription per host: the adapter raises <see cref="OnArranged"/> once, and the
/// hook invokes the registered node callbacks in one loop. The platform decides when a node must re-measure; the hook
/// only removes the repeated event subscription. It is keyed by the host element and does not keep it alive.
/// </para>
/// </remarks>
public sealed class WorkflowCanvasArrangeHook
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, WorkflowCanvasArrangeHook> Instances = new();

    private readonly object _gate = new();
    private readonly List<Action> _listeners = [];
    private int _generation;

    private WorkflowCanvasArrangeHook()
    {
    }

    /// <summary>Gets the hook shared by everything on <paramref name="host"/>, creating it on first use.</summary>
    /// <param name="host">The coordinate host element whose arrange every node waits for.</param>
    /// <returns>The shared hook.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="host"/> is <see langword="null"/>.</exception>
    public static WorkflowCanvasArrangeHook For(object host)
    {
        if (host is null) throw new ArgumentNullException(nameof(host));

        return Instances.GetValue(host, static _ => new WorkflowCanvasArrangeHook());
    }

    /// <summary>Gets the number of arrange notifications raised so far.</summary>
    public int Generation => System.Threading.Volatile.Read(ref _generation);

    /// <summary>Gets whether no node view is registered.</summary>
    public bool IsEmpty
    {
        get { lock (_gate) return _listeners.Count == 0; }
    }

    /// <summary>Registers a callback invoked after the host arranges its children.</summary>
    /// <param name="onArranged">The node's post-arrange gate; invoked once per <see cref="OnArranged"/> call.</param>
    /// <returns>A lease that removes the callback when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="onArranged"/> is <see langword="null"/>.</exception>
    public IDisposable Subscribe(Action onArranged)
    {
        if (onArranged is null) throw new ArgumentNullException(nameof(onArranged));

        lock (_gate)
        {
            _listeners.Add(onArranged);
        }

        return new Lease(this, onArranged);
    }

    /// <summary>Raises the registered callbacks; the adapter calls this once per host arrange.</summary>
    /// <remarks>
    /// The generation is raised before the callbacks run, so a callback that reads <see cref="Generation"/> observes
    /// the arrange that is currently being delivered.
    /// </remarks>
    public void OnArranged()
    {
        Action[] snapshot;
        lock (_gate)
        {
            if (_listeners.Count == 0)
            {
                return;
            }

            snapshot = _listeners.ToArray();
        }

        System.Threading.Interlocked.Increment(ref _generation);

        for (var index = 0; index < snapshot.Length; index++)
        {
            snapshot[index]();
        }
    }

    private void Remove(Action onArranged)
    {
        lock (_gate)
        {
            _listeners.Remove(onArranged);
        }
    }

    private sealed class Lease(WorkflowCanvasArrangeHook owner, Action onArranged) : IDisposable
    {
        private WorkflowCanvasArrangeHook? _owner = owner;

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null)
            {
                return;
            }

            _owner = null;
            owner.Remove(onArranged);
        }
    }
}
