using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Media;
using Jalium.UI.Threading;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Attached behavior that measures a node card's slot controls and writes each one's position back into the model.
/// </summary>
/// <remarks>
/// <para>
/// This is where a slot's <see cref="ISlotComponent.Anchor"/> comes from. The template names the controls
/// that hold slots — one name per control in <see cref="SlotNamesProperty"/>, one per
/// <see cref="ItemsControl"/> in <see cref="SlotEnumeratorNamesProperty"/> — and the behavior finds them, reads
/// the slot each one is bound to from its <see cref="FrameworkElement.DataContext"/>, measures its centre and
/// writes the result. Nothing enumerates <c>node.Slots</c>: which slots a card shows is the card's business.
/// </para>
/// <para>
/// The behavior owns only the platform half — the visual-tree walk, the <c>TransformToVisual</c> transform, and the
/// UI-thread hand-off; which parts to measure, their order, duplicate suppression and the re-measure schedule belong
/// to <see cref="SlotLayoutPipelineCore"/>.
/// </para>
/// <para>
/// Positions are measured against <see cref="CoordinateHostNameProperty"/> (usually the surface canvas), because
/// the surface's own translation is part of where a slot lands on screen. Jalium's transform reports scroll space,
/// so the locator declares <see cref="SlotCoordinateSpace.ScrollSpace"/> and the pipeline subtracts
/// <see cref="CanvasLayout.ActualOffset"/>. Getting the host wrong is a silent, uniform offset bug — every port and
/// every link endpoint shifts together.
/// </para>
/// <para>
/// A reuse-mode <see cref="ItemsControl"/> hands its containers out lazily, so the enumerator branch reads
/// containers through <see cref="ItemContainerGenerator.ContainerFromIndex"/> and then walks down the visual tree
/// to the element that actually carries the slot; the slot itself never carries the control name, because it lives
/// inside the item template, out of the host's name scope.
/// </para>
/// </remarks>
public sealed class WorkflowSlotLayoutBehavior : DependencyObject
{
    private sealed class LayoutState
    {
        public SlotLayoutPipelineCore? Pipeline { get; set; }

        public INotifyPropertyChanged? PropertyChangedSource { get; set; }

        public PropertyChangedEventHandler? PropertyChangedHandler { get; set; }
    }

    /// <summary>The attached property that turns slot measuring on for a node view.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>The attached property listing the names of the controls that hold single slots, comma separated.</summary>
    public static readonly DependencyProperty SlotNamesProperty = DependencyProperty.RegisterAttached(
        "SlotNames",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    /// <summary>The attached property listing the names of the <see cref="ItemsControl"/>s that hold enumerated slots, comma separated.</summary>
    public static readonly DependencyProperty SlotEnumeratorNamesProperty = DependencyProperty.RegisterAttached(
        "SlotEnumeratorNames",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    /// <summary>The attached property naming the element that slot positions are measured against.</summary>
    public static readonly DependencyProperty CoordinateHostNameProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostName",
        typeof(string),
        typeof(WorkflowSlotLayoutBehavior),
        new PropertyMetadata(null, OnConfigurationChanged));

    /// <summary>The attached property giving the type of element that slot positions are measured against.</summary>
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

    /// <summary>Reads the <c>IsEnabled</c> attached property from <paramref name="element"/>.</summary>
    public static bool GetIsEnabled(DependencyObject element) => element.GetValue(IsEnabledProperty) is true;

    /// <summary>Sets the <c>IsEnabled</c> attached property on <paramref name="element"/>.</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Reads the <c>SlotNames</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetSlotNames(DependencyObject element) => (string?)element.GetValue(SlotNamesProperty);

    /// <summary>Sets the <c>SlotNames</c> attached property on <paramref name="element"/>.</summary>
    public static void SetSlotNames(DependencyObject element, string? value) => element.SetValue(SlotNamesProperty, value);

    /// <summary>Reads the <c>SlotEnumeratorNames</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetSlotEnumeratorNames(DependencyObject element) => (string?)element.GetValue(SlotEnumeratorNamesProperty);

    /// <summary>Sets the <c>SlotEnumeratorNames</c> attached property on <paramref name="element"/>.</summary>
    public static void SetSlotEnumeratorNames(DependencyObject element, string? value) => element.SetValue(SlotEnumeratorNamesProperty, value);

    /// <summary>Reads the <c>CoordinateHostName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetCoordinateHostName(DependencyObject element) => (string?)element.GetValue(CoordinateHostNameProperty);

    /// <summary>Sets the <c>CoordinateHostName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetCoordinateHostName(DependencyObject element, string? value) => element.SetValue(CoordinateHostNameProperty, value);

    /// <summary>Reads the <c>CoordinateHostType</c> attached property from <paramref name="element"/>.</summary>
    public static Type? GetCoordinateHostType(DependencyObject element) => (Type?)element.GetValue(CoordinateHostTypeProperty);

    /// <summary>Sets the <c>CoordinateHostType</c> attached property on <paramref name="element"/>.</summary>
    public static void SetCoordinateHostType(DependencyObject element, Type? value) => element.SetValue(CoordinateHostTypeProperty, value);

    /// <summary>Re-measures the slots of a node view after the canvas transform or scale changed.</summary>
    /// <remarks>
    /// A transform-only change leaves the stamp's model geometry and measured size untouched, so the layout trigger
    /// cannot see it; a zoom path calls this to force the pass.
    /// </remarks>
    public static void Refresh(FrameworkElement control) => RequestMeasure(control, SlotLayoutTrigger.Viewport);

    /// <summary>Re-measures the slots immediately, for callers that already ran the layout pass.</summary>
    /// <remarks>
    /// <para>
    /// A caller uses this after it changed the canvas transform, because the layout trigger cannot see a
    /// transform-only change. Two shapes answer that differently:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// The shipped template binds the card's size to <see cref="INodeComponent.Size"/>, and that getter
    /// collapses with <see cref="CanvasLayout.Scale"/>. So a zoom notch changes the view's measured size,
    /// the layout pass that already ran fired <see cref="FrameworkElement.SizeChanged"/> and the pipeline
    /// measured — this call would only recompute anchors that are already correct. It goes through the
    /// stamp-checked request instead: identical inputs are suppressed, and inputs that moved since the
    /// certified pass still flush synchronously inside this call.
    /// </item>
    /// <item>
    /// A template with a fixed design size (its view size does not track the model size) hides the zoom
    /// from the stamp, so it keeps the unconditional measure — the reason this method exists.
    /// </item>
    /// </list>
    /// </remarks>
    public static void SyncNow(FrameworkElement control)
    {
        if (control.GetValue(StateProperty) is not LayoutState { Pipeline: { } pipeline })
        {
            return;
        }

        var size = pipeline.Node.Size;
        var tracksModel = Math.Abs(control.ActualWidth - size.Width) <= 0.5d
                       && Math.Abs(control.ActualHeight - size.Height) <= 0.5d;
        if (tracksModel)
        {
            pipeline.RequestMeasure(SlotLayoutTrigger.Layout);
            return;
        }

        pipeline.Measure();
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        if (e.NewValue is true)
        {
            Attach(element);
            return;
        }

        Detach(element);
    }

    private static void OnConfigurationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || element.GetValue(StateProperty) is not LayoutState)
        {
            return;
        }

        // 配置换了就得换一条流水线：部件名集合在构造时固化成 WatchedPropertyNames。
        RebuildPipeline(element);
        RequestMeasure(element, SlotLayoutTrigger.Configuration);
    }

    private static void Attach(FrameworkElement control)
    {
        Detach(control);

        control.SetValue(StateProperty, new LayoutState());
        if (control.DataContext is INotifyPropertyChanged context)
        {
            s_owners.AddOrUpdate(context, control);
        }

        control.Loaded += OnLoaded;
        control.Unloaded += OnUnloaded;
        control.DataContextChanged += OnDataContextChanged;
        control.SizeChanged += OnSizeChanged;
        UpdatePropertyChangedSubscription(control);
        RebuildPipeline(control);
        RequestMeasure(control, SlotLayoutTrigger.Attachment);
    }

    private static void Detach(FrameworkElement control)
    {
        control.Loaded -= OnLoaded;
        control.Unloaded -= OnUnloaded;
        control.DataContextChanged -= OnDataContextChanged;
        control.SizeChanged -= OnSizeChanged;

        if (control.GetValue(StateProperty) is LayoutState state)
        {
            if (state.PropertyChangedSource is not null)
            {
                if (state.PropertyChangedHandler is not null)
                {
                    state.PropertyChangedSource.PropertyChanged -= state.PropertyChangedHandler;
                }

                RemoveOwner(state.PropertyChangedSource, control);
                state.PropertyChangedSource = null;
                state.PropertyChangedHandler = null;
            }

            state.Pipeline?.Stop();
            state.Pipeline = null;
        }

        control.ClearValue(StateProperty);
    }

    private static void RebuildPipeline(FrameworkElement control)
    {
        if (control.GetValue(StateProperty) is not LayoutState state)
        {
            return;
        }

        state.Pipeline?.Stop();
        state.Pipeline = null;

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
            new JaliumSlotPartLocator(control),
            new JaliumSlotMeasurementHost(control),
            configuration);
    }

    private static void RequestMeasure(FrameworkElement control, SlotLayoutTrigger trigger)
    {
        if (control.GetValue(StateProperty) is LayoutState { Pipeline: { } pipeline })
        {
            pipeline.RequestMeasure(trigger);
        }
    }

    private static void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement control)
        {
            UpdatePropertyChangedSubscription(control);
            RequestMeasure(control, SlotLayoutTrigger.Attachment);
        }
    }

    private static void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement control && control.GetValue(StateProperty) is LayoutState state)
        {
            // 卸载只丢排队工作，流水线留着：重载回来时同一份配置直接复用。
            state.Pipeline?.CancelPending();
        }
    }

    private static void OnDataContextChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement control)
        {
            return;
        }

        UpdatePropertyChangedSubscription(control);
        RebuildPipeline(control);
        RequestMeasure(control, SlotLayoutTrigger.Attachment);
    }

    private static void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // 缩放折叠每格都改节点 Size；Layout 触发先用指纹挡掉输入没变的节点，再在共享批次里同步落笔。
        if (sender is FrameworkElement control)
        {
            RequestMeasure(control, SlotLayoutTrigger.Layout);
        }
    }

    private static void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // ⚠ sender 是**模型**（谁变更谁是 sender），不是宿主控件 —— 宿主得从状态里拿。
        // 早先这里写成 `sender is FrameworkElement control`，于是每次都在第一行返回：
        // 节点移动后槽锚点从不重测，连线整条冻在拖动前的几何上。
        if (sender is not INotifyPropertyChanged model || !AttachmentOf(model, out var control, out var state))
        {
            return;
        }

        // 只看与插槽位置有关的属性名：标题、颜色这类变更不该重跑一遍测量。
        if (state.Pipeline is { } pipeline
            && (e.PropertyName is null || pipeline.WatchedPropertyNames.Contains(e.PropertyName)))
        {
            pipeline.RequestMeasure(SlotLayoutTrigger.Model);
        }
    }

    // 模型 → 它挂在哪张卡上。`PropertyChanged` 的 sender 是模型，所以这个回指是必需的。
    private static readonly ConditionalWeakTable<INotifyPropertyChanged, FrameworkElement> s_owners = new();

    private static bool AttachmentOf(INotifyPropertyChanged model, out FrameworkElement control, out LayoutState state)
    {
        if (s_owners.TryGetValue(model, out var owner)
            && owner.GetValue(StateProperty) is LayoutState found)
        {
            control = owner;
            state = found;
            return true;
        }

        control = null!;
        state = null!;
        return false;
    }

    private static void UpdatePropertyChangedSubscription(FrameworkElement control)
    {
        if (control.GetValue(StateProperty) is not LayoutState state)
        {
            return;
        }

        var source = control.DataContext as INotifyPropertyChanged;
        if (ReferenceEquals(source, state.PropertyChangedSource))
        {
            return;
        }

        if (state.PropertyChangedSource is not null)
        {
            if (state.PropertyChangedHandler is not null)
            {
                state.PropertyChangedSource.PropertyChanged -= state.PropertyChangedHandler;
            }

            RemoveOwner(state.PropertyChangedSource, control);
            state.PropertyChangedSource = null;
            state.PropertyChangedHandler = null;
        }

        if (source is not null)
        {
            state.PropertyChangedHandler = OnNodePropertyChanged;
            state.PropertyChangedSource = source;
            s_owners.AddOrUpdate(source, control);
            source.PropertyChanged += state.PropertyChangedHandler;
        }
    }

    // 池化卡片换绑 / 摘树时把旧模型的回指删掉；否则销毁的视图被模型强引用留住。
    // 只在表里仍指向这张卡时才删：同一模型可能已被另一张卡认领。
    private static void RemoveOwner(INotifyPropertyChanged model, FrameworkElement control)
    {
        if (s_owners.TryGetValue(model, out var owner) && ReferenceEquals(owner, control))
        {
            s_owners.Remove(model);
        }
    }

    // ── 平台层：可视树遍历与坐标转换 ────────────────────────────────────────

    private sealed class JaliumSlotPartLocator(FrameworkElement owner) : ISlotPartResolver
    {
        // TransformToVisual 到画布得到的是「world + ActualOffset」，所以由流水线减掉布局偏移。
        public SlotCoordinateSpace CoordinateSpace => SlotCoordinateSpace.ScrollSpace;

        public ISlotPart? FindNamedSlot(string name)
            => owner.FindName(name) is FrameworkElement element ? new JaliumSlotPart(owner, element) : null;

        public IReadOnlyList<ISlotPart> FindEnumeratedSlots(string name)
        {
            if (owner.FindName(name) is not ItemsControl itemsControl || itemsControl.Items.Count == 0)
            {
                return Array.Empty<ISlotPart>();
            }

            Panel? itemsHost = null;
            var hostResolved = false;
            var parts = new List<ISlotPart>(itemsControl.Items.Count);
            for (var i = 0; i < itemsControl.Items.Count; i++)
            {
                if (ResolveContainer(itemsControl, ref itemsHost, ref hostResolved, i) is not { } container)
                {
                    continue;
                }

                // 插槽自身不带控件名：它住在 item template 里，宿主名字作用域够不着，只能沿容器向下找。
                if (FindDescendantWithSlotDataContext(container) is { } slotView)
                {
                    parts.Add(new JaliumSlotPart(owner, slotView));
                }
            }

            return parts;
        }

        public object? ResolveCoordinateHost(string? hostName, Type? hostType)
        {
            if (!string.IsNullOrWhiteSpace(hostName) && ResolveNamedAncestor(owner, hostName!) is { } namedHost)
            {
                return namedHost;
            }

            var type = hostType ?? typeof(Canvas);
            if (type.IsInstanceOfType(owner))
            {
                return owner;
            }

            foreach (var ancestor in EnumerateVisualAncestors(owner))
            {
                if (ancestor is FrameworkElement element && type.IsInstanceOfType(element))
                {
                    return element;
                }
            }

            return null;
        }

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

                Panel? itemsHost = null;
                var hostResolved = false;
                for (var i = 0; i < items.Items.Count; i++)
                {
                    if (ResolveContainer(items, ref itemsHost, ref hostResolved, i) is not null)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        // 与 CountSlots 同一趟遍历，额外哈希已实现的元素身份：同一模型槽位换一批容器时数量不变，
        // 只有它能发现容器重建。无分配。
        public int? GetChildrenGeneration() => null;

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

                Panel? itemsHost = null;
                var hostResolved = false;
                for (var i = 0; i < items.Items.Count; i++)
                {
                    if (ResolveContainer(items, ref itemsHost, ref hostResolved, i) is { } container)
                    {
                        count++;
                        hash = unchecked(hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(container));
                    }
                }
            }

            slotCount = count;
            return hash;
        }

        // 已实现的容器按 item 序号取：生成器登过记的（虚拟化宿主）以它为准；未登记时退回 items host
        // 的可视子项。退回只在宿主把每一项都实现出来（子项数与 item 数相等）时才按位取 —— 窗口化的宿主
        // 子项数是另一套序号，错位会把锚点写到别的槽上，宁可留到下一趟。未实现的 item 得到 null，
        // 既不计数也不量测，等它实现出来后的那一趟再补。items host 只在第一次需要退回时才找（虚拟化宿主
        // 这一趟一条都退不到），所以常见路径不在每趟布局里分配一次可视树遍历。
        private static DependencyObject? ResolveContainer(
            ItemsControl itemsControl,
            ref Panel? itemsHost,
            ref bool hostResolved,
            int index)
        {
            if (itemsControl.ItemContainerGenerator?.ContainerFromIndex(index) is { } container)
            {
                return container;
            }

            if (!hostResolved)
            {
                itemsHost = FindItemsHost(itemsControl);
                hostResolved = true;
            }

            if (itemsHost is not null
                && itemsHost.Children.Count == itemsControl.Items.Count
                && index >= 0
                && index < itemsHost.Children.Count)
            {
                return itemsHost.Children[index];
            }

            return null;
        }

        // items host 是 ItemsControl 可视树下第一个 Panel —— 无模板时它直接挂在控件下（非虚拟化的
        // 回退 StackPanel 或 ItemsPanel 指定的 VirtualizingStackPanel），有模板时它挂在 ItemsPresenter 下。
        private static Panel? FindItemsHost(ItemsControl itemsControl)
        {
            Panel? firstPanel = null;
            foreach (var descendant in EnumerateVisualDescendants(itemsControl))
            {
                if (descendant is not Panel panel)
                {
                    continue;
                }

                if (panel.Children.Count == itemsControl.Items.Count)
                {
                    return panel;
                }

                firstPanel ??= panel;
            }

            return firstPanel;
        }
    }

    private sealed class JaliumSlotPart(FrameworkElement nodeView, FrameworkElement element) : ISlotPart, ISlotPartVisibility
    {
        public ISlotComponent? Slot => element.DataContext as ISlotComponent;

        public bool IsMeasured => element.ActualWidth > 0d && element.ActualHeight > 0d;

        public bool IsVisible => element.IsVisible;

        public SlotCenter? MeasureCenter(object? relativeTo)
        {
            var target = relativeTo as FrameworkElement ?? nodeView;

            // TransformToVisual composes the full chain (Viewbox scale + the node's CanvasTransform),
            // unlike TransformToAncestor, which returns only the element's origin. Transforming the
            // local CENTER is what keeps the anchor on the port when the card is scaled.
            var transform = element.TransformToVisual(target);
            if (transform is null)
            {
                return null;
            }

            var center = transform.Transform(new Point(element.ActualWidth / 2d, element.ActualHeight / 2d));
            return new SlotCenter(center.X, center.Y);
        }
    }

    private sealed class JaliumSlotMeasurementHost : ISlotMeasurementHost
    {
        // 批次（键是树）长期保存第一个视图送进来的 Post 委托。宿主若强引用视图，树活着视图就回收不了；
        // 这里只留弱引用和 UI 线程的 Dispatcher，视图销毁后 Post 仍能把批次送进队列。
        private readonly WeakReference<FrameworkElement> owner;
        private readonly Dispatcher dispatcher;

        public JaliumSlotMeasurementHost(FrameworkElement owner)
        {
            this.owner = new WeakReference<FrameworkElement>(owner);
            dispatcher = owner.Dispatcher;
        }

        private FrameworkElement? Owner => owner.TryGetTarget(out var target) ? target : null;

        public (double Width, double Height) ReadNodeSize()
            => Owner is { } element ? (element.ActualWidth, element.ActualHeight) : (0d, 0d);

        public Anchor ReadAnchor(ISlotComponent slot) => slot.Anchor;

        public void WriteAnchor(ISlotComponent slot, Anchor anchor) => slot.Anchor = anchor;

        public void InvalidateMeasure() => Owner?.InvalidateMeasure();

        public bool Post(Action flush)
        {
            if (dispatcher.HasShutdownStarted)
            {
                return false;
            }

            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    // 池化视图复用时，测量请求排在布局帧之前：TransformToVisual 会读到上一张卡
                    // 的 VisualBounds。量之前先强制一次布局，把当前 Canvas.Left/Top 落成实际位置。
                    if (Owner is { IsLoaded: true } owner)
                    {
                        try { owner.UpdateLayout(); } catch { }
                    }

                    flush();
                }));
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    // 按名字找宿主：只沿视觉树比 Name。名字作用域在这里帮不上忙 —— 节点视图住在 DataTemplate 里，
    // 而坐标宿主（表面的画布）在模板之外。
    private static FrameworkElement? ResolveNamedAncestor(FrameworkElement control, string hostName)
    {
        if (control.Name == hostName)
        {
            return control;
        }

        foreach (var ancestor in EnumerateVisualAncestors(control))
        {
            if (ancestor is FrameworkElement element && element.Name == hostName)
            {
                return element;
            }
        }

        return null;
    }

    private static FrameworkElement? FindDescendantWithSlotDataContext(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(parent, i) is not { } child)
            {
                continue;
            }

            if (child is FrameworkElement { DataContext: ISlotComponent } element)
            {
                return element;
            }

            if (FindDescendantWithSlotDataContext(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static IEnumerable<DependencyObject> EnumerateVisualAncestors(DependencyObject source)
    {
        var current = VisualTreeHelper.GetParent(source);
        while (current is not null)
        {
            yield return current;
            current = VisualTreeHelper.GetParent(current);
        }
    }

    private static IEnumerable<DependencyObject> EnumerateVisualDescendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (VisualTreeHelper.GetChild(root, i) is not { } child)
            {
                continue;
            }

            yield return child;
            foreach (var descendant in EnumerateVisualDescendants(child))
            {
                yield return descendant;
            }
        }
    }
}
