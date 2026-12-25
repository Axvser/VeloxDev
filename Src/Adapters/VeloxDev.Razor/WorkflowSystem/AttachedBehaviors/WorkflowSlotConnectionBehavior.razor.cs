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

    [JSInvokable]
    public void OnSlotConnectionStart(double worldX, double worldY)
    {
        if (Slot is null || Tree is null)
        {
            return;
        }

        // 把插槽锚点钉到量到的屏幕位置，虚拟连线就从插槽本身出发，即使该插槽从未被布局行为测量过。
        Slot.Anchor = new Anchor(worldX, worldY, Slot.Anchor.Layer);

        if (Slot.SendConnectionCommand.CanExecute(null))
        {
            Slot.SendConnectionCommand.Execute(null);
        }
        Surface?.PushLinkGeometry(Tree.VirtualLink);
    }

    [JSInvokable]
    public void OnSlotConnectionMove(double worldX, double worldY)
    {
        if (Tree is null)
        {
            return;
        }

        if (Tree.GetHelper() is WfInput.ITreePointerTarget pointerTarget)
        {
            pointerTarget.SetPointerPosition(worldX, worldY);
        }
        else
        {
            var anchor = new Anchor(worldX, worldY, 0);
            if (Tree.SetPointerCommand.CanExecute(anchor))
            {
                Tree.SetPointerCommand.Execute(anchor);
            }
        }

        // 拖拽中指针下的候选接收口：JS 只在按下/松手时报目标，拖动路径由锚点几何命中补上。
        Tree.StandardSetPreviewReceiver(SlotHitTestEx.HitTest(Tree, worldX, worldY));
        Surface?.PushLinkGeometry(Tree.VirtualLink);
    }

    [JSInvokable]
    public void OnSlotConnectionEnd(string? targetSlotId)
    {
        if (Tree is null || Slot is null)
        {
            return;
        }

        if (WorkflowRuntimeIds.TryFind<ISlotComponent>(targetSlotId, out var target)
            && target is not null
            && !ReferenceEquals(target, Slot))
        {
            if (target.ReceiveConnectionCommand.CanExecute(null))
            {
                target.ReceiveConnectionCommand.Execute(null);
                return;
            }
        }

        if (Tree.ResetVirtualLinkCommand.CanExecute(null))
        {
            Tree.ResetVirtualLinkCommand.Execute(null);
        }
    }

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
