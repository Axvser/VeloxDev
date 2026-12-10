using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using PlatformInput = System.Windows.Forms;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

// 平台输入到标准输入的唯一翻译点：键码、修饰键、鼠标键在这里换名字，租借与路由也在这里。
internal static class WinFormsInputMapper
{
    public static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, PlatformInput.Keys modifiers)
    {
        var args = WfInput.PointerEventPool.RentMoved(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.MouseButtons button, int clickCount, PlatformInput.Keys modifiers)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.MouseButtons button, int clickCount, PlatformInput.Keys modifiers)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        double deltaX, double deltaY, PlatformInput.Keys modifiers)
    {
        var args = WfInput.PointerEventPool.RentWheel(
            horizontal, vertical, layer, ToModifiers(modifiers), source, target, deltaX, deltaY);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Exited(Wf.WorkflowInput input, object? source)
    {
        var args = WfInput.PointerEventPool.RentExited(0d, 0d, 0, WfInput.InputModifiers.None, source, null);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, PlatformInput.Keys key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target, PlatformInput.Keys modifiers)
    {
        var args = WfInput.KeyEventPool.RentKeyDown(
            ToKey(key), rawKeyCode, ToModifiers(modifiers), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, PlatformInput.Keys key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target, PlatformInput.Keys modifiers)
    {
        var args = WfInput.KeyEventPool.RentKeyUp(
            ToKey(key), rawKeyCode, ToModifiers(modifiers), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    private static WfInput.InputModifiers ToModifiers(PlatformInput.Keys keys)
    {
        var modifiers = WfInput.InputModifiers.None;
        if ((keys & PlatformInput.Keys.Alt) != 0) modifiers |= WfInput.InputModifiers.Alt;
        if ((keys & PlatformInput.Keys.Control) != 0) modifiers |= WfInput.InputModifiers.Control;
        if ((keys & PlatformInput.Keys.Shift) != 0) modifiers |= WfInput.InputModifiers.Shift;
        return modifiers;
    }

    private static WfInput.MouseButton ToButton(PlatformInput.MouseButtons button) => button switch
    {
        PlatformInput.MouseButtons.Left => WfInput.MouseButton.Left,
        PlatformInput.MouseButtons.Right => WfInput.MouseButton.Right,
        PlatformInput.MouseButtons.Middle => WfInput.MouseButton.Middle,
        PlatformInput.MouseButtons.XButton1 => WfInput.MouseButton.XButton1,
        PlatformInput.MouseButtons.XButton2 => WfInput.MouseButton.XButton2,
        _ => WfInput.MouseButton.None,
    };

    private static WfInput.InputKey ToKey(PlatformInput.Keys key)
    {
        if (key >= PlatformInput.Keys.A && key <= PlatformInput.Keys.Z)
            return WfInput.InputKey.A + ((int)key - (int)PlatformInput.Keys.A);
        if (key >= PlatformInput.Keys.D0 && key <= PlatformInput.Keys.D9)
            return WfInput.InputKey.D0 + ((int)key - (int)PlatformInput.Keys.D0);
        if (key >= PlatformInput.Keys.F1 && key <= PlatformInput.Keys.F12)
            return WfInput.InputKey.F1 + ((int)key - (int)PlatformInput.Keys.F1);

        return key switch
        {
            PlatformInput.Keys.None => WfInput.InputKey.None,
            PlatformInput.Keys.Tab => WfInput.InputKey.Tab,
            PlatformInput.Keys.Enter => WfInput.InputKey.Enter,
            PlatformInput.Keys.Escape => WfInput.InputKey.Escape,
            PlatformInput.Keys.Space => WfInput.InputKey.Space,
            PlatformInput.Keys.PageUp => WfInput.InputKey.PageUp,
            PlatformInput.Keys.PageDown => WfInput.InputKey.PageDown,
            PlatformInput.Keys.End => WfInput.InputKey.End,
            PlatformInput.Keys.Home => WfInput.InputKey.Home,
            PlatformInput.Keys.Left => WfInput.InputKey.Left,
            PlatformInput.Keys.Up => WfInput.InputKey.Up,
            PlatformInput.Keys.Right => WfInput.InputKey.Right,
            PlatformInput.Keys.Down => WfInput.InputKey.Down,
            PlatformInput.Keys.Insert => WfInput.InputKey.Insert,
            PlatformInput.Keys.Delete => WfInput.InputKey.Delete,
            _ => WfInput.InputKey.Unknown,
        };
    }
}
