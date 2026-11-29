using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// WinUI attached behavior that measures a node template's declared slot parts and writes their canvas-local anchors
/// back to the model.
/// </summary>
/// <remarks>
/// <para>
/// Attach it to the node view root and name the parts with <see cref="SlotNamesProperty"/> and
/// <see cref="SlotEnumeratorNamesProperty"/> (comma-separated <c>x:Name</c>s). The behavior owns only the platform
/// half — the visual-tree walk, the <c>TransformToVisual</c> transform, the coordinate-host hook and the UI-thread
/// hand-off; which parts to measure, their order, duplicate suppression and the re-measure schedule belong to
/// <see cref="SlotLayoutPipelineCore"/>.
/// </para>
/// <para>
/// The transform into the coordinate host already inverts the canvas translation, so the locator reports
/// <see cref="SlotCoordinateSpace.CanvasLocal"/> and the pipeline writes the measured center unchanged.
/// </para>
/// </remarks>
public sealed class WorkflowSlotLayoutBehavior : DependencyObject
{
    private sealed class LayoutState
    {
        public SlotLayoutPipelineCore? Pipeline { get; set; }
        public INotifyPropertyChanged? PropertyChangedSource { get; set; }
        public PropertyChangedEventHandler? PropertyChangedHandler { get; set; }
        public EventHandler<object>? LayoutUpdatedHandler { get; set; }

        // 坐标宿（PART_Canvas）在节点自身子树布局完成后才重排其子元素。WinUI 的 LayoutUpdated 是逐元素的，所以同步在节点自身的 LayoutUpdated 上可能在节点移动前的画布位置量插槽，
        // 而连线端点（绑到量到的锚点）在折叠缩放中就比节点慢一帧 —— 表现为「缩放时连线端点从端口上垂下来」。
        // 宿主的 LayoutUpdated 读到的是排完后的几何（WPF 家免疫，因为 WPF 的 LayoutUpdated 整棵树布局趟只触发一次，总是排完之后）。
        // A7：不再让每个节点各挂一份宿主的 LayoutUpdated；宿主只订阅一次，经 Core 的 WorkflowCanvasArrangeHook 扇出。
        public FrameworkElement? CoordinateHost { get; set; }
        public IDisposable? CanvasArrangeLease { get; set; }

        // 枚举插槽的容器可能还没生成；低优先级重试只保留一份，避免每个布局趟都叠一条队列。
        public bool RetryQueued { get; set; }

        // 布局趟的成本闸门：WinUI 的 LayoutUpdated 对整棵可视树逐元素触发，每个节点每趟都会收到；
        // 每趟都跑 Core 的指纹与测量会对每个槽位做一次 TransformToVisual（实测约 16 µs/次）。
        // 闸门只看几何（尺寸 + 画布位置）；槽位集合变化由下面的 CollectionChanged 订阅置脏，
        // 模型属性、尺寸、配置、装载各自有自己的同步测量入口。
        public bool HasLayoutKey { get; set; }
        public double KeyWidth { get; set; }
        public double KeyHeight { get; set; }
        public double KeyLeft { get; set; }
        public double KeyTop { get; set; }

        public bool HasHostKey { get; set; }
        public double HostWidth { get; set; }
        public double HostHeight { get; set; }
        public double HostLeft { get; set; }
        public double HostTop { get; set; }

        // 枚举插槽的行增删不改节点外框，只能由集合通知发现；只置脏，下一趟布局再同步测量。
        public bool LayoutDirty { get; set; } = true;
        public List<INotifyCollectionChanged>? CollectionSources { get; set; }
        public NotifyCollectionChangedEventHandler? CollectionHandler { get; set; }

        // 廉价的「子元素代次」：容器集合或 ItemsSource 变化时自增。Core 据此决定要不要重走控件身份遍历；
        // 不实现这个信号时 Core 每趟都会遍历，所以漏掉一次自增只会多走一趟，不会漏测。
        public int ChildrenGeneration { get; set; }

        // ItemsSource 或 ItemTemplate 被替换时容器会重建，但旧集合的 CollectionChanged 不再触发；
        // 用 DP 回调置脏并重订阅。
        public List<(ItemsControl Items, DependencyProperty Property, long Token)>? EnumeratorSourceHooks { get; set; }
    }

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty SlotNamesProperty = DependencyProperty.RegisterAttached(
        "SlotNames",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    public static readonly DependencyProperty SlotEnumeratorNamesProperty = DependencyProperty.RegisterAttached(
        "SlotEnumeratorNames",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    public static readonly DependencyProperty CoordinateHostNameProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostName",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    public static readonly DependencyProperty CoordinateHostTypeProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostType",
        typeof(Type),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(LayoutState),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static string? GetSlotNames(DependencyObject element) => element.GetValue(SlotNamesProperty) as string;
    public static void SetSlotNames(DependencyObject element, string? value) => element.SetValue(SlotNamesProperty, value);

    public static string? GetSlotEnumeratorNames(DependencyObject element) => element.GetValue(SlotEnumeratorNamesProperty) as string;
    public static void SetSlotEnumeratorNames(DependencyObject element, string? value) => element.SetValue(SlotEnumeratorNamesProperty, value);

    public static string? GetCoordinateHostName(DependencyObject element) => element.GetValue(CoordinateHostNameProperty) as string;
    public static void SetCoordinateHostName(DependencyObject element, string? value) => element.SetValue(CoordinateHostNameProperty, value);

    public static Type? GetCoordinateHostType(DependencyObject element) => element.GetValue(CoordinateHostTypeProperty) as Type;
    public static void SetCoordinateHostType(DependencyObject element, Type? value) => element.SetValue(CoordinateHostTypeProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control)
        {
            return;
        }

        if (e.NewValue is true)
        {
            Attach(control);
            return;
        }

        Detach(control);
    }

    private static void OnConfigurationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UserControl control || control.GetValue(StateProperty) is not LayoutState)
        {
            return;
        }

        // 配置换了就得换一条流水线：部件名集合在构造时固化成 WatchedPropertyNames。
        RebuildPipeline(control);
        Measure(control, SlotLayoutTrigger.Configuration);
    }

    private static void Attach(UserControl control)
    {
        Detach(control);

        control.SetValue(StateProperty, new LayoutState());
        control.Loaded += OnLoaded;
        control.Unloaded += OnUnloaded;
        control.DataContextChanged += OnDataContextChanged;
        // LayoutUpdated 的 sender 永远是 null（微软文档），所以用闭包捕获控件；同步写入交给共享批次，在布局 pass 内同步 Flush。
        // 异步 DispatcherQueue 跳转会让插槽锚点（及绑到它的连线）比节点折叠慢一帧。
        if (control.GetValue(StateProperty) is LayoutState state)
        {
            state.LayoutUpdatedHandler = (_, _) => OnNodeLayoutUpdated(control, state);
            control.LayoutUpdated += state.LayoutUpdatedHandler;
        }
        control.SizeChanged += OnSizeChanged;
        UpdatePropertyChangedSubscription(control);
        RebuildPipeline(control);
        Measure(control, SlotLayoutTrigger.Attachment);
    }

    private static void Detach(UserControl control)
    {
        control.Loaded -= OnLoaded;
        control.Unloaded -= OnUnloaded;
        control.DataContextChanged -= OnDataContextChanged;
        control.SizeChanged -= OnSizeChanged;

        if (control.GetValue(StateProperty) is LayoutState state)
        {
            if (state.LayoutUpdatedHandler is not null)
            {
                control.LayoutUpdated -= state.LayoutUpdatedHandler;
                state.LayoutUpdatedHandler = null;
            }

            DetachCoordinateHost(state);

            if (state.PropertyChangedSource is not null)
            {
                state.PropertyChangedSource.PropertyChanged -= state.PropertyChangedHandler;
            }

            ReleaseEnumeratorChanges(state);
            state.Pipeline?.Stop();
            state.Pipeline = null;
        }

        control.ClearValue(StateProperty);
    }

    private static void RebuildPipeline(UserControl control)
    {
        if (control.GetValue(StateProperty) is not LayoutState state)
        {
            return;
        }

        state.Pipeline?.Stop();
        state.Pipeline = null;
        // 配置或节点换了：布局趟的闸门必须重新打开，让下一趟照旧走 Core 的指纹与测量。
        state.HasLayoutKey = false;
        state.HasHostKey = false;
        state.LayoutDirty = true;
        ReleaseEnumeratorChanges(state);

        if (control.DataContext is not INodeComponent node)
        {
            return;
        }

        var configuration = new SlotLayoutConfiguration(
            GetSlotNames(control),
            GetSlotEnumeratorNames(control),
            GetCoordinateHostName(control),
            GetCoordinateHostType(control));

        state.Pipeline = new SlotLayoutPipelineCore(
            node,
            control,
            new WinUiSlotPartLocator(control, state),
            new WinUiSlotMeasurementHost(control),
            configuration);

        // 行增删不改节点外框，只能订阅集合；容器尚未生成时的补测仍由流水线自己的重试负责。
        SubscribeEnumeratorChanges(control, state);
    }

    private static void Measure(UserControl control, SlotLayoutTrigger trigger)
    {
        if (control.GetValue(StateProperty) is LayoutState { Pipeline: { } pipeline })
        {
            pipeline.RequestMeasure(trigger);
        }
    }

    // 节点自己的 LayoutUpdated：几何没变且没有置脏才跳过。脏来自枚举插槽的行增删（集合通知）、
    // 模型属性通知与配置/上下文变化。
    private static void OnNodeLayoutUpdated(UserControl control, LayoutState state)
    {
        // 有坐标宿时，画布会在节点子树之后重排子元素；节点自身的 LayoutUpdated 早于那一刻，读到的还是旧位置。
        // 交给宿主级 hook 的单一回调统一处理，避免每趟对每个节点读两遍几何 DP。
        if (state.CoordinateHost is not null)
        {
            return;
        }

        var width = control.ActualWidth;
        var height = control.ActualHeight;
        var left = Canvas.GetLeft(control);
        var top = Canvas.GetTop(control);

        if (!state.LayoutDirty
            && state.HasLayoutKey
            && Same(width, state.KeyWidth)
            && Same(height, state.KeyHeight)
            && Same(left, state.KeyLeft)
            && Same(top, state.KeyTop))
        {
            return;
        }

        state.LayoutDirty = false;
        state.HasLayoutKey = true;
        state.KeyWidth = width;
        state.KeyHeight = height;
        state.KeyLeft = left;
        state.KeyTop = top;
        Measure(control, SlotLayoutTrigger.Layout);
    }

    // 枚举插槽的 ItemsSource 行增删时置脏：它们不改节点外框尺寸，只能这样发现。模板若直接往
    // ItemsControl.Items 里塞对象（没有可通知的 ItemsSource），仍只能靠 Core 的指纹在别的触发上补。
    // 只置脏、不在通知里测量：下一趟布局会把新容器量进去；容器若还没生成，流水线自己的重试会补。
    private static void SubscribeEnumeratorChanges(UserControl control, LayoutState state)
    {
        ReleaseEnumeratorChanges(state);
        if (state.Pipeline is not { } pipeline)
        {
            return;
        }

        // 集合变化既是「下一趟布局要重测」的脏标记，也是 Core 的廉价子元素代次：容器可能被增删/重建。
        state.CollectionHandler = (_, _) =>
        {
            state.LayoutDirty = true;
            state.ChildrenGeneration++;
        };
        state.CollectionSources = [];
        state.EnumeratorSourceHooks = [];

        foreach (var name in pipeline.Configuration.EnumeratorNames)
        {
            if (control.FindName(name) is not ItemsControl items)
            {
                continue;
            }

            // ItemsSource 整体替换会重建容器，但旧集合不再通知；ItemTemplate 替换同样会重建容器。
            state.EnumeratorSourceHooks.Add((items, ItemsControl.ItemsSourceProperty,
                items.RegisterPropertyChangedCallback(
                    ItemsControl.ItemsSourceProperty,
                    (_, _) => OnEnumeratorSourceReplaced(control, state))));
            state.EnumeratorSourceHooks.Add((items, ItemsControl.ItemTemplateProperty,
                items.RegisterPropertyChangedCallback(
                    ItemsControl.ItemTemplateProperty,
                    (_, _) => OnEnumeratorSourceReplaced(control, state))));

            SubscribeSource(state, items.ItemsSource as INotifyCollectionChanged);
        }
    }

    private static void SubscribeSource(LayoutState state, INotifyCollectionChanged? source)
    {
        if (source is null || state.CollectionHandler is null || state.CollectionSources is null)
        {
            return;
        }

        if (state.CollectionSources.Contains(source))
        {
            return;
        }

        source.CollectionChanged += state.CollectionHandler;
        state.CollectionSources.Add(source);
    }

    // ItemsSource 被替换：旧集合退订、新集合订阅；容器会重建，代次自增让 Core 重走控制身份。
    private static void OnEnumeratorSourceReplaced(UserControl control, LayoutState state)
    {
        state.LayoutDirty = true;
        state.ChildrenGeneration++;

        if (state.Pipeline is not { } pipeline)
        {
            return;
        }

        ReleaseCollectionSubscriptions(state);
        state.CollectionSources = [];

        foreach (var name in pipeline.Configuration.EnumeratorNames)
        {
            if (control.FindName(name) is ItemsControl items)
            {
                SubscribeSource(state, items.ItemsSource as INotifyCollectionChanged);
            }
        }
    }

    private static void ReleaseCollectionSubscriptions(LayoutState state)
    {
        if (state.CollectionSources is null || state.CollectionHandler is null)
        {
            return;
        }

        foreach (var source in state.CollectionSources)
        {
            source.CollectionChanged -= state.CollectionHandler;
        }
    }

    private static void ReleaseEnumeratorChanges(LayoutState state)
    {
        ReleaseCollectionSubscriptions(state);
        state.CollectionSources = null;
        state.CollectionHandler = null;

        if (state.EnumeratorSourceHooks is null)
        {
            return;
        }

        foreach (var (items, property, token) in state.EnumeratorSourceHooks)
        {
            items.UnregisterPropertyChangedCallback(property, token);
        }

        state.EnumeratorSourceHooks = null;
    }

    // 坐标宿的 LayoutUpdated：它只在画布重排完子元素后才报，正是节点被搬动那一刻。位置没变就跳过；
    // 节点不在 Canvas 上（拿不到 Left/Top）时保持旧行为，每趟都测。部件集合变化由节点自己那一路负责。
    private static void OnCoordinateHostLayout(UserControl control, LayoutState state)
    {
        var width = control.ActualWidth;
        var height = control.ActualHeight;
        var left = Canvas.GetLeft(control);
        var top = Canvas.GetTop(control);

        // LayoutDirty 现在也在这里消费：节点自身的 LayoutUpdated 在有坐标宿时已让位，枚举行增删
        // （外框不变）只能靠这个标记在画布排完后重测。
        if (!state.LayoutDirty
            && !double.IsNaN(left) && !double.IsNaN(top)
            && state.HasHostKey
            && Same(width, state.HostWidth)
            && Same(height, state.HostHeight)
            && Same(left, state.HostLeft)
            && Same(top, state.HostTop))
        {
            return;
        }

        state.LayoutDirty = false;
        state.HasHostKey = true;
        state.HostWidth = width;
        state.HostHeight = height;
        state.HostLeft = left;
        state.HostTop = top;
        Measure(control, SlotLayoutTrigger.Layout);
    }

    private static bool Same(double left, double right)
        => (double.IsNaN(left) && double.IsNaN(right)) || left == right;

    // 每个坐标宿一份平台订阅：A7 之前每个节点各挂一个宿主 LayoutUpdated，宿主每趟要扇出 N 个委托。
    // 现在宿主只订阅一次，经 Core 的 WorkflowCanvasArrangeHook 把通知扇到注册的节点。
    private sealed class HostArrangeState
    {
        public EventHandler<object>? Handler { get; set; }
        public int References { get; set; }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, HostArrangeState> HostArrangeStates = new();

    private static void AttachCoordinateHost(UserControl control)
    {
        if (control.GetValue(StateProperty) is not LayoutState state || state.CoordinateHost is not null)
        {
            return;
        }

        var host = ResolveCoordinateHost(control, control);
        if (host is null)
        {
            return;
        }

        state.CoordinateHost = host;
        state.HasHostKey = false;

        var hook = WorkflowCanvasArrangeHook.For(host);
        var arrangeState = HostArrangeStates.GetValue(host, static _ => new HostArrangeState());
        if (arrangeState.Handler is null)
        {
            arrangeState.Handler = (_, _) => hook.OnArranged();
            host.LayoutUpdated += arrangeState.Handler;
        }

        arrangeState.References++;
        state.CanvasArrangeLease = hook.Subscribe(() => OnCoordinateHostLayout(control, state));
    }

    private static void DetachCoordinateHost(LayoutState state)
    {
        state.CanvasArrangeLease?.Dispose();
        state.CanvasArrangeLease = null;

        var host = state.CoordinateHost;
        if (host is not null && HostArrangeStates.TryGetValue(host, out var arrangeState))
        {
            arrangeState.References--;
            if (arrangeState.References <= 0)
            {
                if (arrangeState.Handler is not null)
                {
                    host.LayoutUpdated -= arrangeState.Handler;
                    arrangeState.Handler = null;
                }

                HostArrangeStates.Remove(host);
            }
        }

        state.CoordinateHost = null;
        state.HasHostKey = false;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is UserControl control)
        {
            if (control.GetValue(StateProperty) is LayoutState state)
            {
                state.LayoutDirty = true;
            }

            AttachCoordinateHost(control);
            Measure(control, SlotLayoutTrigger.Attachment);
        }
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is UserControl control && control.GetValue(StateProperty) is LayoutState state)
        {
            // 卸载只丢排队工作，流水线留着：重载回来时同一份配置直接复用。
            DetachCoordinateHost(state);
            state.Pipeline?.CancelPending();
        }
    }

    private static void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender is not UserControl control)
        {
            return;
        }

        // 换节点等于换了一套几何输入：闸门先打开，让下一趟布局照旧重测。
        if (control.GetValue(StateProperty) is LayoutState state)
        {
            state.HasLayoutKey = false;
            state.HasHostKey = false;
            state.LayoutDirty = true;
        }

        UpdatePropertyChangedSubscription(control);
        RebuildPipeline(control);
        AttachCoordinateHost(control);
        Measure(control, SlotLayoutTrigger.Attachment);
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is UserControl control)
        {
            // SizeChanged 只在布局趟定稿后触发（微软文档）；同步执行，插槽锚点与节点 resize 同帧更新。
            if (control.GetValue(StateProperty) is LayoutState state)
            {
                state.LayoutDirty = true;
            }

            Measure(control, SlotLayoutTrigger.Layout);
        }
    }

    private static void OnNodePropertyChanged(UserControl control, PropertyChangedEventArgs e)
    {
        if (control.GetValue(StateProperty) is not LayoutState { Pipeline: { } pipeline } state)
        {
            return;
        }

        // 只看与插槽位置有关的属性名：标题、颜色这类变更不该重跑一遍测量。
        if (e.PropertyName is not null && !pipeline.WatchedPropertyNames.Contains(e.PropertyName))
        {
            return;
        }

        // 模型变了：下一趟布局也要同步重测（槽位模型换了位置但外框尺寸不变时，布局趟是唯一时机）。
        state.LayoutDirty = true;
        pipeline.RequestMeasure(SlotLayoutTrigger.Model);
    }

    private static void UpdatePropertyChangedSubscription(UserControl control)
    {
        if (control.GetValue(StateProperty) is not LayoutState state)
        {
            return;
        }

        if (state.PropertyChangedSource is not null)
        {
            state.PropertyChangedSource.PropertyChanged -= state.PropertyChangedHandler;
            state.PropertyChangedSource = null;
            state.PropertyChangedHandler = null;
        }

        if (control.DataContext is INotifyPropertyChanged notify)
        {
            state.PropertyChangedSource = notify;
            state.PropertyChangedHandler = (_, e) => OnNodePropertyChanged(control, e);
            notify.PropertyChanged += state.PropertyChangedHandler;
        }
    }

    // ── 平台层：可视树遍历与坐标转换 ────────────────────────────────────────

    private sealed class WinUiSlotPartLocator(UserControl owner, LayoutState state) : ISlotPartLocator, ISlotPartIdentityLocator, ISlotPartGenerationLocator
    {
        // TransformToVisual 到画布已经反转了画布平移，中心就是世界/画布局部坐标，不能再减 ActualOffset。
        public SlotCoordinateSpace CoordinateSpace => SlotCoordinateSpace.CanvasLocal;

        public ISlotPart? FindNamedSlot(string name)
            => owner.FindName(name) is FrameworkElement element ? new WinUiSlotPart(owner, element) : null;

        public IReadOnlyList<ISlotPart> FindEnumeratedSlots(string name)
        {
            if (owner.FindName(name) is not ItemsControl items || items.Items.Count == 0)
            {
                return Array.Empty<ISlotPart>();
            }

            var parts = new List<ISlotPart>(items.Items.Count);
            var missing = false;
            for (var i = 0; i < items.Items.Count; i++)
            {
                if (items.ContainerFromIndex(i) is not DependencyObject container)
                {
                    missing = true;
                    continue;
                }

                // 插槽自身不带控件名：它住在 item template 里，宿主名字作用域够不着，只能沿容器向下找。
                if (FindDescendantWithSlotDataContext(container) is not { } slotView)
                {
                    missing = true;
                    continue;
                }

                parts.Add(new WinUiSlotPart(owner, slotView));

                // 容器已存在但尚未测量 —— 本趟跳过，稍后重试。
                if (slotView.ActualWidth <= 0d || slotView.ActualHeight <= 0d)
                {
                    missing = true;
                }
            }

            if (missing)
            {
                ScheduleRetry();
            }

            return parts;
        }

        public object? ResolveCoordinateHost(string? hostName, Type? hostType)
            => global::VeloxDev.WorkflowSystem.AttachedBehaviors.WorkflowSlotLayoutBehavior.ResolveCoordinateHost(
                owner, owner, hostName, hostType);

        public int CountSlots(IReadOnlyList<string> slotNames, IReadOnlyList<string> enumeratorNames)
        {
            // 指纹里只数 FindEnumeratedSlots 能看见的部件：数 items.Items.Count 会让「容器还没生成」那一趟
            // 得到一个看似完整的指纹，那一趟被当成测过，锚点停在 NaN，整条连线不画。
            var count = 0;

            foreach (var name in slotNames)
            {
                if (owner.FindName(name) is FrameworkElement)
                {
                    count++;
                }
            }

            foreach (var name in enumeratorNames)
            {
                if (owner.FindName(name) is not ItemsControl items)
                {
                    continue;
                }

                for (var i = 0; i < items.Items.Count; i++)
                {
                    if (items.ContainerFromIndex(i) is not null)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        // 廉价信号：集合/ItemsSource 变化时自增。没有变化时 Core 跳过上面那趟 FindName + ContainerFromIndex 遍历。
        public int GetChildrenGeneration() => state.ChildrenGeneration;

        // 与 CountSlots 同一趟遍历，额外哈希已实现的元素身份：同一模型槽位换一批容器时数量不变，
        // 只有它能发现容器重建。无分配。
        public int ComputeSlotIdentity(
            IReadOnlyList<string> slotNames,
            IReadOnlyList<string> enumeratorNames,
            out int slotCount)
        {
            var count = 0;
            var hash = 17;

            foreach (var name in slotNames)
            {
                if (owner.FindName(name) is FrameworkElement element)
                {
                    count++;
                    hash = unchecked(hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(element));
                }
            }

            foreach (var name in enumeratorNames)
            {
                if (owner.FindName(name) is not ItemsControl items)
                {
                    continue;
                }

                for (var i = 0; i < items.Items.Count; i++)
                {
                    if (items.ContainerFromIndex(i) is { } container)
                    {
                        count++;
                        hash = unchecked(hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(container));
                    }
                }
            }

            slotCount = count;
            return hash;
        }

        // 容器尚未生成或尚未测量：布局完成后重试一次（低优先级），重试跳上重新请求一次无条件测量。
        private void ScheduleRetry()
        {
            if (state.RetryQueued)
            {
                return;
            }

            var queue = owner.DispatcherQueue;
            if (queue is null)
            {
                return;
            }

            state.RetryQueued = true;
            if (!queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                state.RetryQueued = false;
                Measure(owner, SlotLayoutTrigger.Attachment);
            }))
            {
                state.RetryQueued = false;
            }
        }
    }

    private sealed class WinUiSlotPart(UserControl nodeView, FrameworkElement element) : ISlotPart, ISlotPartVisibility
    {
        public ISlotComponent? Slot => element.DataContext as ISlotComponent;

        public bool IsMeasured => element.ActualWidth > 0d && element.ActualHeight > 0d;

        // WinUI 没有有效可见性属性：自己与节点视图都 Visible 才算可见（池化回收会把节点视图 Collapsed）。
        public bool IsVisible
            => element.Visibility == Visibility.Visible && nodeView.Visibility == Visibility.Visible;

        public SlotCenter? MeasureCenter(object? relativeTo)
        {
            var target = relativeTo as UIElement ?? nodeView;

            try
            {
                var center = element.TransformToVisual(target).TransformPoint(
                    new Windows.Foundation.Point(element.ActualWidth / 2d, element.ActualHeight / 2d));
                return new SlotCenter(center.X, center.Y);
            }
            catch (ArgumentException)
            {
                // 布局中途元素可能已脱离可视树；这一趟不报中心，流水线会退回节点局部空间。
                return null;
            }
        }
    }

    private sealed class WinUiSlotMeasurementHost(UserControl owner) : ISlotMeasurementHost
    {
        public (double Width, double Height) ReadNodeSize() => (owner.ActualWidth, owner.ActualHeight);

        public Anchor ReadAnchor(ISlotComponent slot) => slot.Anchor;

        public void WriteAnchor(ISlotComponent slot, Anchor anchor) => slot.Anchor = anchor;

        public void InvalidateMeasure() => owner.InvalidateMeasure();

        public bool Post(Action flush)
            => owner.DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Normal, () => flush()) ?? false;
    }

    private static FrameworkElement? ResolveCoordinateHost(
        UserControl control, UserControl parentHost, string? hostName = null, Type? hostType = null)
    {
        var name = hostName ?? GetCoordinateHostName(control);
        if (!string.IsNullOrWhiteSpace(name))
        {
            var namedHost = ResolveNamedHost(parentHost, name);
            if (namedHost is not null)
            {
                return namedHost;
            }
        }

        var type = hostType ?? GetCoordinateHostType(control) ?? typeof(Canvas);
        return EnumerateSelfAndAncestors(parentHost).OfType<FrameworkElement>().FirstOrDefault(x => type.IsAssignableFrom(x.GetType()));
    }

    private static FrameworkElement? ResolveNamedHost(DependencyObject source, string? hostName)
    {
        return EnumerateSelfAndAncestors(source)
            .OfType<FrameworkElement>()
            .FirstOrDefault(x => x.Name == hostName);
    }

    private static FrameworkElement? FindDescendantWithSlotDataContext(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement element && element.DataContext is ISlotComponent)
            {
                return element;
            }

            var descendant = FindDescendantWithSlotDataContext(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    private static IEnumerable<DependencyObject> EnumerateSelfAndAncestors(DependencyObject source)
    {
        yield return source;
        var current = VisualTreeHelper.GetParent(source);
        while (current is not null)
        {
            yield return current;
            current = VisualTreeHelper.GetParent(current);
        }
    }
}
