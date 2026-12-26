using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.AttachedBehaviors;

/// <summary>
/// Blazor analogue of the XAML adapters' <c>WorkflowSlotLayoutBehavior</c> attached property.
/// Measures the on-screen centers of the wrapped slot elements (which expose <c>data-veloxdev-slot-id</c>)
/// and writes them back to each slot's <see cref="ISlotComponent.Anchor"/> in canvas
/// (world) coordinates.
/// </summary>
/// <remarks>
/// The DOM walk stays in JavaScript (<c>initSlotLayout</c>): frame acknowledgements and DOM-only observers
/// send stamped <see cref="SlotMeasurementBatch"/> packets carrying every stamped slot's center, measured
/// state and visibility. This component feeds those packets through <see cref="SlotLayoutPipelineCore"/>
/// (<see cref="SlotLayoutPipelineCore.RequestMeasure(SlotLayoutTrigger)"/> with the layout trigger), so the
/// shared write-back rules — duplicate suppression, the 0.01 sub-pixel tolerance, layer preservation,
/// expected-count visibility and stamp certification — remain owned by Core.
/// </remarks>
public partial class WorkflowSlotLayoutBehavior : ComponentBase, IAsyncDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    /// <summary>Gets or sets the node whose slots should be synchronized.</summary>
    [Parameter]
    public INodeComponent? Node { get; set; }

    /// <summary>Gets or sets whether slot layout synchronization is enabled.</summary>
    [Parameter]
    public bool IsEnabled { get; set; }

    /// <summary>Gets or sets the coordinate host id used for world-coordinate math (reserved).</summary>
    [Parameter]
    public string? CoordinateHostId { get; set; }

    /// <summary>Gets or sets the node content (including slot elements with <c>data-veloxdev-slot-id</c>).</summary>
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // 表面级共享的模块句柄：同一表面上每个节点不再各 import 一次。
    [CascadingParameter]
    private WorkflowJsModuleHandle? SharedModule { get; set; }

    // 表面负责把 Core 算好的连线控制点推给 JS，也是测量批次帧号的来源。
    [CascadingParameter]
    private WorkflowSurfaceBehavior? Surface { get; set; }

    private ElementReference _element;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WorkflowSlotLayoutBehavior>? _dotNetRef;
    private IJSObjectReference? _handle;
    private bool _ownsModule;

    // 测量批次经 Core 流水线写回；身份哈希包含实测中心，指纹相同且上一趟完整时才跳过。
    private SlotLayoutPipelineCore? _pipeline;
    private INodeComponent? _pipelineNode;
    private MeasuredSlotLocator? _locator;
    private AnchorWriteHost? _host;

    // 已向表面登记布局行为的节点：手势起点与拖拽实测要能经同一条测量流水线写回。
    private INodeComponent? _registeredNode;
    private WorkflowSurfaceBehavior? _registeredSurface;

    // 最近接受的带戳批次：旧帧、旧请求或旧表面纪元的晚到批次一律丢弃。
    private long _lastFrameId = -1L;
    private long _lastRequestId = -1L;
    private bool _hasAcceptedStamp;

    private string? NodeId => Node is null ? null : WorkflowRuntimeIds.Get(Node);

    internal long LastAcceptedFrameId => _lastFrameId;
    internal long LastAcceptedRequestId => _lastRequestId;
    internal (double Width, double Height) LastMeasuredNodeSize
        => _host is null ? (0d, 0d) : (_host.Width, _host.Height);
    internal int PipelinePassCount => _locator?.PassCount ?? 0;

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        base.OnParametersSet();

        if (!ReferenceEquals(_pipelineNode, Node))
        {
            StopPipeline();
            ResetStamp();
        }

        SyncRegistration();
    }

    private void SyncRegistration()
    {
        if (ReferenceEquals(_registeredNode, Node) && ReferenceEquals(_registeredSurface, Surface))
        {
            return;
        }

        if (_registeredNode is not null && _registeredSurface is not null)
        {
            _registeredSurface.UnregisterSlotLayout(_registeredNode, this);
        }

        _registeredNode = Node;
        _registeredSurface = Surface;
        if (Node is not null && Surface is not null)
        {
            Surface.RegisterSlotLayout(Node, this);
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
            _handle = await _module.InvokeAsync<IJSObjectReference>(
                "initSlotLayout", _element, _dotNetRef, NodeId, Surface?.Epoch ?? 0);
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
    /// Receives one legacy, unstamped batch of measured slot centers from JavaScript and writes the changed
    /// anchors through the shared pipeline. Kept for clients and tests that predate
    /// <see cref="SlotMeasurementBatch"/>.
    /// </summary>
    /// <param name="batch">Each entry is <c>[slotId, canvasLocalX, canvasLocalY]</c>.</param>
    [JSInvokable]
    public void OnSlotLayoutBatch(string[][] batch)
    {
        if (Node is null || !EnsurePipeline() || batch is null)
        {
            return;
        }

        var parts = new List<ISlotPart>(batch.Length);
        foreach (var entry in batch)
        {
            if (entry.Length < 3)
            {
                continue;
            }

            var id = entry[0];
            // 批次来自测量的 JS，用 toFixed() 格式化、总是 '.' 分隔；若按当前文化解析，逗号小数服务器会把 '.' 当千位分隔符，锚点被静默放错 —— 不抛异常、也不是零。
            if (!double.TryParse(entry[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(entry[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                continue;
            }

            WorkflowRuntimeIds.TryFind<ISlotComponent>(id, out var slot);
            parts.Add(new CachedSlotPart(slot, x, y, isMeasured: true, isVisible: true));
        }

        ApplyParts(parts, parts.Count, pushLinkGeometry: true, updateNodeSize: false,
            hostWidth: 0d, hostHeight: 0d);
    }

    /// <summary>
    /// Receives one stamped batch of DOM slot measurements: rejects it when it answers an older frame,
    /// request, node or surface epoch, then writes the measured anchors through the shared pipeline.
    /// </summary>
    /// <param name="batch">The stamped measurement batch produced by the client.</param>
    [JSInvokable]
    public void OnSlotMeasurementBatch(SlotMeasurementBatch batch) => OnSlotMeasurementBatchCore(batch);

    internal void ApplyBatch(SlotMeasurementBatch batch, bool pushLinkGeometry)
        => OnSlotMeasurementBatchCore(batch, pushLinkGeometry);

    private void OnSlotMeasurementBatchCore(SlotMeasurementBatch batch, bool pushLinkGeometry = true)
    {
        if (Node is null || batch is null || !EnsurePipeline())
        {
            return;
        }

        var nodeId = NodeId;
        if (!string.IsNullOrEmpty(batch.NodeId)
            && nodeId is not null
            && !string.Equals(batch.NodeId, nodeId, StringComparison.Ordinal))
        {
            return;
        }

        var expectedEpoch = Surface?.Epoch ?? 0;
        if (batch.Epoch != expectedEpoch)
        {
            return;
        }

        // 节点已经被更新的节点帧挪过：这一批量的是旧几何。
        if (batch.FrameId < (Surface?.CurrentNodeFrameId(Node) ?? 0L))
        {
            return;
        }

        if (_hasAcceptedStamp
            && (batch.FrameId < _lastFrameId
                || (batch.FrameId == _lastFrameId && batch.RequestId <= _lastRequestId)))
        {
            return;
        }

        _lastFrameId = batch.FrameId;
        _lastRequestId = batch.RequestId;
        _hasAcceptedStamp = true;

        var entries = batch.Slots ?? Array.Empty<SlotMeasurementEntry>();
        var parts = new List<ISlotPart>(entries.Length);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.SlotId))
            {
                continue;
            }

            ISlotComponent? slot = null;
            if (WorkflowRuntimeIds.TryFind<ISlotComponent>(entry.SlotId, out var resolved)
                && resolved is not null
                && ReferenceEquals(resolved.Parent, Node))
            {
                slot = resolved;
            }

            var measured = entry.IsMeasured
                && !double.IsNaN(entry.CanvasLocalX) && !double.IsInfinity(entry.CanvasLocalX)
                && !double.IsNaN(entry.CanvasLocalY) && !double.IsInfinity(entry.CanvasLocalY);
            parts.Add(new CachedSlotPart(
                slot, entry.CanvasLocalX, entry.CanvasLocalY, measured, entry.IsVisible));
        }

        var modelSlotCount = Node.Slots?.Count ?? 0;
        var expected = Math.Max(modelSlotCount, Math.Max(0, batch.ExpectedSlotCount));
        ApplyParts(parts, expected, pushLinkGeometry, updateNodeSize: true,
            batch.HostWidth, batch.HostHeight);
    }

    // 手势按下时实测到的起点：只补这一枚未量过的槽位，再向客户端要一整批完整读数来认证指纹。
    internal bool ApplyMeasuredSlotPoint(ISlotComponent slot, double canvasLocalX, double canvasLocalY)
    {
        if (Node is null || !EnsurePipeline())
        {
            return false;
        }

        var parts = new List<ISlotPart>(1)
        {
            new CachedSlotPart(slot, canvasLocalX, canvasLocalY, isMeasured: true, isVisible: true),
        };
        var expected = Math.Max(Node.Slots?.Count ?? 0, 1);
        ApplyParts(parts, expected, pushLinkGeometry: false, updateNodeSize: false, 0d, 0d);
        RequestClientMeasure();
        return true;
    }

    // 请求客户端现在按当前帧戳重测一次（例如连线起手补写起点后要一份完整批次）。
    internal void RequestClientMeasure()
    {
        if (_handle is null)
        {
            return;
        }

        try
        {
            _ = _handle.InvokeVoidAsync("request");
        }
        catch
        {
        }
    }

    private void ApplyParts(
        IReadOnlyList<ISlotPart> parts, int expected, bool pushLinkGeometry,
        bool updateNodeSize, double hostWidth, double hostHeight)
    {
        if (_pipeline is null || _locator is null || _host is null)
        {
            return;
        }

        if (updateNodeSize
            && !double.IsNaN(hostWidth) && !double.IsInfinity(hostWidth)
            && !double.IsNaN(hostHeight) && !double.IsInfinity(hostHeight)
            && (hostWidth > 0d || hostHeight > 0d))
        {
            _host.UpdateNodeSize(hostWidth, hostHeight);
        }

        _locator.SetParts(parts, expected);
        _host.Wrote = false;

        // 走 Core 的 Layout 触发：帧戳/身份哈希在 Core 里比较，完整的一趟才认证。
        _pipeline.RequestMeasure(SlotLayoutTrigger.Layout);

        // 本次实测的所有可见槽位都在当前折叠缩放下量的：即使锚点数值未变（0.01 容差内），
        // 也更新它们各自的实测缩放，连续缩放的连线预测才不会把旧锚点按新比例重复换算。
        if (Surface is { } surface)
        {
            foreach (var part in parts)
            {
                if (part.IsMeasured)
                {
                    surface.RecordSlotAnchorScale(part.Slot);
                }
            }
        }

        if (!_host.Wrote)
        {
            return;
        }

        // 通知节点其插槽布局变了。消费者按插槽锚点渲染连线，所以这让它们在实时拖拽中立刻重画，而不是等节点自身 Anchor 再变一次。
        if (_pipelineNode is not { } node)
        {
            return;
        }

        node.OnPropertyChanged(nameof(INodeComponent.Anchor));
        if (pushLinkGeometry)
        {
            Surface?.PushLinkGeometryForNode(node);
        }
    }

    private bool EnsurePipeline()
    {
        if (Node is null)
        {
            StopPipeline();
            return false;
        }

        if (_pipeline is not null && ReferenceEquals(_pipelineNode, Node))
        {
            return true;
        }

        StopPipeline();
        _locator = new MeasuredSlotLocator();
        _host = new AnchorWriteHost();
        _pipelineNode = Node;
        _pipeline = new SlotLayoutPipelineCore(
            Node,
            this,
            _locator,
            _host,
            new SlotLayoutConfiguration(null, MeasuredSlotLocator.EnumeratorName, null, null));
        return true;
    }

    private void StopPipeline()
    {
        _pipeline?.Stop();
        _pipeline = null;
        _pipelineNode = null;
        _locator = null;
        _host = null;
    }

    private void ResetStamp()
    {
        _lastFrameId = -1L;
        _lastRequestId = -1L;
        _hasAcceptedStamp = false;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_registeredNode is not null && _registeredSurface is not null)
        {
            _registeredSurface.UnregisterSlotLayout(_registeredNode, this);
        }

        _registeredNode = null;
        _registeredSurface = null;
        StopPipeline();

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

    // 把 JS 已算好的画布局部中心伪装成一枚举器的一项；Core 按声明顺序逐项写回，
    // 因此 0.01 阈值、NaN 首写与层号保留都由流水线负责，本层不再复制一遍。
    private sealed class MeasuredSlotLocator : ISlotPartResolver
    {
        public const string EnumeratorName = "__veloxdev_razor_measured_slots__";

        private IReadOnlyList<ISlotPart> _parts = Array.Empty<ISlotPart>();
        private int _expected;
        private int _identityHash = 17;

        public int PassCount { get; private set; }

        public void SetParts(IReadOnlyList<ISlotPart> parts, int expected)
        {
            _parts = parts;
            _expected = Math.Max(0, expected);
            _identityHash = ComputeIdentity(parts);
        }

        public SlotCoordinateSpace CoordinateSpace => SlotCoordinateSpace.CanvasLocal;

        public ISlotPart? FindNamedSlot(string name) => null;

        public IReadOnlyList<ISlotPart> FindEnumeratedSlots(string name)
        {
            if (!string.Equals(name, EnumeratorName, StringComparison.Ordinal))
            {
                return Array.Empty<ISlotPart>();
            }

            PassCount++;
            return _parts;
        }

        // 非空哨兵：Core 看到坐标宿存在才走 CanvasLocal 分支；这些中心本来就是画布局部坐标。
        public object? ResolveCoordinateHost(string? hostName, Type? hostType) => this;

        public int CountSlots(IReadOnlyList<string> slotNames, IReadOnlyList<string> enumeratorNames)
            => _expected;

        public int ComputeSlotIdentity(
            IReadOnlyList<string> slotNames,
            IReadOnlyList<string> enumeratorNames,
            out int slotCount)
        {
            slotCount = _expected;
            return _identityHash;
        }

        public int? GetChildrenGeneration() => null;

        // 实测读数本身就是这一趟的输入：中心或可见性变了，指纹就该变，Layout 触发才会重跑写回。
        private static int ComputeIdentity(IReadOnlyList<ISlotPart> parts)
        {
            var hash = 17;
            for (var i = 0; i < parts.Count; i++)
            {
                var part = parts[i];
                if (part is not CachedSlotPart cached)
                {
                    hash = unchecked(hash * 31 + (part.Slot is { } slot ? RuntimeHelpers.GetHashCode(slot) : 0));
                    continue;
                }

                var slotHash = cached.Slot is { } component
                    ? RuntimeHelpers.GetHashCode(component)
                    : cached.SlotId is { } id ? StringComparer.Ordinal.GetHashCode(id) : 0;
                hash = unchecked(hash * 31 + slotHash);
                hash = unchecked(hash * 31 + (cached.IsMeasured ? 1 : 0));
                hash = unchecked(hash * 31 + (cached.IsVisible ? 1 : 0));
                if (cached.IsMeasured)
                {
                    hash = unchecked(hash * 31 + BitConverter.DoubleToInt64Bits(cached.X).GetHashCode());
                    hash = unchecked(hash * 31 + BitConverter.DoubleToInt64Bits(cached.Y).GetHashCode());
                }
            }

            return hash;
        }
    }

    private sealed class CachedSlotPart : ISlotPart, ISlotPartVisibility
    {
        // 旧签名保留给反射契约测试与兼容：默认就是「已量、可见」的实测部件。
        public CachedSlotPart(ISlotComponent? slot, double x, double y)
            : this(slot, x, y, isMeasured: true, isVisible: true)
        {
        }

        public CachedSlotPart(ISlotComponent? slot, double x, double y, bool isMeasured, bool isVisible)
        {
            Slot = slot;
            X = x;
            Y = y;
            IsMeasured = isMeasured;
            IsVisible = isVisible;
            SlotId = slot is null ? null : WorkflowRuntimeIds.Get(slot);
        }

        public ISlotComponent? Slot { get; }

        public string? SlotId { get; }

        public double X { get; }

        public double Y { get; }

        public bool IsMeasured { get; }

        public bool IsVisible { get; }

        public SlotCenter? MeasureCenter(object? relativeTo) => IsMeasured ? new(X, Y) : null;
    }

    private sealed class AnchorWriteHost : ISlotMeasurementHost
    {
        public bool Wrote { get; set; }

        public double Width { get; private set; }

        public double Height { get; private set; }

        public void UpdateNodeSize(double width, double height)
        {
            Width = width;
            Height = height;
        }

        public (double Width, double Height) ReadNodeSize() => (Width, Height);

        public Anchor ReadAnchor(ISlotComponent slot) => slot.Anchor;

        public void WriteAnchor(ISlotComponent slot, Anchor anchor)
        {
            slot.Anchor = anchor;
            Wrote = true;
        }

        public void InvalidateMeasure()
        {
        }

        public bool Post(Action flush) => false;
    }
}
