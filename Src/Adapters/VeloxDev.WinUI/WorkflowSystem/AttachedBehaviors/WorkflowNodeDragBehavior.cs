using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

public sealed class WorkflowNodeDragBehavior : DependencyObject
{
    private sealed class DragState
    {
        public bool IsDragging { get; set; }
        public Windows.Foundation.Point LastPosition { get; set; }
        public FrameworkElement? CoordinateHost { get; set; }
        // 按下时解析一次：每次 PointerMoved 再沿可视树找节点会分配迭代器与 OfType，拖动热路径上没必要。
        public INodeComponent? Node { get; set; }
        public NodeMoveGesture? Gesture { get; set; }
    }

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static readonly DependencyProperty CoordinateHostNameProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostName",
        typeof(string),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty CoordinateHostTypeProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostType",
        typeof(Type),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(null));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(DragState),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static string? GetCoordinateHostName(DependencyObject element) => element.GetValue(CoordinateHostNameProperty) as string;

    public static void SetCoordinateHostName(DependencyObject element, string? value) => element.SetValue(CoordinateHostNameProperty, value);

    public static Type? GetCoordinateHostType(DependencyObject element) => element.GetValue(CoordinateHostTypeProperty) as Type;

    public static void SetCoordinateHostType(DependencyObject element, Type? value) => element.SetValue(CoordinateHostTypeProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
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

    private static void Attach(UIElement element)
    {
        Detach(element);
        element.SetValue(StateProperty, new DragState());
        element.PointerPressed += OnPointerPressed;
        element.PointerMoved += OnPointerMoved;
        element.PointerReleased += OnPointerReleased;
        element.PointerCaptureLost += OnPointerCaptureLost;
    }

    private static void Detach(UIElement element)
    {
        if (element.GetValue(StateProperty) is DragState state)
        {
            var gesture = state.Gesture;
            state.Gesture = null;
            gesture?.Commit();
        }
        element.PointerPressed -= OnPointerPressed;
        element.PointerMoved -= OnPointerMoved;
        element.PointerReleased -= OnPointerReleased;
        element.PointerCaptureLost -= OnPointerCaptureLost;
        element.ClearValue(StateProperty);
    }

    private static void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement control || control.GetValue(StateProperty) is not DragState state)
        {
            return;
        }

        var point = e.GetCurrentPoint(control);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 卡片里也有按钮、文本框、下拉框和滑块：它们自己要吃这一笔（按钮的 Click、文本的选择/编辑、
        // 下拉的展开）。WinUI 的指针事件先到子元素、再冒泡到这里，若这里无条件 CapturePointer 并置
        // Handled，子控件就再也收不到 Release，Compile/Run 这类按钮因此像“点了没反应”。
        if (IsInteractiveSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var node = ResolveNode(control);
        if (node is null)
        {
            return;
        }

        // 这一笔由表面路由 —— 这家没有隧道相，组件比表面先跑，句柄只有这里取得到。订阅者在节点自己的
        // InputRelay 上置 PreventDefault 就是「这一次别拖」；不读它，节点上任何按住拖的定制都会和拖动
        // 抢同一串指针事件。
        if (WorkflowSurfaceBehavior.RouteComponentPress(control, node, e)?.PreventDefault == true)
        {
            return;
        }

        state.CoordinateHost = ResolveCoordinateHost(control);
        if (state.CoordinateHost is null)
        {
            return;
        }

        state.LastPosition = e.GetCurrentPoint(state.CoordinateHost).Position;
        state.Node = node;
        state.Gesture = NodeMoveGesture.Begin(node);
        state.IsDragging = true;
        control.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    // 只拦真正要输入的控件；卡面、标题、脚本外框仍可从任意位置拖动。
    private static bool IsInteractiveSource(DependencyObject? source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase or TextBox or RichEditBox or PasswordBox
                or ComboBox or ToggleSwitch or RangeBase)
            {
                return true;
            }
        }

        return false;
    }

    private static void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement control || control.GetValue(StateProperty) is not DragState state || !state.IsDragging || state.CoordinateHost is null)
        {
            return;
        }

        var node = state.Node ??= ResolveNode(control);
        if (node is null)
        {
            return;
        }

        var current = e.GetCurrentPoint(state.CoordinateHost).Position;
        var dx = current.X - state.LastPosition.X;
        var dy = current.Y - state.LastPosition.Y;
        if (node.GetHelper() is INodeDeltaMove delta)
        {
            delta.MoveBy(dx, dy);
        }
        else
        {
            node.MoveCommand.Execute(new Offset(dx, dy));
        }

        state.LastPosition = current;
        e.Handled = true;
    }

    private static void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement element || element.GetValue(StateProperty) is not DragState state || !state.IsDragging)
        {
            return;
        }

        state.IsDragging = false;
        state.CoordinateHost = null;
        state.Node = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        element.ReleasePointerCapture(e.Pointer);
        gesture?.Commit();
        e.Handled = true;
    }

    private static void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not DependencyObject source || source.GetValue(StateProperty) is not DragState state)
        {
            return;
        }

        state.IsDragging = false;
        state.CoordinateHost = null;
        state.Node = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        gesture?.Commit();
    }

    private static FrameworkElement? ResolveCoordinateHost(FrameworkElement control)
    {
        var hostName = GetCoordinateHostName(control);
        if (!string.IsNullOrWhiteSpace(hostName))
        {
            var namedHost = ResolveNamedHost(control, hostName);
            if (namedHost is not null)
            {
                return namedHost;
            }
        }

        var hostType = GetCoordinateHostType(control) ?? typeof(Canvas);
        return EnumerateVisualAncestors(control).OfType<FrameworkElement>().FirstOrDefault(x => hostType.IsAssignableFrom(x.GetType()));
    }

    private static FrameworkElement? ResolveNamedHost(DependencyObject source, string hostName)
    {
        foreach (var candidate in EnumerateSelfAndAncestors(source).OfType<FrameworkElement>())
        {
            if (candidate.Name == hostName)
            {
                return candidate;
            }
        }

        return null;
    }

    private static INodeComponent? ResolveNode(DependencyObject source)
    {
        foreach (var candidate in EnumerateSelfAndAncestors(source).OfType<FrameworkElement>())
        {
            if (candidate.DataContext is INodeComponent node)
            {
                return node;
            }
        }

        return null;
    }

    private static IEnumerable<DependencyObject> EnumerateSelfAndAncestors(DependencyObject source)
    {
        yield return source;
        foreach (var ancestor in EnumerateVisualAncestors(source))
        {
            yield return ancestor;
        }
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
}
