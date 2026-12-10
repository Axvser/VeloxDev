using Microsoft.UI.Input;
using Windows.System;
using Wf = VeloxDev.WorkflowSystem;
using WfInput = VeloxDev.WorkflowSystem.Input;
using PlatformInput = Windows.UI.Core;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

// 平台输入到标准输入的唯一翻译点：键码、修饰键、鼠标键在这里换名字，租借与路由也在这里。
internal static class WinUiInputMapper
{
    public static Wf.WorkflowEventHandle Moved(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, VirtualKeyModifiers keys)
    {
        var args = WfInput.PointerEventPool.RentMoved(
            horizontal, vertical, layer, Modifiers(keys), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Entered(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target, VirtualKeyModifiers keys)
    {
        var args = WfInput.PointerEventPool.RentEntered(
            horizontal, vertical, layer, Modifiers(keys), source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Pressed(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        VirtualKeyModifiers keys, PointerPointProperties properties, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentPressed(
            horizontal, vertical, layer, Modifiers(keys), source, target, ToButton(properties), clickCount);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle Released(
        Wf.WorkflowInput input, double horizontal, double vertical, int layer,
        object? source, Wf.IWorkflowComponent? target,
        VirtualKeyModifiers keys, PointerPointProperties properties, int clickCount)
    {
        var args = WfInput.PointerEventPool.RentReleased(
            horizontal, vertical, layer, Modifiers(keys), source, target, ToReleasedButton(properties), clickCount);
        input.Route(args);
        return args.Handle;
    }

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

    public static Wf.WorkflowEventHandle Exited(
        Wf.WorkflowInput input, object? source, VirtualKeyModifiers keys)
    {
        var args = WfInput.PointerEventPool.RentExited(0d, 0d, 0, Modifiers(keys), source, null);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyDown(
        Wf.WorkflowInput input, VirtualKey key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyDown(
            ToKey(key), rawKeyCode, KeyModifiersNow(), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    public static Wf.WorkflowEventHandle KeyUp(
        Wf.WorkflowInput input, VirtualKey key, int rawKeyCode, bool isRepeat,
        object? source, Wf.IWorkflowComponent? target)
    {
        var args = WfInput.KeyEventPool.RentKeyUp(
            ToKey(key), rawKeyCode, KeyModifiersNow(), isRepeat, source, target);
        input.Route(args);
        return args.Handle;
    }

    // 平台把三键压在同一份属性上：任何一键按着才值得路由。
    public static bool IsSupportedButton(PointerPointProperties properties)
        => properties.IsLeftButtonPressed || properties.IsRightButtonPressed || properties.IsMiddleButtonPressed;

    // 连线右键菜单只认右键。
    public static bool IsRightButton(WfInput.PointerPressedEventArgs e)
        => e.Button == WfInput.MouseButton.Right;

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

    private static WfInput.InputModifiers Modifiers(VirtualKeyModifiers keys)
    {
        var modifiers = WfInput.InputModifiers.None;
        if ((keys & VirtualKeyModifiers.Menu) != 0) modifiers |= WfInput.InputModifiers.Alt;
        if ((keys & VirtualKeyModifiers.Control) != 0) modifiers |= WfInput.InputModifiers.Control;
        if ((keys & VirtualKeyModifiers.Shift) != 0) modifiers |= WfInput.InputModifiers.Shift;
        if ((keys & VirtualKeyModifiers.Windows) != 0) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;
    }

    // 键事件不带修饰键状态，只能问当前线程的键盘状态。
    private static WfInput.InputModifiers KeyModifiersNow()
    {
        var modifiers = WfInput.InputModifiers.None;
        if (IsDown(VirtualKey.Menu)) modifiers |= WfInput.InputModifiers.Alt;
        if (IsDown(VirtualKey.Control)) modifiers |= WfInput.InputModifiers.Control;
        if (IsDown(VirtualKey.Shift)) modifiers |= WfInput.InputModifiers.Shift;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) modifiers |= WfInput.InputModifiers.Meta;
        return modifiers;

        static bool IsDown(VirtualKey key)
            => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & PlatformInput.CoreVirtualKeyStates.Down)
                == PlatformInput.CoreVirtualKeyStates.Down;
    }

    // 键按字母/数字/功能键三段连续区间做算术映射（两边枚举的这几段都是连续的），其余逐个点名，没点到的报 Unknown。
    private static WfInput.InputKey ToKey(VirtualKey key)
    {
        if (key >= VirtualKey.A && key <= VirtualKey.Z) return WfInput.InputKey.A + (key - VirtualKey.A);
        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9) return WfInput.InputKey.D0 + (key - VirtualKey.Number0);
        if (key >= VirtualKey.F1 && key <= VirtualKey.F12) return WfInput.InputKey.F1 + (key - VirtualKey.F1);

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
            // 修饰键也要点名：宿主想跟踪「Shift 现在按没按住」只能听它自己的按下与抬起，`Modifiers` 说的是
            // 「按别的键时谁被按着」。这几个值都在上面三段算术区间之外（实测 16–18、91–92、160–165），不会被那三条 if 抢走。
            VirtualKey.LeftShift => WfInput.InputKey.LeftShift,
            VirtualKey.RightShift => WfInput.InputKey.RightShift,
            VirtualKey.LeftControl => WfInput.InputKey.LeftCtrl,
            VirtualKey.RightControl => WfInput.InputKey.RightCtrl,
            VirtualKey.LeftMenu => WfInput.InputKey.LeftAlt,
            VirtualKey.RightMenu => WfInput.InputKey.RightAlt,
            VirtualKey.LeftWindows => WfInput.InputKey.LWin,
            VirtualKey.RightWindows => WfInput.InputKey.RWin,
            // 无侧的修饰键码（Shift=16、Control=17、Menu=18）：真实键盘的 WM_KEYDOWN 里左右 Shift 报的都是
            // 0x10（左右之分在扫描码里），SendInput 合成的键更是**只有**这个码。不点名就落 Unknown，宿主
            // 「按 Shift 判横滚、松手复位」那对按下/抬起就配不上 —— 按下那半还有 e.Modifiers 兜着，**抬起那半
            // 永远不触发**，于是松开 Shift 之后一直按横滚走（MAUI 那家实测过，两家是同一套 VirtualKey 词汇）。
            // 归到左侧变体，与 WPF 的 KeyInterop（VK_SHIFT → Key.LeftShift）同一条。
            VirtualKey.Shift => WfInput.InputKey.LeftShift,
            VirtualKey.Control => WfInput.InputKey.LeftCtrl,
            VirtualKey.Menu => WfInput.InputKey.LeftAlt,
            _ => WfInput.InputKey.Unknown,
        };
    }
}
