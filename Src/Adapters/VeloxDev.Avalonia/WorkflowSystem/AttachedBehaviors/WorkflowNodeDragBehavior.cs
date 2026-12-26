using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using PlatformInput = Avalonia.Input;
using Wf = VeloxDev.WorkflowSystem;
using Avalonia.VisualTree;
using System;
using System.Linq;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

public sealed class WorkflowNodeDragBehavior : AvaloniaObject
{
    private sealed class DragState
    {
        public bool IsDragging { get; set; }
        public Point LastPosition { get; set; }
        public Control? CoordinateHost { get; set; }
        public NodeMoveGesture? Gesture { get; set; }
    }

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<WorkflowNodeDragBehavior, InputElement, bool>("IsEnabled");

    public static readonly AttachedProperty<string?> CoordinateHostNameProperty =
        AvaloniaProperty.RegisterAttached<WorkflowNodeDragBehavior, InputElement, string?>("CoordinateHostName");

    public static readonly AttachedProperty<Type?> CoordinateHostTypeProperty =
        AvaloniaProperty.RegisterAttached<WorkflowNodeDragBehavior, InputElement, Type?>("CoordinateHostType");

    private static readonly AttachedProperty<DragState?> StateProperty =
        AvaloniaProperty.RegisterAttached<WorkflowNodeDragBehavior, InputElement, DragState?>("State");

    static WorkflowNodeDragBehavior()
    {
        IsEnabledProperty.Changed.AddClassHandler<InputElement>(OnIsEnabledChanged);
    }

    public static bool GetIsEnabled(AvaloniaObject element) => element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(AvaloniaObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static string? GetCoordinateHostName(AvaloniaObject element) => element.GetValue(CoordinateHostNameProperty);

    public static void SetCoordinateHostName(AvaloniaObject element, string? value) => element.SetValue(CoordinateHostNameProperty, value);

    public static Type? GetCoordinateHostType(AvaloniaObject element) => element.GetValue(CoordinateHostTypeProperty);

    public static void SetCoordinateHostType(AvaloniaObject element, Type? value) => element.SetValue(CoordinateHostTypeProperty, value);

    private static void OnIsEnabledChanged(InputElement element, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Attach(element);
            return;
        }

        Detach(element);
    }

    private static void Attach(InputElement element)
    {
        Detach(element);

        element.SetValue(StateProperty, new DragState());
        element.PointerPressed += OnPointerPressed;
        element.PointerMoved += OnPointerMoved;
        element.PointerReleased += OnPointerReleased;
        element.PointerCaptureLost += OnPointerCaptureLost;
    }

    private static void Detach(InputElement element)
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

    private static void OnPointerPressed(object? sender, PlatformInput.PointerPressedEventArgs e)
    {
        if (sender is not Control control || control.GetValue(StateProperty) is not DragState state)
            return;

        var pointer = e.GetCurrentPoint(control);
        if (!pointer.Properties.IsLeftButtonPressed)
            return;

        state.CoordinateHost = ResolveCoordinateHost(control);
        if (state.CoordinateHost is null)
            return;

        var position = e.GetPosition(state.CoordinateHost);

        // 这一笔按下已经由表面在隧道相里路由过 —— 它比这里更早，句柄就存在表面里。订阅者在节点自己的
        // InputRelay 上置 PreventDefault，就是「这一次别拖」；不读它，节点上任何按住拖的定制都会和
        // 拖动抢同一串指针事件。
        if (WorkflowSurfaceBehavior.GetPressHandle(control)?.PreventDefault == true)
            return;

        var node = ResolveNode(control);
        state.Gesture = NodeMoveGesture.Begin(node);
        state.IsDragging = true;
        state.LastPosition = position;
        e.Pointer.Capture(control);
        e.Handled = true;
    }

    private static void OnPointerMoved(object? sender, PlatformInput.PointerEventArgs e)
    {
        if (sender is not Control control || control.GetValue(StateProperty) is not DragState state || !state.IsDragging || state.CoordinateHost is null)
            return;

        var node = ResolveNode(control);
        if (node is null)
            return;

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

    private static void OnPointerReleased(object? sender, PlatformInput.PointerReleasedEventArgs e)
    {
        if (sender is not InputElement element || element.GetValue(StateProperty) is not DragState state || !state.IsDragging)
            return;

        state.IsDragging = false;
        state.CoordinateHost = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        e.Pointer.Capture(null);
        gesture?.Commit();
        e.Handled = true;
    }

    private static void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (sender is not InputElement element || element.GetValue(StateProperty) is not DragState state)
            return;

        state.IsDragging = false;
        state.CoordinateHost = null;
        var gesture = state.Gesture;
        state.Gesture = null;
        gesture?.Commit();
    }

    private static Control? ResolveCoordinateHost(Control control)
    {
        var hostName = GetCoordinateHostName(control);
        if (!string.IsNullOrWhiteSpace(hostName))
        {
            var namedHost = ResolveNamedHost(control, hostName);
            if (namedHost is not null)
                return namedHost;
        }

        var hostType = GetCoordinateHostType(control) ?? typeof(Canvas);
        return control.GetVisualAncestors()
            .OfType<Control>()
            .FirstOrDefault(x => hostType.IsAssignableFrom(x.GetType()));
    }

    private static Control? ResolveNamedHost(Control control, string? hostName)
    {
        if (hostName is null)
            return null;

        if (control.Name == hostName)
            return control;

        return control.GetVisualAncestors()
            .OfType<Control>()
            .FirstOrDefault(x => x.Name == hostName);
    }

    private static INodeComponent? ResolveNode(Control control)
    {
        if (control.DataContext is INodeComponent node)
            return node;

        return control.GetVisualAncestors()
            .OfType<StyledElement>()
            .Select(static x => x.DataContext)
            .OfType<INodeComponent>()
            .FirstOrDefault();
    }
}
