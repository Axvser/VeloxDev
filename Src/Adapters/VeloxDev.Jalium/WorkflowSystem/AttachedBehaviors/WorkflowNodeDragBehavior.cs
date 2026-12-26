using System;
using System.Collections.Generic;
using Jalium.UI;
using Jalium.UI.Controls;
using Jalium.UI.Input;
using Jalium.UI.Media;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using PlatformInput = Jalium.UI.Input;
using Wf = VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Attached behavior that turns a node view into a drag handle: a left-press followed by a move issues
/// <see cref="INodeComponent.MoveCommand"/> with the offset since the last move.
/// </summary>
/// <remarks>
/// <para>
/// Attach it to the element that should start a drag — usually a card's title bar rather than the whole card, so
/// that dragging a port does not also drag the node:
/// <c>behaviors:WorkflowNodeDragBehavior.IsEnabled="True"</c>.
/// </para>
/// <para>
/// The behavior does not decide where the node ends up: it measures against the coordinate host and hands the
/// delta to the model. The host is resolved by <see cref="CoordinateHostNameProperty"/> first and by
/// <see cref="CoordinateHostTypeProperty"/> (default <c>Canvas</c>) after that, walking up the visual tree.
/// </para>
/// </remarks>
public sealed class WorkflowNodeDragBehavior : DependencyObject
{
    private sealed class DragState
    {
        public bool IsDragging { get; set; }

        public Point LastPosition { get; set; }

        public FrameworkElement? CoordinateHost { get; set; }

        public NodeMoveGesture? Gesture { get; set; }
    }

    /// <summary>The attached property that turns node dragging on for an element.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>The attached property naming the element the drag is measured against.</summary>
    public static readonly DependencyProperty CoordinateHostNameProperty = DependencyProperty.RegisterAttached(
        "CoordinateHostName",
        typeof(string),
        typeof(WorkflowNodeDragBehavior),
        new PropertyMetadata(null));

    /// <summary>The attached property giving the type of element the drag is measured against.</summary>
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

    /// <summary>Reads the <c>IsEnabled</c> attached property from <paramref name="element"/>.</summary>
    public static bool GetIsEnabled(DependencyObject element) => element.GetValue(IsEnabledProperty) is true;

    /// <summary>Sets the <c>IsEnabled</c> attached property on <paramref name="element"/>.</summary>
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Reads the <c>CoordinateHostName</c> attached property from <paramref name="element"/>.</summary>
    public static string? GetCoordinateHostName(DependencyObject element) => (string?)element.GetValue(CoordinateHostNameProperty);

    /// <summary>Sets the <c>CoordinateHostName</c> attached property on <paramref name="element"/>.</summary>
    public static void SetCoordinateHostName(DependencyObject element, string? value) => element.SetValue(CoordinateHostNameProperty, value);

    /// <summary>Reads the <c>CoordinateHostType</c> attached property from <paramref name="element"/>.</summary>
    public static Type? GetCoordinateHostType(DependencyObject element) => (Type?)element.GetValue(CoordinateHostTypeProperty);

    /// <summary>Sets the <c>CoordinateHostType</c> attached property on <paramref name="element"/>.</summary>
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
        // 按下订**隧道相**：这一笔只有组件自己路由得到（见 OnMouseDown），而左键专用的那一个是从隧道
        // 相翻译出来的 Direct 事件、args 是另建的一份 —— 用它就没法和按下源对「是不是同一笔」。
        element.PreviewMouseDown += OnMouseDown;
        element.PreviewMouseMove += OnMouseMove;
        element.PreviewMouseLeftButtonUp += OnMouseUp;
        element.LostMouseCapture += OnLostMouseCapture;
    }

    private static void Detach(UIElement element)
    {
        if (element.GetValue(StateProperty) is DragState state)
        {
            var gesture = state.Gesture;
            state.Gesture = null;
            gesture?.Commit();
        }
        element.PreviewMouseDown -= OnMouseDown;
        element.PreviewMouseMove -= OnMouseMove;
        element.PreviewMouseLeftButtonUp -= OnMouseUp;
        element.LostMouseCapture -= OnLostMouseCapture;
        element.ClearValue(StateProperty);
    }

    private static void OnMouseDown(object? sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement control || control.GetValue(StateProperty) is not DragState state)
        {
            return;
        }

        if (e.ChangedButton != PlatformInput.MouseButton.Left)
        {
            return;
        }

        var node = ResolveNode(control);
        if (node is null)
        {
            return;
        }

        // 这一笔由节点自己交给表面路由 —— 宿主上收不到按下，句柄只有这里取得到。订阅者在节点自己的
        // InputRelay 上置 PreventDefault，就是「这一次别拖」；不读它，节点上任何按住拖的定制都会和
        // 拖动抢同一串指针事件。
        if (WorkflowSurfaceBehavior.RouteComponentPress(control, node, e)?.PreventDefault == true)
        {
            return;
        }

        state.CoordinateHost = ResolveCoordinateHost(control);
        if (state.CoordinateHost is null)
        {
            return;
        }

        state.Gesture = NodeMoveGesture.Begin(node);
        state.IsDragging = true;
        state.LastPosition = e.GetPosition(state.CoordinateHost);
        control.CaptureMouse();
        e.Handled = true;
    }

    private static void OnMouseMove(object? sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement control
            || control.GetValue(StateProperty) is not DragState state
            || !state.IsDragging
            || state.CoordinateHost is null)
        {
            return;
        }

        var node = ResolveNode(control);
        if (node is null)
        {
            return;
        }

        var current = e.GetPosition(state.CoordinateHost);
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

    private static void OnMouseUp(object? sender, MouseButtonEventArgs e)
    {
        if (sender is not UIElement element || element.GetValue(StateProperty) is not DragState state || !state.IsDragging)
        {
            return;
        }

        state.IsDragging = false;
        state.CoordinateHost = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        element.ReleaseMouseCapture();
        gesture?.Commit();
        e.Handled = true;
    }

    private static void OnLostMouseCapture(object? sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || element.GetValue(StateProperty) is not DragState state)
        {
            return;
        }

        state.IsDragging = false;
        state.CoordinateHost = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        gesture?.Commit();
    }

    private static FrameworkElement? ResolveCoordinateHost(FrameworkElement control)
    {
        var hostName = GetCoordinateHostName(control);
        if (!string.IsNullOrWhiteSpace(hostName))
        {
            var namedHost = ResolveNamedHost(control, hostName!);
            if (namedHost is not null)
            {
                return namedHost;
            }
        }

        var hostType = GetCoordinateHostType(control) ?? typeof(Canvas);
        foreach (var ancestor in EnumerateVisualAncestors(control))
        {
            if (ancestor is FrameworkElement element && hostType.IsInstanceOfType(element))
            {
                return element;
            }
        }

        return null;
    }

    // 按名字找宿主：先看自己，再沿视觉树向上比 Name。
    // 不查名字作用域 —— 节点视图住在 DataTemplate 里，模板内的元素不在表面的作用域内。
    private static FrameworkElement? ResolveNamedHost(FrameworkElement control, string hostName)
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

    private static INodeComponent? ResolveNode(FrameworkElement control)
    {
        if (control.DataContext is INodeComponent node)
        {
            return node;
        }

        foreach (var ancestor in EnumerateVisualAncestors(control))
        {
            if (ancestor is FrameworkElement element && element.DataContext is INodeComponent resolved)
            {
                return resolved;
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
}
