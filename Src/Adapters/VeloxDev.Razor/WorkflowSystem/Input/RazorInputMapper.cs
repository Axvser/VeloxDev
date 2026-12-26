using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using PlatformInput = Microsoft.AspNetCore.Components.Web;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

// 浏览器输入到标准输入的唯一翻译点：键名、修饰位、鼠标键在这里换名字，租借与路由也在这里。
internal static class RazorInputMapper
{
    public static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        bool ctrl, bool shift, bool alt, bool meta)
        => Moved(input, horizontal, vertical, layer, source, target,
            ModifiersOf(ctrl, shift, alt, meta));

    internal static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, int modifiers)
        => Moved(input, horizontal, vertical, layer, source, target, (WfInput.InputModifiers)modifiers);

    internal static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentMoved(
            horizontal, vertical, layer, modifiers, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Entered(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        bool ctrl, bool shift, bool alt, bool meta)
        => Entered(input, horizontal, vertical, layer, source, target,
            ModifiersOf(ctrl, shift, alt, meta));

    internal static Wf.WorkflowEventHandle Entered(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, int modifiers)
        => Entered(input, horizontal, vertical, layer, source, target, (WfInput.InputModifiers)modifiers);

    internal static Wf.WorkflowEventHandle Entered(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentEntered(
            horizontal, vertical, layer, modifiers, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Exited(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        bool ctrl, bool shift, bool alt, bool meta)
        => Exited(input, horizontal, vertical, layer, source, target,
            ModifiersOf(ctrl, shift, alt, meta));

    internal static Wf.WorkflowEventHandle Exited(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, int modifiers)
        => Exited(input, horizontal, vertical, layer, source, target, (WfInput.InputModifiers)modifiers);

    internal static Wf.WorkflowEventHandle Exited(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentExited(
            horizontal, vertical, layer, modifiers, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount,
        bool ctrl, bool shift, bool alt, bool meta)
        => Pressed(input, horizontal, vertical, layer, source, target, button, clickCount,
            ModifiersOf(ctrl, shift, alt, meta));

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount, int modifiers)
        => Pressed(input, horizontal, vertical, layer, source, target, button, clickCount,
            (WfInput.InputModifiers)modifiers);

    private static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, modifiers, source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    internal static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        WfInput.MouseButton button, int clickCount, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, modifiers, source, target, button, clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount,
        bool ctrl, bool shift, bool alt, bool meta)
        => Released(input, horizontal, vertical, layer, source, target, button, clickCount,
            ModifiersOf(ctrl, shift, alt, meta));

    private static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, modifiers, source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    internal static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        int button, int clickCount, int modifiers)
        => Released(input, horizontal, vertical, layer, source, target, ToButton(button), clickCount,
            (WfInput.InputModifiers)modifiers);

    internal static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        WfInput.MouseButton button, int clickCount, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, modifiers, source, target, button, clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        double deltaX, double deltaY,
        bool ctrl, bool shift, bool alt, bool meta)
        => Wheel(input, horizontal, vertical, layer, source, target, deltaX, deltaY,
            ModifiersOf(ctrl, shift, alt, meta));

    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        double deltaX, double deltaY, int modifiers)
        => Wheel(input, horizontal, vertical, layer, source, target, deltaX, deltaY,
            (WfInput.InputModifiers)modifiers);

    internal static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        double deltaX, double deltaY, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.PointerEventPool.RentWheel(
            horizontal, vertical, layer, modifiers, source, target, deltaX, deltaY);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, string key, string code, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target,
        bool ctrl, bool shift, bool alt, bool meta)
        => KeyDown(input, key, code, isRepeat, source, target,
            ModifiersOf(ctrl, shift, alt, meta));

    internal static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, string key, string code, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.KeyEventPool.RentKeyDown(
            ToKey(key, code), RawKeyCode(key), modifiers, isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, string key, string code, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target,
        bool ctrl, bool shift, bool alt, bool meta)
        => KeyUp(input, key, code, isRepeat, source, target,
            ModifiersOf(ctrl, shift, alt, meta));

    internal static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, string key, string code, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target, WfInput.InputModifiers modifiers)
    {
        var args = WfInput.KeyEventPool.RentKeyUp(
            ToKey(key, code), RawKeyCode(key), modifiers, isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static bool IsRightButton(WfInput.MouseButton button) => button == WfInput.MouseButton.Right;

    // 浏览器把按键身份报成字符串（KeyboardEvent.key），没有数字虚拟键码可交；可打印键带回它的字符码，
    // 其余留 0 —— RawKeyCode 只服务于诊断与 Unknown 键，本家给不出更多。
    private static int RawKeyCode(string key) => key.Length == 1 ? key[0] : 0;

    // 浏览器那四个标志位对到 Core 的修饰位：Alt=1 Ctrl=2 Shift=4 Meta=8。
    internal static WfInput.InputModifiers ModifiersOf(bool ctrl, bool shift, bool alt, bool meta)
    {
        var modifiers = WfInput.InputModifiers.None;
        if (alt) modifiers |= WfInput.InputModifiers.Alt;
        if (ctrl) modifiers |= WfInput.InputModifiers.Control;
        if (shift) modifiers |= WfInput.InputModifiers.Shift;
        if (meta) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;
    }

    // 浏览器给的是键名（KeyboardEvent.key）：字母数字直接认，其余逐个点名，没点到的报 Unknown。
    // 修饰键要看**物理键**（KeyboardEvent.code）：`key` 只说 "Shift"，分不出左右。
    private static WfInput.InputKey ToKey(string key, string code)
    {
        if (key.Length == 1)
        {
            var c = key[0];
            if (c >= 'a' && c <= 'z') return WfInput.InputKey.A + (c - 'a');
            if (c >= 'A' && c <= 'Z') return WfInput.InputKey.A + (c - 'A');
            if (c >= '0' && c <= '9') return WfInput.InputKey.D0 + (c - '0');
            if (c == ' ') return WfInput.InputKey.Space;
        }

        if (key.Length is 2 or 3 && key[0] == 'F' && int.TryParse(key.AsSpan(1), out var fn) && fn is >= 1 and <= 12)
        {
            return WfInput.InputKey.F1 + (fn - 1);
        }

        // 修饰键逐个点名（它们在 Core 三个算术区间之外）。
        switch (code)
        {
            case "ShiftLeft": return WfInput.InputKey.LeftShift;
            case "ShiftRight": return WfInput.InputKey.RightShift;
            case "ControlLeft": return WfInput.InputKey.LeftCtrl;
            case "ControlRight": return WfInput.InputKey.RightCtrl;
            case "AltLeft": return WfInput.InputKey.LeftAlt;
            case "AltRight": return WfInput.InputKey.RightAlt;
            case "MetaLeft": return WfInput.InputKey.LWin;
            case "MetaRight": return WfInput.InputKey.RWin;
        }

        return key switch
        {
            "Delete" or "Del" => WfInput.InputKey.Delete,
            "Backspace" => WfInput.InputKey.Back,
            "Tab" => WfInput.InputKey.Tab,
            "Enter" => WfInput.InputKey.Enter,
            "Escape" or "Esc" => WfInput.InputKey.Escape,
            "Insert" => WfInput.InputKey.Insert,
            "Home" => WfInput.InputKey.Home,
            "End" => WfInput.InputKey.End,
            "PageUp" => WfInput.InputKey.PageUp,
            "PageDown" => WfInput.InputKey.PageDown,
            "ArrowLeft" => WfInput.InputKey.Left,
            "ArrowUp" => WfInput.InputKey.Up,
            "ArrowRight" => WfInput.InputKey.Right,
            "ArrowDown" => WfInput.InputKey.Down,
            _ => WfInput.InputKey.Unknown,
        };
    }

    private static WfInput.MouseButton ToButton(int button) => button switch
    {
        0 => WfInput.MouseButton.Left,
        1 => WfInput.MouseButton.Middle,
        2 => WfInput.MouseButton.Right,
        3 => WfInput.MouseButton.XButton1,
        4 => WfInput.MouseButton.XButton2,
        _ => WfInput.MouseButton.None,
    };
}
