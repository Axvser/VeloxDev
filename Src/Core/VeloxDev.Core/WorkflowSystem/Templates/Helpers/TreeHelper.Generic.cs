using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using VeloxDev.MVVM;
using VeloxDev.TimeLine;
using VeloxDev.WorkflowSystem.StandardEx;

using VeloxDev.WorkflowSystem.Input;
namespace VeloxDev.WorkflowSystem;


/// <summary>
/// [ Component Helper ] Provide standard supports for Tree Component
/// </summary>
/// <typeparam name="T">The type of the Tree ViewModel that this helper is designed for.</typeparam>
// 虚拟化趟由 TreeHelper 自己合并后背压投回宿主上下文并保留 tick 线程判脏；显式留在 Background，避免宿主忙时整条 tick 挂起。
[Tick(channel: nameof(TreeHelper), fps: 10, Weak = true, ThreadMode = TickThreadMode.Background)]
public partial class TreeHelper<T> : ITreeHelper, IWorkflowHostContext, ITreeEvents, IInputEvents, ITreePointerTarget, IWorkflowLayoutHost
    where T : class, ITreeComponent
{
    private IWorkflowLayoutSolver? layoutSolver;

    /// <summary>The default spatial grid cell size for a virtualizing helper.</summary>
    public const double DefaultCellSize = 200d;

    /// <summary>The default static prefetch range, in canvas units; zero disables the static range expansion.</summary>
    public const double DefaultPrefetchRange = 0d;

    /// <inheritdoc />
    public InputRelay Input { get; } = new();

    /// <summary>Creates a helper with virtualization off.</summary>
    public TreeHelper()
    {
        useVirtualization = false;
        queuedPassCallback = RunQueuedVirtualizationPass;
    }

    /// <summary>Creates a helper with virtualization on and the default static prefetch range disabled.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    public TreeHelper(double cellSize) : this(cellSize, DefaultPrefetchRange)
    {
    }

    /// <summary>Creates a helper with virtualization on and an explicit prefetch range.</summary>
    /// <param name="cellSize">The cell size of the spatial grid.</param>
    /// <param name="prefetchRange">The static prefetch range, in canvas units, added around each virtualization query region; zero disables it.</param>
    public TreeHelper(double cellSize, double prefetchRange)
    {
        useVirtualization = true;
        queuedPassCallback = RunQueuedVirtualizationPass;
        CellSize = cellSize;
        PrefetchRange = Math.Max(0d, prefetchRange);
        if (!TickManager.IsRunning(nameof(TreeHelper)))
        {
            TickManager.Start(nameof(TreeHelper));
        }
    }

    /// <summary>The tree this helper is installed on, when it matches <typeparamref name="T"/>.</summary>
    public T? Component { get; protected set; }

    /// <inheritdoc />
    public SynchronizationContext? HostContext => hostContext;
    private IReadOnlyCollection<IVeloxCommand> commands = [];
    private double CellSize { get; } = DefaultCellSize;
    private double PrefetchRange { get; } = DefaultPrefetchRange;

    private readonly bool useVirtualization = false;
    private int isDirty;
    // 安装线程的同步上下文。可见集绑在 UI 上，tick 线程自己不能碰 —— 只能把这一趟送回宿主上下文执行。
    private volatile SynchronizationContext? hostContext;
    // 宿主显式设过（包括显式设成 null 表示「就地执行」）时，Install 不再猜。
    private bool hostContextSet;
    // 没有上下文时只在 Debug 下提示一次；行为不变，仍按既有契约在 tick 线程就地执行。
    private bool warnedMissingHostContext;
    private int uiPassQueued;
    // 每次 Install 递增；投递时把版本一并带走，卸载/换线程重装后旧上下文里的回投才会被丢掉。
    private int installVersion;
    // 安装代际状态与缓存回调：脏趟投递不建闭包，每代一个状态对象，旧回调靠版本检查丢弃。
    private TreeVirtualizationPassState? passState;
    private readonly SendOrPostCallback queuedPassCallback;

    // 可观测计数：只记事实，不参与调度。全部走 Interlocked，tick 线程与 UI 线程同时写也不会丢。
    private long dirtyRequestCount;
    private long passPostCount;
    private long passRunCount;
    private long passEmptyCount;
    private long lastPassTicks;
    private long totalPassTicks;

    partial void Update(FrameEventArgs e)
    {
        if (!useVirtualization || Volatile.Read(ref isDirty) == 0) return;

        var context = hostContext;
        if (context is null || ReferenceEquals(context, SynchronizationContext.Current))
        {
            if (context is null) WarnMissingHostContextOnce();
            RunVirtualizationPass();
            return;
        }

        // 合并背压：UI 忙时只留一趟排队，tick 不会把它堆成一条长队。
        if (Interlocked.Exchange(ref uiPassQueued, 1) != 0) return;

        try
        {
            Interlocked.Increment(ref passPostCount);
            context.Post(queuedPassCallback, passState);
        }
        catch (Exception ex)
        {
            // 上下文关停（应用退出）时 Post 会抛。放回旗标，下一 tick 再试；这一帧不做事。
            Interlocked.Exchange(ref uiPassQueued, 0);
            Debug.WriteLine($"TreeHelper: failed to post the virtualization pass to the host context: {ex.Message}");
        }
    }

    // 只提示，不改行为：headless 宿主没有上下文时，虚拟化趟一直在 tick 线程执行。
    [Conditional("DEBUG")]
    private void WarnMissingHostContextOnce()
    {
        if (warnedMissingHostContext) return;
        warnedMissingHostContext = true;
        Debug.WriteLine($"TreeHelper[{typeof(T).Name}]: no SynchronizationContext was captured on Install; the virtualization pass runs on the tick thread.");
    }

    private void RunQueuedVirtualizationPass(object? state)
    {
        // 旧安装留下的回投：它盯的那一树已经换掉了，别拿新组件在旧线程上跑。
        if (state is not TreeVirtualizationPassState pass || pass.InstallVersion != Volatile.Read(ref installVersion)) return;

        Interlocked.Exchange(ref uiPassQueued, 0);
        RunVirtualizationPass();
    }

    private void RunVirtualizationPass()
    {
        // 先取走脏标记：这一趟执行期间的变更会重新标脏，由下一 tick 接手，不会被这里吞掉。
        if (Interlocked.Exchange(ref isDirty, 0) == 0)
        {
            Interlocked.Increment(ref passEmptyCount);
            return;
        }

        Interlocked.Increment(ref passRunCount);
        var started = Stopwatch.GetTimestamp();

        try
        {
            Component?.Virtualize(Viewport);
            BroadcastVisibleItemLayout();
        }
        finally
        {
            var elapsed = Stopwatch.GetTimestamp() - started;
            Interlocked.Exchange(ref lastPassTicks, elapsed);
            Interlocked.Add(ref totalPassTicks, elapsed);
        }
    }

    private void BroadcastVisibleItemLayout()
    {
        foreach (var item in VisibleItems)
        {
            if (item is INodeComponent node)
            {
                node.OnPropertyChanged(nameof(node.Anchor));
                node.OnPropertyChanged(nameof(node.Size));
            }
        }
    }

    [VeloxProperty] private ObservableCollection<IWorkflowComponent> visibleItems = [];
    partial void OnItemAddedToVisibleItems(IEnumerable<IWorkflowComponent> items)
    {
        foreach (var item in items)
        {
            OnVisibleItemsAdded(item);
        }
    }
    partial void OnItemRemovedFromVisibleItems(IEnumerable<IWorkflowComponent> items)
    {
        foreach (var item in items)
        {
            OnVisibleItemsRemoved(item);
        }
    }
    /// <summary>Raises <see cref="VisibleItemAdded"/>.</summary>
    protected virtual void OnVisibleItemsAdded(IWorkflowComponent visibleItem) => VisibleItemAdded?.Invoke(this, visibleItem);
    /// <summary>Raises <see cref="VisibleItemRemoved"/>.</summary>
    protected virtual void OnVisibleItemsRemoved(IWorkflowComponent visibleItem) => VisibleItemRemoved?.Invoke(this, visibleItem);

    [VeloxProperty] private Viewport viewport = new();
    partial void OnViewportChanged(Viewport oldValue, Viewport newValue)
    {
        // 未启用虚拟化的 Helper 没有空间映射；Viewport 仍可能在宿主首次布局时被推送。
        if (useVirtualization) Virtualize(newValue);
    }

    /// <inheritdoc />
    public event EventHandler<INodeComponent>? NodeAdded;
    /// <inheritdoc />
    public event EventHandler<INodeComponent>? NodeRemoved;
    /// <inheritdoc />
    public event EventHandler<ILinkComponent>? LinkAdded;
    /// <inheritdoc />
    public event EventHandler<ILinkComponent>? LinkRemoved;
    /// <inheritdoc />
    public event EventHandler<IWorkflowComponent>? VisibleItemAdded;
    /// <inheritdoc />
    public event EventHandler<IWorkflowComponent>? VisibleItemRemoved;

    /// <inheritdoc />
    public virtual void Install(ITreeComponent tree)
    {
        Component = tree as T;
        tree.VirtualLink = CreateVirtualLink();
        commands = tree.GetStandardCommands();
        VisibleItems = [];
        tree.Nodes.CollectionChanged += OnNodesChanged;
        tree.Links.CollectionChanged += OnLinksChanged;

        // 上下文跟着这一次安装走：每次安装都重新取安装线程的上下文（宿主显式指定的除外）。
        // 虚拟化关闭的 Helper 也记录，供上层读取树所在线程。
        if (!hostContextSet) hostContext = SynchronizationContext.Current;

        if (!useVirtualization) return;

        warnedMissingHostContext = false;
        passState = new TreeVirtualizationPassState(Interlocked.Increment(ref installVersion));
        // 上一次安装可能留下没被消费的投递；新安装必须能重新排队，否则这一树永远等不到虚拟化。
        Interlocked.Exchange(ref uiPassQueued, 0);

        if (Component is null || tree.EnableMap(CellSize, VisibleItems) < 0)
        {
            Debug.Fail("EnableMap did not return a non-negative value as expected. Please check the implementation of EnableMap in the ITreeComponent.");
        }
        else
        {
            tree.SetVirtualizePrefetch(PrefetchRange);
        }
        InitializeTick();
    }

    /// <inheritdoc />
    public virtual void Uninstall(ITreeComponent tree)
    {
        Component = null;
        commands = [];
        tree.Nodes.CollectionChanged -= OnNodesChanged;
        tree.Links.CollectionChanged -= OnLinksChanged;

        // 自动捕获的上下文属于这一次安装；卸载后不再持有，免得移除行为生效前还往旧 UI 投递。
        if (!hostContextSet) hostContext = null;

        if (!useVirtualization) return;

        if (tree.ClearMap() != 5)
        {
            Debug.WriteLine("ClearMap did not return 5 as expected. Please check the implementation of ClearMap in the ITreeComponent.");
        }
        VisibleItems.Clear();
        // 卸载也是一代结束：没被消费的投递必须在版本检查处被丢掉，不能拿 Component == null 再跑一趟。
        passState = new TreeVirtualizationPassState(Interlocked.Increment(ref installVersion));
        Interlocked.Exchange(ref uiPassQueued, 0);
        CloseTick();
    }

    /// <inheritdoc />
    public virtual void Closing() => commands.StandardClosing();
    /// <inheritdoc />
    public virtual async Task CloseAsync()
    {
        if (Component is not null) await Component.StandardCloseAsync();
    }
    /// <inheritdoc />
    public virtual void Closed() => commands.StandardClosed();

    /// <inheritdoc />
    public virtual ILinkComponent CreateLink(
        ISlotComponent sender,
        ISlotComponent receiver)
        => new LinkDefaultViewModel()
        {
            Sender = sender,
            Receiver = receiver,
        };

    /// <inheritdoc />
    public virtual ILinkComponent CreateVirtualLink()
        => new LinkDefaultViewModel()
        {
            Sender = new SlotDefaultViewModel(),
            Receiver = new SlotDefaultViewModel(),
        };

    /// <inheritdoc />
    public virtual void CreateNode(INodeComponent node)
        => Component?.StandardCreateNode(node);

    /// <inheritdoc />
    public virtual void SetPointer(Anchor anchor)
        => Component?.StandardSetPointer(anchor);

    /// <inheritdoc />
    public virtual void SetPointerPosition(double horizontal, double vertical)
        => Component?.StandardSetPointer(horizontal, vertical);

    /// <inheritdoc />
    public virtual void Virtualize(Viewport viewport)
    {
        if (!useVirtualization) return;
        Component?.Virtualize(viewport);
    }

    /// <summary>
    /// Binds the virtualization passes that <see cref="MarkDirty"/> schedules to <paramref name="context"/>, the
    /// host's UI context.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A virtualizing helper rebuilds <see cref="VisibleItems"/> and re-raises node layout notifications, both of
    /// which are normally bound to UI. Its tick runs on a timer thread, so the pass is posted to this context rather
    /// than executed there. Every <see cref="Install"/> captures
    /// <see cref="SynchronizationContext.Current"/> afresh when nothing was set explicitly, so a helper moved to a
    /// different tree is rebound to that installation's thread; <see cref="Uninstall"/> drops the captured context.
    /// </para>
    /// <para>
    /// Pass null for a host with no UI context (a service, a headless test): the pass then runs inline on the tick
    /// thread, as it always did. An explicit value — null included — survives later installations.
    /// </para>
    /// </remarks>
    /// <param name="context">The context the visible set may be touched on, or null to run inline.</param>
    /// <returns>This helper, so the call can be chained onto a constructor.</returns>
    public TreeHelper<T> WithSynchronizationContext(SynchronizationContext? context)
    {
        hostContextSet = true;
        hostContext = context;
        return this;
    }

    #region Virtualization metrics

    /// <summary>
    /// The number of <see cref="MarkDirty"/> calls since the helper was created (or since
    /// <see cref="ResetVirtualizationMetrics"/>), including calls the tick later merged into one pass.
    /// </summary>
    /// <remarks>
    /// Only the public <see cref="MarkDirty"/> entry counts. The collection-change paths in this type set the dirty
    /// flag directly; they are reported through <see cref="PassRunCount"/> once a pass drains them.
    /// </remarks>
    public long DirtyRequestCount => Interlocked.Read(ref dirtyRequestCount);

    /// <summary>
    /// The number of virtualization passes posted to the host's <see cref="SynchronizationContext"/>.
    /// </summary>
    /// <remarks>
    /// A posted pass whose install version no longer matches is still counted here: it was scheduled, then dropped.
    /// </remarks>
    public long PassPostCount => Interlocked.Read(ref passPostCount);

    /// <summary>The number of virtualization passes that actually ran (drained a dirty flag and updated the visible set).</summary>
    public long PassRunCount => Interlocked.Read(ref passRunCount);

    /// <summary>
    /// The number of pass dispatches that found nothing to do — the dirty flag had already been drained by an
    /// earlier dispatch.
    /// </summary>
    public long PassEmptyCount => Interlocked.Read(ref passEmptyCount);

    /// <summary>The wall-clock duration of the most recent virtualization pass, or zero when none has run.</summary>
    public TimeSpan LastVirtualizationPassDuration => ToDuration(Interlocked.Read(ref lastPassTicks));

    /// <summary>The summed wall-clock duration of every virtualization pass that ran.</summary>
    public TimeSpan TotalVirtualizationPassDuration => ToDuration(Interlocked.Read(ref totalPassTicks));

    /// <summary>Resets every virtualization metric to zero.</summary>
    /// <remarks>A diagnostic hook: the counters are additive read-only state and never affect scheduling.</remarks>
    public void ResetVirtualizationMetrics()
    {
        Interlocked.Exchange(ref dirtyRequestCount, 0);
        Interlocked.Exchange(ref passPostCount, 0);
        Interlocked.Exchange(ref passRunCount, 0);
        Interlocked.Exchange(ref passEmptyCount, 0);
        Interlocked.Exchange(ref lastPassTicks, 0);
        Interlocked.Exchange(ref totalPassTicks, 0);
    }

    private static TimeSpan ToDuration(long stopwatchTicks)
        => stopwatchTicks <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(stopwatchTicks / (double)Stopwatch.Frequency);

    #endregion

    #region Data CallBack
    private void OnNodesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems is null) return;
                foreach (var item in e.NewItems)
                {
                    if (item is INodeComponent node)
                    {
                        OnNodeAdded(node);
                        Interlocked.Exchange(ref isDirty, 1);
                    }
                }
                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems is null) return;
                foreach (var item in e.OldItems)
                {
                    if (item is INodeComponent node)
                    {
                        OnNodeRemoved(node);
                        Interlocked.Exchange(ref isDirty, 1);
                    }
                }
                break;
        }
        VirtualizeAfterCollectionChange();
    }

    // 可见集只能由宿主上下文写；变更来自别的线程时只标脏，等 tick 把这一趟投递回宿主上下文。
    private void VirtualizeAfterCollectionChange()
    {
        var context = hostContext;
        if (!useVirtualization || context is null || ReferenceEquals(context, SynchronizationContext.Current))
        {
            Component?.Virtualize(Viewport);
            return;
        }

        Interlocked.Exchange(ref isDirty, 1);
    }
    /// <summary>Raises <see cref="NodeAdded"/>.</summary>
    protected virtual void OnNodeAdded(INodeComponent node) => NodeAdded?.Invoke(Component, node);
    /// <summary>Raises <see cref="NodeRemoved"/>.</summary>
    protected virtual void OnNodeRemoved(INodeComponent node) => NodeRemoved?.Invoke(Component, node);

    private void OnLinksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems is null) return;
                foreach (var item in e.NewItems)
                {
                    if (item is ILinkComponent link)
                    {
                        OnLinkAdded(link);
                        Interlocked.Exchange(ref isDirty, 1);
                    }
                }
                break;
            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems is null) return;
                foreach (var item in e.OldItems)
                {
                    if (item is ILinkComponent link)
                    {
                        OnLinkRemoved(link);
                        Interlocked.Exchange(ref isDirty, 1);
                    }
                }
                break;
        }
        VirtualizeAfterCollectionChange();
    }
    /// <summary>Raises <see cref="LinkAdded"/>.</summary>
    protected virtual void OnLinkAdded(ILinkComponent link) => LinkAdded?.Invoke(Component, link);
    /// <summary>Raises <see cref="LinkRemoved"/>.</summary>
    protected virtual void OnLinkRemoved(ILinkComponent link) => LinkRemoved?.Invoke(Component, link);
    #endregion

    #region Connection Manager
    /// <summary>
    /// Raised when a connection between two ports is about to be made — before <see cref="ValidateConnection"/> is
    /// asked. Refusing here is the per-drag answer a host can give without subclassing its Helper.
    /// </summary>
    public event EventHandler<ConnectionEventArgs>? Connecting;

    /// <summary>Raised once the link exists, carrying the same handle as <see cref="Connecting"/>.</summary>
    public event EventHandler<ConnectionEventArgs>? Connected;

    /// <summary>
    /// Asks the host whether this connection may be made, and hands back the handle the caller passes on to
    /// <see cref="RaiseConnected"/>.
    /// </summary>
    /// <param name="sender">The port the connection leaves.</param>
    /// <param name="receiver">The port it arrives at.</param>
    public virtual WorkflowEventHandle RaiseConnecting(ISlotComponent sender, ISlotComponent receiver)
    {
        var handle = new WorkflowEventHandle();
        Connecting?.Invoke(Component, new ConnectionEventArgs(sender, receiver, handle));
        return handle;
    }

    /// <summary>Reports a connection that happened, unless the handle silenced it.</summary>
    /// <param name="sender">The port the connection leaves.</param>
    /// <param name="receiver">The port it arrives at.</param>
    /// <param name="handle">The handle <see cref="RaiseConnecting"/> returned.</param>
    public virtual void RaiseConnected(ISlotComponent sender, ISlotComponent receiver, WorkflowEventHandle handle)
    {
        if (handle.StopPropagation) return;
        Connected?.Invoke(Component, new ConnectionEventArgs(sender, receiver, handle));
    }

    /// <inheritdoc />
    public virtual bool ValidateConnection(
        ISlotComponent sender,
        ISlotComponent receiver)
        => true;

    /// <inheritdoc />
    public virtual void SendConnection(ISlotComponent slot)
        => Component?.StandardSendConnection(slot);

    /// <inheritdoc />
    public virtual void ReceiveConnection(ISlotComponent slot)
        => Component?.StandardReceiveConnection(slot);

    /// <inheritdoc />
    public virtual void ResetVirtualLink()
        => Component?.StandardResetVirtualLink();
    #endregion

    #region Redo & Undo
    /// <inheritdoc />
    public virtual void Redo()
        => Component?.StandardRedo();

    /// <inheritdoc />
    public virtual void Submit(IActionPair actionPair)
        => Component?.StandardSubmit(actionPair);

    /// <inheritdoc />
    public virtual void Undo()
        => Component?.StandardUndo();

    /// <inheritdoc />
    public virtual void ClearHistory()
        => Component?.StandardClearHistory();

    /// <inheritdoc />
    /// <summary>
    /// Marks the visible set stale; the next virtualization pass rebuilds it.
    /// </summary>
    /// <remarks>Counted by <see cref="DirtyRequestCount"/> before the flag is set, so a burst is visible even when one pass drains it.</remarks>
    public virtual void MarkDirty()
    {
        Interlocked.Increment(ref dirtyRequestCount);
        Interlocked.Exchange(ref isDirty, 1);
    }
    #endregion

    #region Layout
    /// <summary>
    /// The layout solution registered for this tree; the default separation solver until replaced.
    /// </summary>
    /// <remarks>
    /// One helper belongs to one tree (one node editor), so a replacement here never leaks into another
    /// editor. Custom solutions can replace the whole solver, or construct
    /// <see cref="DefaultWorkflowLayoutSolver"/> with a different planner/cost.
    /// </remarks>
    public virtual IWorkflowLayoutSolver LayoutSolver
    {
        get => layoutSolver ??= new DefaultWorkflowLayoutSolver();
        set => layoutSolver = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <inheritdoc />
    public virtual WorkflowLayoutResult Arrange(
        INodeComponent? start, WorkflowLayoutOptions? options = null)
    {
        if (Component is not { } tree)
        {
            throw new InvalidOperationException("The tree helper is not installed on a tree.");
        }

        options ??= new WorkflowLayoutOptions();
        if (start is not null) options.StartNode = start;
        return LayoutSolver.Arrange(tree, options);
    }
    #endregion
}
