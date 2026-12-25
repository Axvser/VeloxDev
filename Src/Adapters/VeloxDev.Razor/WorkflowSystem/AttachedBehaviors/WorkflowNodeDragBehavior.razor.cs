using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Blazor analogue of the XAML adapters' <c>WorkflowNodeDragBehavior</c> attached property.
/// Renders the wrapped node content as an absolutely-positioned element whose left/top/z-index
/// track <see cref="INodeComponent.Anchor"/>, and translates pointer drags into
/// <see cref="INodeComponent.MoveCommand"/> executions (world deltas), mirroring the
/// WinForms implementation.
/// </summary>
public partial class WorkflowNodeDragBehavior : ComponentBase, IAsyncDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    /// <summary>Gets or sets the node to render and move while dragging.</summary>
    [Parameter]
    public INodeComponent? Node { get; set; }

    /// <summary>Gets or sets whether node dragging is enabled.</summary>
    [Parameter]
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Gets or sets extra styles appended to the positioned wrapper (e.g. width/height).
    /// Position (left/top/z-index) is computed from <see cref="Node"/> and updates live on drag.
    /// </summary>
    [Parameter]
    public string? Style { get; set; }

    /// <summary>Gets or sets the node content.</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // 表面级共享的模块句柄：同一表面上每个节点不再各 import 一次。
    [CascadingParameter]
    private WorkflowJsModuleHandle? SharedModule { get; set; }

    private ElementReference _element;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowNodeDragBehavior>? _dotNetRef;
    private IJSObjectReference? _handle;
    private INodeComponent? _subscribedNode;
    private bool _ownsModule;

    // 指针拖拽本节点期间为真。拖拽中包装元素位置归 JS（即时、利于合成器），所以 Anchor 的 PropertyChanged 处理器在拖拽中不能重新定位或重渲染 —— 那会每帧把节点弹回陈旧的 .NET 值。
    private bool _isDragging;

    // 尺寸归节点自己：模块尚未就绪时先记下，OnAfterRender 拿到模块后补一次；不请求表面重渲染。
    // 首帧的 WrapperStyle 已带 SizeStyle，所以初始为 false —— 首帧后不额外多一次 setNodeSize。
    private bool _sizeDirty;

    /// <summary>
    /// Stable per-node id rendered as <c>data-veloxdev-node-id</c> so the surface's JS
    /// <c>applyZoomSurface</c> can map a collapsed-geometry array to this exact wrapper
    /// (reference-stable across re-renders, like the slot ids).
    /// </summary>
    private string? NodeId => Node is null ? null : WorkflowRuntimeIds.Get(Node);

    private string WrapperStyle
    {
        get
        {
            var anchor = Node?.Anchor;
            var position = anchor is null
                ? "position:absolute;left:0px;top:0px;"
                : $"position:absolute;left:{anchor.Horizontal.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}px;top:{anchor.Vertical.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}px;z-index:{anchor.Layer + 2};";

            // 尺寸由节点自己算出并排在 Style 之后：宿主仍可经 Style 传 width/height（shipped 模板就是这么做的），
            // 但 Node.Size 是权威的最后一笔 —— 表面不再为 Size 重渲染时，旧 Style 不会把节点缩回去。
            return position + Style + SizeStyle;
        }
    }

    // 节点当前（折叠后）尺寸的 CSS；0/负值不写，交给 Style 或内容自身决定。
    private string SizeStyle
    {
        get
        {
            if (Node?.Size is not { } size || size.Width <= 0d || size.Height <= 0d)
            {
                return string.Empty;
            }

            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"width:{size.Width:0.###}px;height:{size.Height:0.###}px;");
        }
    }

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        if (!ReferenceEquals(_subscribedNode, Node))
        {
            if (_subscribedNode is INotifyPropertyChanged oldNpc)
            {
                oldNpc.PropertyChanged -= OnNodePropertyChanged;
            }

            _subscribedNode = Node;
            if (Node is INotifyPropertyChanged npc)
            {
                npc.PropertyChanged += OnNodePropertyChanged;
            }
        }
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(INodeComponent.Anchor))
        {
            // 缩放时每个节点的折叠由表面的 applyZoomSurface 同步盖章（与滚动/平移原子）；这里让位，避免逐节点 setNodePosition 抢先到浏览器、画出错位的包装元素。
            if (WorkflowGeometryScope.IsZooming)
            {
                return;
            }

            // 拖拽中包装元素由 JS 实时移动；外部移动（撤销/重做、布局命令）也直接经 JS 重定位 —— 不重渲染，与 XAML 几家 ViewManager.ApplyLayout（只 Canvas.SetLeft/Top）一致。
            if (!_isDragging)
            {
                SyncPosition();
            }
        }
        else if (e.PropertyName is nameof(INodeComponent.Size))
        {
            // 缩放中 JS 已重新盖章折叠后的卡片变换；这里再重渲染会用舍入不同的字节跟它打架。
            if (WorkflowGeometryScope.IsZooming)
            {
                return;
            }

            // 尺寸是节点本地状态：直接改自己的包装元素/卡片，不请求表面重渲染。模板的 Style 参数只会在
            // 宿主自身重渲染时刷新，拿它当尺寸来源会让每次尺寸变化都重建整棵内容子树。
            ApplySize();
        }
    }

    // 把当前尺寸写到自己的 DOM 上（包装元素 width/height + 卡片的折叠缩放），不经过 Blazor 渲染。
    // 模块未就绪（首帧前 / 表面未启用）只记脏，OnAfterRender 拿到模块后补一次。
    private void ApplySize()
    {
        if (_module is null || Node is not { } node)
        {
            _sizeDirty = true;
            return;
        }

        _sizeDirty = false;
        var size = node.Size;
        _ = _module.InvokeVoidAsync("setNodeSize", _element, size.Width, size.Height);
    }

    /// <summary>
    /// Repositions the wrapper element to the node's current anchor via JS, without a Blazor
    /// re-render. Used for external anchor changes; during an active drag the JS already owns the
    /// position and this is skipped.
    /// </summary>
    private void SyncPosition()
    {
        if (_module is not null && Node is not null && !string.IsNullOrEmpty(_element.Id))
        {
            _ = _module.InvokeVoidAsync("setNodePosition",
                _element, Node.Anchor.Horizontal, Node.Anchor.Vertical);
        }
    }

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
            _handle = await _module.InvokeAsync<IJSObjectReference>("initNodeDrag", _element, _dotNetRef);

            // 首帧前或模块就绪前发生的尺寸变化在这里补上（首帧渲染已带 SizeStyle，这次只为两者不一致时兜底）。
            if (_sizeDirty)
            {
                ApplySize();
            }
        }
    }

    // 表面已导入就借用（不释放），否则自己导入并负责释放。共享句柄尚未就绪时等它 ——
    // 表面的 firstRender 回调一定会先给出结果（模块或「不可用」），等待不会悬空。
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
    /// Answers the JavaScript's press before it starts a drag: routes the press on the node's own relay and
    /// hands back whether a subscriber refused it.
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
        // 拖拽由这一笔按下触发；订阅者在节点自己的 WfInput.InputRelay 上置 PreventDefault 就是「这一次别拖」。
        // 节点必须已在树上，路由才有从（Node.Parent 就是它所属的树）。
        if (Node is not { } node || node.Parent is not { } tree)
        {
            return false;
        }

        return WorkflowSurfaceBehavior.RouteComponentPress(tree, node, localX, localY, button, modifiers);
    }

    [JSInvokable]
    public string[][]? OnNodeDrag(double dx, double dy, string[][]? measuredSlots)
    {
        if (Node is null || (dx == 0 && dy == 0))
        {
            return null;
        }

        _isDragging = true;
        if (Node.GetHelper() is INodeDeltaMove delta)
        {
            delta.MoveBy(dx, dy);
        }
        else
        {
            var offset = new Offset(dx, dy);
            if (Node.MoveCommand.CanExecute(offset))
            {
                Node.MoveCommand.Execute(offset);
            }
        }

        Dictionary<ISlotComponent, (double X, double Y)>? overrides = null;
        if (measuredSlots is { Length: > 0 })
        {
            overrides = new Dictionary<ISlotComponent, (double X, double Y)>();
            foreach (var entry in measuredSlots)
            {
                if (entry.Length < 3) continue;
                if (!double.TryParse(entry[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    || !double.TryParse(entry[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    continue;
                }

                if (WorkflowRuntimeIds.TryFind<ISlotComponent>(entry[0], out var slot) && slot is not null)
                {
                    overrides[slot] = (x, y);
                }
            }
        }

        return WorkflowSurfaceBehavior.BuildLinkGeometryForNode(Node, overrides);
    }

    [JSInvokable]
    public void OnNodeDragEnd()
    {
        _isDragging = false;
        // 把包装元素吸附到最终的 .NET 锚点，与撤销/重做和序列化保持一致。
        SyncPosition();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_subscribedNode is INotifyPropertyChanged npc)
        {
            npc.PropertyChanged -= OnNodePropertyChanged;
        }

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
