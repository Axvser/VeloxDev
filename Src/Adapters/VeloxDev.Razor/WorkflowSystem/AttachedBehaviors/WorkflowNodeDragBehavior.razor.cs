using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.StandardEx;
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

    /// <summary>
    /// Gets or sets the width the card was authored at (its size at scale 1). The surface frame computes
    /// the card scale from it (<c>collapsed width / DesignWidth</c>) so the client never reads design
    /// widths from the DOM. Zero keeps the legacy DOM-attribute fallback.
    /// </summary>
    [Parameter]
    public double DesignWidth { get; set; }

    /// <summary>
    /// Gets or sets whether the node is part of a host group drag. The wrapper stamps
    /// <c>data-veloxdev-group-selected="true"</c> so a marked group handle can move it optimistically
    /// while the server group gesture runs.
    /// </summary>
    [Parameter]
    public bool IsGroupSelected { get; set; }

    /// <summary>
    /// Gets or sets whether the wrapper must stack above the group selection frame blocker.
    /// </summary>
    [Parameter]
    public bool AboveSelectionBlocker { get; set; }

    // 表面级共享的模块句柄：同一表面上每个节点不再各 import 一次。
    [CascadingParameter]
    private WorkflowJsModuleHandle? SharedModule { get; set; }

    // 所属表面（级联）：节点帧从这里构建，设计宽度也登记在那里。
    [CascadingParameter]
    private WorkflowSurfaceBehavior? Surface { get; set; }

    private ElementReference _element;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowNodeDragBehavior>? _dotNetRef;
    private IJSObjectReference? _handle;
    private INodeComponent? _subscribedNode;
    private bool _ownsModule;

    // 指针拖拽本节点期间为真。拖拽中包装元素位置归 JS（即时、利于合成器），所以 Anchor 的 PropertyChanged 处理器在拖拽中不能重新定位或重渲染 —— 那会每帧把节点弹回陈旧的 .NET 值。
    private bool _isDragging;

    // 手势会话号与拒绝标记：晚到的旧会话帧不碰模型；被拒绝的 Move 立刻清掉 _isDragging，不把节点卡在拖拽态。
    private long _dragSession;
    private bool _dragRejected;
    private NodeMoveGesture? _moveGesture;

    internal bool IsDragging => _isDragging;

    // 尺寸归节点自己：模块尚未就绪时先记下，OnAfterRender 拿到模块后补一次；不请求表面重渲染。
    // 首帧的 WrapperStyle 已带 SizeStyle，所以初始为 false —— 首帧后不额外多一次 setNodeSize。
    private bool _sizeDirty;

    // 最近一次已同步到 DOM（或已由节点帧盖章）的几何：虚拟化 tick 每 100ms 对每个可见节点无条件重发
    // Anchor/Size，值没变时不做任何 JS 调用。
    private double _syncedAnchorX, _syncedAnchorY;
    private int _syncedAnchorLayer;
    private bool _hasSyncedAnchor;
    private double _syncedWidth, _syncedHeight;
    private bool _hasSyncedSize;

    // 已向表面登记设计宽度的节点与宽度值：节点或参数变化时先注销旧的。
    private INodeComponent? _registeredNode;
    private double _registeredWidth;

    /// <summary>
    /// Stable per-node id rendered as <c>data-veloxdev-node-id</c> so the surface's JS
    /// <c>applySurfaceFrame</c> can map a collapsed-geometry entry to this exact wrapper
    /// (reference-stable across re-renders, like the slot ids).
    /// </summary>
    private string? NodeId => Node is null ? null : WorkflowRuntimeIds.Get(Node);

    // 指针包里的图层（Position.Layer）：与 anchor 图层一致，JS 读它随输入路由交回。
    internal string NodeLayer => (Node?.Anchor.Layer ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private string WrapperStyle
    {
        get
        {
            var anchor = Node?.Anchor;
            var position = anchor is null
                ? "position:absolute;left:0px;top:0px;"
                : $"position:absolute;left:{anchor.Horizontal.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}px;top:{anchor.Vertical.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}px;z-index:{anchor.Layer + 2 + (AboveSelectionBlocker ? 5000 : 0)};";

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

            RememberGeometry();
        }

        SyncDesignWidthRegistration();
    }

    // 把卡片设计宽度同步给表面（帧构建器据此算 cardScale）；节点/宽度变化时替换登记。
    private void SyncDesignWidthRegistration()
    {
        if (Surface is null)
        {
            _registeredNode = null;
            return;
        }

        if (_registeredNode is not null
            && (!ReferenceEquals(_registeredNode, Node)
                || Math.Abs(_registeredWidth - DesignWidth) > 1e-6d))
        {
            Surface.UnregisterDesignWidth(_registeredNode);
            _registeredNode = null;
        }

        if (Node is { } node && double.IsFinite(DesignWidth) && DesignWidth > 0d)
        {
            Surface.RegisterDesignWidth(node, DesignWidth);
            _registeredNode = node;
            _registeredWidth = DesignWidth;
        }
    }

    private void RememberGeometry()
    {
        if (Node is not { } node)
        {
            _hasSyncedAnchor = false;
            _hasSyncedSize = false;
            return;
        }

        var anchor = node.Anchor;
        _syncedAnchorX = anchor.Horizontal;
        _syncedAnchorY = anchor.Vertical;
        _syncedAnchorLayer = anchor.Layer;
        _hasSyncedAnchor = true;

        var size = node.Size;
        _syncedWidth = size.Width;
        _syncedHeight = size.Height;
        _hasSyncedSize = true;
    }

    private void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(INodeComponent.Anchor))
        {
            if (Node is { } anchored)
            {
                var anchor = anchored.Anchor;
                if (_hasSyncedAnchor
                    && _syncedAnchorX == anchor.Horizontal
                    && _syncedAnchorY == anchor.Vertical
                    && _syncedAnchorLayer == anchor.Layer)
                {
                    return;
                }

                _syncedAnchorX = anchor.Horizontal;
                _syncedAnchorY = anchor.Vertical;
                _syncedAnchorLayer = anchor.Layer;
                _hasSyncedAnchor = true;
            }

            // 缩放时每个节点的折叠由表面的 applySurfaceFrame 同步盖章（与滚动/平移原子）；这里让位，避免逐节点 setNodePosition 抢先到浏览器、画出错位的包装元素。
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
            if (Node is { } sized)
            {
                var size = sized.Size;
                if (_hasSyncedSize && _syncedWidth == size.Width && _syncedHeight == size.Height)
                {
                    return;
                }

                _syncedWidth = size.Width;
                _syncedHeight = size.Height;
                _hasSyncedSize = true;
            }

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
        _ = _module.InvokeVoidAsync("setNodeSize", _element, size.Width, size.Height, DesignWidth);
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

        var prevented = WorkflowSurfaceBehavior.RouteComponentPress(tree, node, localX, localY, button, modifiers);
        if (!prevented)
        {
            _moveGesture?.Commit();
            _moveGesture = NodeMoveGesture.Begin(tree, node);
        }
        return prevented;
    }

    /// <summary>
    /// Applies one drag delta to the node and returns the authoritative node/link frame for the gesture session.
    /// </summary>
    /// <param name="dx">Horizontal drag delta in view-space pixels.</param>
    /// <param name="dy">Vertical drag delta in view-space pixels.</param>
    /// <param name="measuredSlots">Optional measured slot centers as <c>[slotId, x, y]</c> entries.</param>
    /// <param name="dragSession">Monotonic gesture session; zero keeps the legacy unstamped call shape.</param>
    /// <returns>
    /// The frame carrying the node geometry, affected links and drag metadata, or <see langword="null"/> when the
    /// delta is zero or belongs to an older/ended session.
    /// </returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? OnNodeDrag(double dx, double dy, string[][]? measuredSlots = null, long dragSession = 0)
    {
        if (Node is not { } node || (dx == 0 && dy == 0))
        {
            return null;
        }

        if (dragSession != 0)
        {
            if (dragSession < _dragSession)
            {
                return null;
            }

            if (dragSession > _dragSession)
            {
                _dragSession = dragSession;
                _dragRejected = false;
            }
            else if (_dragRejected || !_isDragging)
            {
                // 本次手势已被拒绝或已结束：同一会话的晚到帧不再改模型。
                return null;
            }
        }
        else
        {
            _dragRejected = false;
        }

        _isDragging = true;
        var before = node.Anchor;
        var accepted = false;
        if (node.GetHelper() is INodeDeltaMove delta)
        {
            delta.MoveBy(dx, dy);
            accepted = !SameAnchor(before, node.Anchor);
        }
        else
        {
            var offset = new Offset(dx, dy);
            if (node.MoveCommand.CanExecute(offset))
            {
                node.MoveCommand.Execute(offset);
                accepted = !SameAnchor(before, node.Anchor);
            }
        }

        var sessionId = dragSession == 0 ? _dragSession : dragSession;
        if (!accepted)
        {
            // 移动被拒：立刻退出拖拽态，并把未变动的权威几何交回 JS 回滚本地 DOM。
            _isDragging = false;
            _dragRejected = true;
            return Surface?.BuildNodeDragFrame(node, null, new WorkflowNodeDragFrame
            {
                SessionId = sessionId,
                NodeId = NodeId ?? string.Empty,
                Accepted = false,
                Active = false,
            });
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

        // 返回权威节点几何 + 相连连线的整帧：JS 用来校正本地乐观位移，被拒绝的 Move 也会因此回滚。
        var frame = Surface?.BuildNodeDragFrame(node, overrides, new WorkflowNodeDragFrame
        {
            SessionId = sessionId,
            NodeId = NodeId ?? string.Empty,
            Accepted = true,
            Active = true,
        });

        // 这一帧带的实测槽位也喂给布局流水线（只写锚点；连线几何已在帧里），不再多推一次连线帧。
        if (frame is not null && measuredSlots is { Length: > 0 })
        {
            Surface?.ApplyDragSlotMeasurement(node, measuredSlots, frame.FrameId);
        }

        return frame;
    }

    /// <summary>
    /// Ends the drag gesture and returns the authoritative end frame that snaps the wrapper to the model anchor.
    /// </summary>
    /// <param name="dragSession">Monotonic gesture session; zero keeps the legacy unstamped call shape.</param>
    /// <returns>The authoritative end frame, or <see langword="null"/> when no surface frame is available.</returns>
    [JSInvokable]
    public WorkflowSurfaceFrame? OnNodeDragEnd(long dragSession = 0)
    {
        if (dragSession != 0)
        {
            if (dragSession < _dragSession)
            {
                return null;
            }

            if (dragSession > _dragSession)
            {
                _dragSession = dragSession;
            }
        }

        _isDragging = false;
        _dragRejected = false;
        var sessionId = dragSession == 0 ? _dragSession : dragSession;
        var gesture = _moveGesture;
        _moveGesture = null;
        gesture?.Commit();

        // 把包装元素吸附到最终的 .NET 锚点（帧覆盖节点几何与相连连线），与撤销/重做和序列化保持一致。
        if (Surface?.BuildNodeDragFrame(Node, null, new WorkflowNodeDragFrame
            {
                SessionId = sessionId,
                NodeId = NodeId ?? string.Empty,
                Accepted = true,
                Active = false,
            }) is { } frame)
        {
            return frame;
        }

        SyncPosition();
        return null;
    }

    private static bool SameAnchor(Anchor left, Anchor right)
        => SameCoordinate(left.Horizontal, right.Horizontal)
           && SameCoordinate(left.Vertical, right.Vertical)
           && left.Layer == right.Layer;

    private static bool SameCoordinate(double left, double right)
        => (double.IsNaN(left) && double.IsNaN(right)) || left == right;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var gesture = _moveGesture;
        _moveGesture = null;
        gesture?.Commit();
        if (_subscribedNode is INotifyPropertyChanged npc)
        {
            npc.PropertyChanged -= OnNodePropertyChanged;
        }

        if (_registeredNode is not null)
        {
            Surface?.UnregisterDesignWidth(_registeredNode);
            _registeredNode = null;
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
