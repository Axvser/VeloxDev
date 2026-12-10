using PlatformInput = Microsoft.Maui.Controls;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
#if WINDOWS
using Microsoft.UI.Input;
using Windows.System;
#endif

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

// 平台输入到标准输入的唯一翻译点：键码、修饰键、鼠标键在这里换名字，租借与路由也在这里。
internal static class MauiInputMapper
{
    public static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.PointerEventPool.RentMoved(
            horizontal, vertical, layer, ModifiersNow(), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Entered(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.PointerEventPool.RentEntered(
            horizontal, vertical, layer, ModifiersNow(), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, double deltaX, double deltaY)
    {
        var args = WfInput.PointerEventPool.RentWheel(
            horizontal, vertical, layer, ModifiersNow(), source, target, deltaX, deltaY);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Exited(Wf.WorkflowInput input, object? source)
    {
        var args = WfInput.PointerEventPool.RentExited(0d, 0d, 0, ModifiersNow(), source, null);
        input.Route(args);
        return args.Handle;
    }

    // 跨平台手势只分得出左/右（ButtonsMask 没有中键），Windows 原生指针另走下面那份。
    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.ButtonsMask button, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, ModifiersNow(), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.ButtonsMask button, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, ModifiersNow(), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    // 表面只问「这一笔是不是右键」，不碰标准输入词汇。
    public static bool IsRightButton(WfInput.PointerPressedEventArgs e)
        => e.Button == WfInput.MouseButton.Right;

#if WINDOWS
    // 平台把三键压在同一份属性上：有任何一键按着才值得路由。
    public static bool IsSupportedButton(PointerPointProperties properties)
        => properties.IsLeftButtonPressed || properties.IsRightButtonPressed || properties.IsMiddleButtonPressed;

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PointerPointProperties properties, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, ModifiersNow(), source, target, ToButton(properties), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PointerPointProperties properties, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, ModifiersNow(), source, target, ToReleasedButton(properties), clickCount);
        input.Route(args);
        return args.Handle;
    }

    // 表面自己合成的那一笔按下/抬起没有 PointerPointProperties，但事件自带 KeyModifiers，用它而不是现问键盘。
    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.ButtonsMask button, VirtualKeyModifiers keys, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, Modifiers(keys), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        PlatformInput.ButtonsMask button, VirtualKeyModifiers keys, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, Modifiers(keys), source, target, ToButton(button), clickCount);
        input.Route(args);
        return args.Handle;
    }

    // 滚轮的两条路（链接层与 Ctrl+滚轮的缩放）里，表面那一手自带 KeyModifiers，优先用它。
    public static Wf.WorkflowEventHandle Wheel(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        VirtualKeyModifiers keys, double deltaX, double deltaY)
    {
        var args = WfInput.PointerEventPool.RentWheel(
            horizontal, vertical, layer, Modifiers(keys), source, target, deltaX, deltaY);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, VirtualKey key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyDown(
            ToKey(key), rawKeyCode, ModifiersNow(), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, VirtualKey key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyUp(
            ToKey(key), rawKeyCode, ModifiersNow(), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    private static WfInput.MouseButton ToButton(PointerPointProperties properties) =>
        properties.IsRightButtonPressed ? WfInput.MouseButton.Right
        : properties.IsMiddleButtonPressed ? WfInput.MouseButton.Middle
        : properties.IsLeftButtonPressed ? WfInput.MouseButton.Left
        : WfInput.MouseButton.None;

    // 松开时按下位可能已经清掉，三键都不亮时按左键收尾。
    private static WfInput.MouseButton ToReleasedButton(PointerPointProperties properties) =>
        properties.IsRightButtonPressed ? WfInput.MouseButton.Right
        : properties.IsMiddleButtonPressed ? WfInput.MouseButton.Middle
        : WfInput.MouseButton.Left;
#endif

    private static WfInput.MouseButton ToButton(PlatformInput.ButtonsMask button) =>
        (button & PlatformInput.ButtonsMask.Secondary) != 0 ? WfInput.MouseButton.Right
        : (button & PlatformInput.ButtonsMask.Primary) != 0 ? WfInput.MouseButton.Left
        : WfInput.MouseButton.None;

#if WINDOWS
    private static WfInput.InputModifiers Modifiers(VirtualKeyModifiers keys)
    {
        var modifiers = WfInput.InputModifiers.None;
        if ((keys & VirtualKeyModifiers.Menu) != 0) modifiers |= WfInput.InputModifiers.Alt;
        if ((keys & VirtualKeyModifiers.Control) != 0) modifiers |= WfInput.InputModifiers.Control;
        if ((keys & VirtualKeyModifiers.Shift) != 0) modifiers |= WfInput.InputModifiers.Shift;
        if ((keys & VirtualKeyModifiers.Windows) != 0) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;
    }
#endif

    // 不带修饰键状态的输入（指针悬停/按下、组件转发）只能问当前线程的键盘状态。Windows 头与 WinUI 同源
    // （Microsoft.UI.Input 现取）；其余平台 MAUI 没有跨平台键态 API，返回 None。
    private static WfInput.InputModifiers ModifiersNow()
    {
#if WINDOWS
        var modifiers = WfInput.InputModifiers.None;
        if (IsDown(Windows.System.VirtualKey.Menu)) modifiers |= WfInput.InputModifiers.Alt;
        if (IsDown(Windows.System.VirtualKey.Control)) modifiers |= WfInput.InputModifiers.Control;
        if (IsDown(Windows.System.VirtualKey.Shift)) modifiers |= WfInput.InputModifiers.Shift;
        if (IsDown(Windows.System.VirtualKey.LeftWindows) || IsDown(Windows.System.VirtualKey.RightWindows)) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;

        static bool IsDown(Windows.System.VirtualKey key)
            => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
#else
        return WfInput.InputModifiers.None;
#endif
    }

#if WINDOWS
    // 键按字母/数字/功能键三段连续区间做算术映射（两边枚举的这几段都是连续的），其余逐个点名，没点到的报 Unknown。
    private static WfInput.InputKey ToKey(VirtualKey key)
    {
        if (key >= VirtualKey.A && key <= VirtualKey.Z)
            return WfInput.InputKey.A + (key - VirtualKey.A);
        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
            return WfInput.InputKey.D0 + (key - VirtualKey.Number0);
        if (key >= VirtualKey.F1 && key <= VirtualKey.F12)
            return WfInput.InputKey.F1 + (key - VirtualKey.F1);

        return key switch
        {
            VirtualKey.Cancel => WfInput.InputKey.Cancel,
            VirtualKey.Back => WfInput.InputKey.Back,
            VirtualKey.Tab => WfInput.InputKey.Tab,
            VirtualKey.Enter => WfInput.InputKey.Enter,
            VirtualKey.Escape => WfInput.InputKey.Escape,
            VirtualKey.Space => WfInput.InputKey.Space,
            VirtualKey.PageUp => WfInput.InputKey.PageUp,
            VirtualKey.PageDown => WfInput.InputKey.PageDown,
            VirtualKey.End => WfInput.InputKey.End,
            VirtualKey.Home => WfInput.InputKey.Home,
            VirtualKey.Left => WfInput.InputKey.Left,
            VirtualKey.Up => WfInput.InputKey.Up,
            VirtualKey.Right => WfInput.InputKey.Right,
            VirtualKey.Down => WfInput.InputKey.Down,
            VirtualKey.Insert => WfInput.InputKey.Insert,
            VirtualKey.Delete => WfInput.InputKey.Delete,
            // 八个修饰键逐个点名：它们的值刻意落在三段连续区间的外面，不能走上面的算术映射。
            // Alt 在 WinRT 里拼作 Menu（LeftMenu/RightMenu）。
            VirtualKey.LeftShift => WfInput.InputKey.LeftShift,
            VirtualKey.RightShift => WfInput.InputKey.RightShift,
            VirtualKey.LeftControl => WfInput.InputKey.LeftCtrl,
            VirtualKey.RightControl => WfInput.InputKey.RightCtrl,
            VirtualKey.LeftMenu => WfInput.InputKey.LeftAlt,
            VirtualKey.RightMenu => WfInput.InputKey.RightAlt,
            VirtualKey.LeftWindows => WfInput.InputKey.LWin,
            VirtualKey.RightWindows => WfInput.InputKey.RWin,
            // 无侧的修饰键码（Shift=16、Control=17、Menu=18）：真实键盘的按下与 SendInput 合成键都只报这个码。
            // 归到左侧变体，与 WPF 的 KeyInterop（VK_SHIFT → Key.LeftShift）同一条，配对的按下/抬起才认得出。
            VirtualKey.Shift => WfInput.InputKey.LeftShift,
            VirtualKey.Control => WfInput.InputKey.LeftCtrl,
            VirtualKey.Menu => WfInput.InputKey.LeftAlt,
            _ => WfInput.InputKey.Unknown,
        };
    }
#endif
}
