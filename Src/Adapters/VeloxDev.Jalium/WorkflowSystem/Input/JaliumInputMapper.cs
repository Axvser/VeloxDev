using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using PlatformInput = Jalium.UI.Input;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

// 平台输入到标准输入的唯一翻译点：键码、修饰键、鼠标键在这里换名字，租借与路由也在这里。
internal static class JaliumInputMapper
{
    public static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, PlatformInput.ModifierKeys modifiers)
    {
        var args = WfInput.PointerEventPool.RentMoved(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.MouseButton button, int clickCount, PlatformInput.ModifierKeys modifiers)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.MouseButton button, int clickCount, PlatformInput.ModifierKeys modifiers)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, double deltaY, PlatformInput.ModifierKeys modifiers)
    {
        var args = WfInput.PointerEventPool.RentWheel(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, 0d, deltaY);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Exited(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.PointerEventPool.RentExited(
            horizontal, vertical, layer, WfInput.InputModifiers.None, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, PlatformInput.Key key, int rawKeyCode, bool isRepeat,
        PlatformInput.ModifierKeys modifiers, object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyDown(
            ToKey(key), rawKeyCode, ToModifiers(modifiers), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, PlatformInput.Key key, int rawKeyCode, bool isRepeat,
        PlatformInput.ModifierKeys modifiers, object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyUp(
            ToKey(key), rawKeyCode, ToModifiers(modifiers), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    private static WfInput.MouseButton ToButton(PlatformInput.MouseButton button) => button switch
    {
        PlatformInput.MouseButton.Left => WfInput.MouseButton.Left,
        PlatformInput.MouseButton.Right => WfInput.MouseButton.Right,
        PlatformInput.MouseButton.Middle => WfInput.MouseButton.Middle,
        PlatformInput.MouseButton.XButton1 => WfInput.MouseButton.XButton1,
        PlatformInput.MouseButton.XButton2 => WfInput.MouseButton.XButton2,
        _ => WfInput.MouseButton.None,
    };

    private static WfInput.InputModifiers ToModifiers(PlatformInput.ModifierKeys keys)
    {
        // Bit tests, not Enum.HasFlag: HasFlag boxes both the receiver and the argument on every call, and this
        // runs on each routed pointer move. ModifierKeys is [Flags], so the two forms are value-identical.
        var modifiers = WfInput.InputModifiers.None;
        if ((keys & PlatformInput.ModifierKeys.Alt) != 0) modifiers |= WfInput.InputModifiers.Alt;
        if ((keys & PlatformInput.ModifierKeys.Control) != 0) modifiers |= WfInput.InputModifiers.Control;
        if ((keys & PlatformInput.ModifierKeys.Shift) != 0) modifiers |= WfInput.InputModifiers.Shift;
        if ((keys & PlatformInput.ModifierKeys.Windows) != 0) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;
    }

    // 键按字母/数字/功能键三段连续区间做算术映射（两边枚举的这几段都是连续的），其余逐个点名，没点到的报 Unknown。
    private static WfInput.InputKey ToKey(PlatformInput.Key key)
    {
        if (key >= PlatformInput.Key.A && key <= PlatformInput.Key.Z) return WfInput.InputKey.A + (key - PlatformInput.Key.A);
        if (key >= PlatformInput.Key.D0 && key <= PlatformInput.Key.D9) return WfInput.InputKey.D0 + (key - PlatformInput.Key.D0);
        if (key >= PlatformInput.Key.F1 && key <= PlatformInput.Key.F12) return WfInput.InputKey.F1 + (key - PlatformInput.Key.F1);

        return key switch
        {
            PlatformInput.Key.None => WfInput.InputKey.None,
            PlatformInput.Key.Cancel => WfInput.InputKey.Cancel,
            PlatformInput.Key.Back => WfInput.InputKey.Back,
            PlatformInput.Key.Tab => WfInput.InputKey.Tab,
            PlatformInput.Key.Enter => WfInput.InputKey.Enter,
            PlatformInput.Key.Escape => WfInput.InputKey.Escape,
            PlatformInput.Key.Space => WfInput.InputKey.Space,
            PlatformInput.Key.PageUp => WfInput.InputKey.PageUp,
            PlatformInput.Key.PageDown => WfInput.InputKey.PageDown,
            PlatformInput.Key.End => WfInput.InputKey.End,
            PlatformInput.Key.Home => WfInput.InputKey.Home,
            PlatformInput.Key.Left => WfInput.InputKey.Left,
            PlatformInput.Key.Up => WfInput.InputKey.Up,
            PlatformInput.Key.Right => WfInput.InputKey.Right,
            PlatformInput.Key.Down => WfInput.InputKey.Down,
            PlatformInput.Key.Insert => WfInput.InputKey.Insert,
            PlatformInput.Key.Delete => WfInput.InputKey.Delete,
            // 修饰键也要点名：宿主想跟踪「Shift 现在按没按住」只能听它自己的按下与抬起，`Modifiers` 说的是
            // 「按别的键时谁被按着」。这几个值都在上面三段算术区间之外（反射 Jalium 实测：70、71、116–121，
            // 而 A–Z 是 44–69、D0–D9 是 34–43、F1–F12 是 90–101），不会被那三条 if 抢走。
            PlatformInput.Key.LeftShift => WfInput.InputKey.LeftShift,
            PlatformInput.Key.RightShift => WfInput.InputKey.RightShift,
            PlatformInput.Key.LeftCtrl => WfInput.InputKey.LeftCtrl,
            PlatformInput.Key.RightCtrl => WfInput.InputKey.RightCtrl,
            PlatformInput.Key.LeftAlt => WfInput.InputKey.LeftAlt,
            PlatformInput.Key.RightAlt => WfInput.InputKey.RightAlt,
            PlatformInput.Key.LWin => WfInput.InputKey.LWin,
            PlatformInput.Key.RWin => WfInput.InputKey.RWin,
            _ => WfInput.InputKey.Unknown,
        };
    }
}
