using System;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
using WfInput = VeloxDev.WorkflowSystem.Input;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Blazor analogue of the XAML adapters' <c>WorkflowSlotConnectionBehavior</c> attached property.
/// Wraps a slot's content and translates connection gestures into the core
/// <c>SendConnection</c>/<c>SetPointer</c>/<c>ReceiveConnection</c>/<c>ResetVirtualLink</c> commands.
/// </summary>
public partial class WorkflowSlotConnectionBehavior : ComponentBase, IAsyncDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    /// <summary>Gets or sets the slot that initiates and receives connections.</summary>
    [Parameter]
    public ISlotComponent? Slot { get; set; }

    /// <summary>Gets or sets the workflow tree that owns the connection gesture.</summary>
    [Parameter]
    public ITreeComponent? Tree { get; set; }

    /// <summary>Gets or sets whether slot connection dragging is enabled.</summary>
    [Parameter]
    public bool IsEnabled { get; set; }

    /// <summary>Gets or sets the wrapper element style.</summary>
    [Parameter]
    public string? Style { get; set; }

    /// <summary>Gets or sets the slot content.</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // 表面级共享的模块句柄：同一表面上每个插槽不再各 import 一次。
    [CascadingParameter]
    private WorkflowJsModuleHandle? SharedModule { get; set; }

    // 表面负责把 Core 算好的虚拟连线控制点推给 JS。
    [CascadingParameter]
    private WorkflowSurfaceBehavior? Surface { get; set; }

    private ElementReference _element;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowSlotConnectionBehavior>? _dotNetRef;
    private IJSObjectReference? _handle;
    private bool _ownsModule;

    private string? SlotId => Slot is null ? null : WorkflowRuntimeIds.Get(Slot);

    // 指针包里的图层（Position.Layer）：随插槽包装元素交给 JS。
    internal string SlotLayer => (Slot?.Anchor.Layer ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (firstRender && IsEnabled)
        {
            _module = await ResolveModuleAsync();
            if (_module is null)
            {
                return;
            }

            _dotNetRef = DotNetObjectReference.Create(this);
            _handle = await _module.InvokeAsync<IJSObjectReference>("initSlotConnection", _element, _dotNetRef);
        }
    }

    // 表面已导入就借用（不释放），否则自己导入并负责释放。
    private async ValueTask<IJSObjectReference?> ResolveModuleAsync()
    {
        if (SharedModule is { } shared)
        {
            var module = await shared.Ready;
            if (module is not null)
            {
                return module;
            }
        }

        _ownsModule = true;
        return await JS.InvokeAsync<IJSObjectReference>("import", "./_content/VeloxDev.Razor/veloxdev.workflow.js");
    }

    /// <summary>
    /// Answers the JavaScript's press before it starts a connection: routes the press on the slot's own relay
    /// and hands back whether a subscriber refused it.
    /// </summary>
    /// <param name="localX">Canvas-local x of the press.</param>
    /// <param name="localY">Canvas-local y of the press.</param>
    /// <param name="button">The browser's <c>MouseEvent.button</c> number.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <param name="targetId">
    /// The id the shared JavaScript resolved from the DOM. Unused here: this component already knows the
    /// component it is (the parameter is only there so both sides of the interop agree on the signature).
    /// </param>
    /// <returns><see langword="true"/> when a subscriber set <see cref="WorkflowEventHandle.PreventDefault"/>.</returns>
    [JSInvokable]
    public bool RequestPressVerdict(double localX, double localY, int button, int modifiers, string? targetId)
    {
        // 连线由这一笔按下触发；订阅者在插槽自己的 WfInput.InputRelay 上置 PreventDefault 就是「这一次别连」。
        if (Tree is not { } tree || Slot is not { } slot)
        {
            return false;
        }

        return WorkflowSurfaceBehavior.RouteComponentPress(tree, slot, localX, localY, button, modifiers);
    }

    /// <summary>
    /// Starts a connection gesture from this slot and returns the initial virtual-link frame.
    /// </summary>
    /// <param name="worldX">Measured slot center x in canvas-local coordinates.</param>
    /// <param name="worldY">Measured slot center y in canvas-local coordinates.</param>
    /// <returns>The virtual-link frame, or <see langword="null"/> when no surface is available.</returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? OnSlotConnectionStart(double worldX, double worldY)
    {
        if (Slot is not { } slot || Tree is not { } tree)
        {
            return null;
        }

        // 起点已经是画布局部坐标：已量过的槽位保留流水线锚点，未量过的经测量流水线（无流水线时经
        // Core 的 SlotAnchorFromCanvasLocal）补写，虚拟连线才能从插槽本身出发。
        if (!IsFiniteAnchor(slot.Anchor)
            && Surface?.WriteMeasuredSlotAnchor(slot, worldX, worldY) != true
            && SlotMeasurementAnchor.ApplyMeasuredCanvasCenter(slot, worldX, worldY))
        {
            Surface?.RecordSlotAnchorScale(slot);
        }

        if (slot.SendConnectionCommand.CanExecute(null))
        {
            slot.SendConnectionCommand.Execute(null);
        }

        return Surface?.BuildLinkFrame(tree.VirtualLink);
    }

    /// <summary>
    /// Updates the connection pointer and preview receiver, returning the virtual-link frame for the new pointer.
    /// </summary>
    /// <param name="worldX">Pointer x in canvas-local coordinates.</param>
    /// <param name="worldY">Pointer y in canvas-local coordinates.</param>
    /// <param name="domSlotId">Slot id under the pointer, used only as a fallback for unmeasured/fresh slots.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    /// <returns>The virtual-link frame, or <see langword="null"/> when the gesture has already ended.</returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? OnSlotConnectionMove(double worldX, double worldY, string? domSlotId = null, int modifiers = 0)
    {
        if (Tree is not { } tree)
        {
            return null;
        }

        // 手势已结束（松手/取消先到）：晚到的移动不再改指针或候选，也不回传虚拟连线帧。
        if (WorkflowInput.For(tree).ConnectionSender is null)
        {
            return null;
        }

        if (tree.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
        {
            pointerTarget.SetPointerPosition(worldX, worldY);
        }
        else
        {
            var anchor = new Anchor(worldX, worldY, 0);
            if (tree.SetPointerCommand.CanExecute(anchor))
            {
                tree.SetPointerCommand.Execute(anchor);
            }
        }

        // 候选接收口用与松手相同的 Core 几何命中解析，预览与落手不会各说各话。
        tree.StandardSetPreviewReceiver(ResolveTarget(tree, worldX, worldY, domSlotId));
        return Surface?.BuildLinkFrame(tree.VirtualLink);
    }

    /// <summary>
    /// Completes or resets the connection gesture at a canvas-local release point, routing the release input.
    /// </summary>
    /// <param name="worldX">Release x in canvas-local coordinates.</param>
    /// <param name="worldY">Release y in canvas-local coordinates.</param>
    /// <param name="fallbackSlotId">Slot id under the pointer, used only as a fallback for unmeasured/fresh slots.</param>
    /// <param name="modifiers">The Core modifier bitmask.</param>
    [JSInvokable]
    public void OnSlotConnectionRelease(double worldX, double worldY, string? fallbackSlotId, int modifiers = 0)
    {
        if (Tree is not { } tree || Slot is not { } slot)
        {
            return;
        }

        var target = ResolveTarget(tree, worldX, worldY, fallbackSlotId);
        var routeTarget = WorkflowSurfaceBehavior.ResolveComponentTarget(fallbackSlotId, tree) ?? target;
        // 松手先放开表面手势捕获，再进输入路由：目标由 C# 解析；连接是否成立仍由 ReceiveConnection/Connecting 裁决。
        Surface?.ReleasePointerCaptureForGesture();
        WorkflowSurfaceBehavior.RouteComponentRelease(tree, routeTarget, worldX, worldY, modifiers);
        CompleteConnection(tree, slot, target);
    }

    /// <summary>
    /// Completes or resets the connection using an explicit target slot id (the legacy release entry point).
    /// </summary>
    /// <param name="targetSlotId">Target slot id, or <see langword="null"/> to reset the virtual link.</param>
    [JSInvokable]
    public void OnSlotConnectionEnd(string? targetSlotId)
    {
        if (Tree is not { } tree || Slot is not { } slot)
        {
            return;
        }

        ISlotComponent? target = null;
        if (!string.IsNullOrEmpty(targetSlotId)
            && WorkflowRuntimeIds.TryFind<ISlotComponent>(targetSlotId, out var resolved)
            && resolved is not null)
        {
            target = resolved;
        }

        CompleteConnection(tree, slot, target);
    }

    /// <summary>
    /// Cancels the connection gesture and resets the virtual link (pointer cancel, lost capture or window blur).
    /// </summary>
    [JSInvokable]
    public void OnSlotConnectionCancel()
    {
        if (Tree is not { } tree || Slot is not { } slot)
        {
            return;
        }

        var input = WorkflowInput.For(tree);
        if (input.ConnectionSender is { } sender && !ReferenceEquals(sender, slot))
        {
            return;
        }

        if (tree.ResetVirtualLinkCommand.CanExecute(null))
        {
            tree.ResetVirtualLinkCommand.Execute(null);
        }
    }

    // 预览和落手共用：先用 Core 的锚点几何命中；只有未量过的新槽位才退回 DOM 的槽位 id。
    private static ISlotComponent? ResolveTarget(ITreeComponent tree, double worldX, double worldY, string? fallbackSlotId)
    {
        var hit = SlotHitTestEx.HitTest(tree, worldX, worldY);
        if (hit is not null)
        {
            return hit;
        }

        if (!string.IsNullOrEmpty(fallbackSlotId)
            && WorkflowRuntimeIds.TryFind<ISlotComponent>(fallbackSlotId, out var fallback)
            && fallback is not null
            && ReferenceEquals(fallback.Parent?.Parent, tree)
            && !IsFiniteAnchor(fallback.Anchor))
        {
            return fallback;
        }

        return null;
    }

    private static void CompleteConnection(ITreeComponent tree, ISlotComponent sender, ISlotComponent? target)
    {
        if (target is not null
            && !ReferenceEquals(target, sender)
            && ReferenceEquals(target.Parent?.Parent, tree)
            && target.ReceiveConnectionCommand.CanExecute(null))
        {
            target.ReceiveConnectionCommand.Execute(null);
            return;
        }

        if (tree.ResetVirtualLinkCommand.CanExecute(null))
        {
            tree.ResetVirtualLinkCommand.Execute(null);
        }
    }

    private static bool IsFiniteAnchor(Anchor anchor)
        => !double.IsNaN(anchor.Horizontal) && !double.IsInfinity(anchor.Horizontal)
           && !double.IsNaN(anchor.Vertical) && !double.IsInfinity(anchor.Vertical);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_handle is not null)
        {
            try
            {
                await _handle.InvokeVoidAsync("dispose");
            }
            catch
            {
            }

            try
            {
                await _handle.DisposeAsync();
            }
            catch
            {
            }
        }

        _dotNetRef?.Dispose();
        if (_ownsModule && _module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch
            {
            }
        }
    }
}
