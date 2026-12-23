using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using VeloxDev.MVVM;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;

namespace Demo.ViewModels;

/// <summary>One draggable node type in the node tool tree.</summary>
public sealed partial class NodeToolItem
{
    private bool _isSelected;

    internal NodeToolItem(
        string title,
        string description,
        string accent,
        double width,
        double height,
        Func<NodeToolItem, INodeComponent> factory)
    {
        Title = title;
        Description = description;
        Accent = accent;
        Width = width;
        Height = height;
        Factory = factory;
    }

    /// <summary>Whether this row is selected in the node tool tree.</summary>
    [VeloxProperty] public partial bool IsSelected { get; set; }

    /// <summary>The tool's display name.</summary>
    public string Title { get; }

    /// <summary>One line describing what the created node does.</summary>
    public string Description { get; }

    /// <summary>The accent colour as a hex string.</summary>
    public string Accent { get; }

    /// <summary>Default width of the created node, in world units.</summary>
    public double Width { get; }

    /// <summary>Default height of the created node, in world units.</summary>
    public double Height { get; }

    /// <summary>Default size as shown in the tool row.</summary>
    public string SizeText => $"{Width:0} × {Height:0}";

    /// <summary>Tooltip for the tool row.</summary>
    public string ToolTipText => $"{Title} — {Description}\n按住拖到画布，松手创建（默认 {Width:0} × {Height:0}）";

    internal Func<NodeToolItem, INodeComponent> Factory { get; }
}

/// <summary>A category of node tools in the node tool tree.</summary>
public sealed partial class NodeToolGroup
{
    private bool _isSelected;

    internal NodeToolGroup(string title, params NodeToolItem[] items)
    {
        Title = title;
        Items = new ObservableCollection<NodeToolItem>(items);
    }

    /// <summary>Whether this branch row is selected in the node tool tree.</summary>
    [VeloxProperty] public partial bool IsSelected { get; set; }

    /// <summary>The category heading.</summary>
    public string Title { get; }

    /// <summary>The tools under this category.</summary>
    public ObservableCollection<NodeToolItem> Items { get; }

    /// <summary>How many tools the category holds.</summary>
    public string CountText => $"{Items.Count}";
}

/// <summary>
/// The node tool tree's view model: the catalogue of creatable node types and the drag-and-drop session
/// that turns one of them into a node on the workflow canvas.
/// </summary>
/// <remarks>
/// Every leg of the gesture comes from the tree's <see cref="IInputEvents"/> relay. Pressing a tool row is a
/// left press on the host plus the row's two-way <see cref="NodeToolItem.IsSelected"/> selection; moving,
/// leaving and releasing are delivered in canvas-local, scale-collapsed coordinates. The drop anchor converts
/// back to the world frame with <see cref="Anchor.Expand"/> and the ghost size uses <see cref="Size.Collapse"/>,
/// the same pair node views render through. The drop area is the tree helper's <see cref="ITreeHelper.Viewport"/>.
/// </remarks>
public sealed partial class NodeToolboxViewModel : IDisposable
{
    private const double DragThreshold = 4d;
    private const double GhostApplyIntervalMs = 1000d / 60d;
    private const string ReadyStatus = "按住工具项拖到画布，松手创建";

    private readonly ITreeComponent _tree;
    private readonly IInputEvents? _input;
    private readonly Stopwatch _ghostClock = new();
    private bool _hasPendingGhost;
    private double _pendingGhostX;
    private double _pendingGhostY;
    private NodeToolItem? _picked;
    private bool _leftPressed;
    private bool _hasAnchor;
    private bool _dragStarted;
    private double _anchorX;
    private double _anchorY;
    private double _dropWorldX;
    private double _dropWorldY;

    private NodeToolItem? _activeTool;
    private bool _isDragging;
    private bool _isOverDropTarget;
    private bool _isGhostVisible;
    private double _ghostLeft;
    private double _ghostTop;
    private double _ghostWidth;
    private double _ghostHeight;
    private double _activeWidth;
    private double _activeHeight;
    private string _activeTitle = string.Empty;
    private string _activeDescription = string.Empty;
    private string _activeAccent = "#94A3B8";
    private string _statusText = ReadyStatus;

    /// <summary>Creates the toolbox for <paramref name="tree"/> and subscribes to its input relay.</summary>
    public NodeToolboxViewModel(ITreeComponent tree)
    {
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        Groups = BuildGroups();
        foreach (var group in Groups)
        {
            foreach (var item in group.Items) item.PropertyChanged += OnToolItemPropertyChanged;
        }

        if (tree.GetHelper() is IInputEvents input)
        {
            _input = input;
            input.Input.PointerPressed += OnPointerPressed;
            input.Input.PointerMoved += OnPointerMoved;
            input.Input.PointerReleased += OnPointerReleased;
            input.Input.PointerExited += OnPointerExited;
        }
    }

    /// <summary>Raised after the drop has created and attached a node to the tree.</summary>
    public event Action<INodeComponent>? NodeCreated;

    /// <summary>The categories and tools shown by the node tool tree.</summary>
    public ObservableCollection<NodeToolGroup> Groups { get; }

    /// <summary>The tool currently being dragged, or <see langword="null"/>.</summary>
    [VeloxProperty] public partial NodeToolItem? ActiveTool { get; private set; }

    /// <summary>Whether the pointer has passed the drag threshold with a selected tool.</summary>
    [VeloxProperty] public partial bool IsDragging { get; private set; }

    /// <summary>Whether the pointer is currently over the visible canvas area.</summary>
    [VeloxProperty] public partial bool IsOverDropTarget { get; private set; }

    /// <summary>Whether the canvas ghost preview should be shown.</summary>
    [VeloxProperty] public partial bool IsGhostVisible { get; private set; }

    /// <summary>Ghost left edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double GhostLeft { get; private set; }

    /// <summary>Ghost top edge in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double GhostTop { get; private set; }

    /// <summary>Ghost width in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double GhostWidth { get; private set; }

    /// <summary>Ghost height in canvas-local (collapsed) coordinates.</summary>
    [VeloxProperty] public partial double GhostHeight { get; private set; }

    /// <summary>Design width of the active tool's card inside the ghost preview.</summary>
    [VeloxProperty] public partial double ActiveWidth { get; private set; }

    /// <summary>Design height of the active tool's card inside the ghost preview.</summary>
    [VeloxProperty] public partial double ActiveHeight { get; private set; }

    /// <summary>Title shown on the ghost preview card.</summary>
    [VeloxProperty] public partial string ActiveTitle { get; private set; }

    /// <summary>Description shown on the ghost preview card.</summary>
    [VeloxProperty] public partial string ActiveDescription { get; private set; }

    /// <summary>Accent colour of the ghost preview card as a hex string.</summary>
    [VeloxProperty] public partial string ActiveAccent { get; private set; }

    /// <summary>The one-line status shown under the tool tree.</summary>
    [VeloxProperty] public partial string StatusText { get; private set; }

    /// <summary>Cancels any pending drag and returns the toolbox to its idle state.</summary>
    public void Cancel()
    {
        _leftPressed = false;
        _picked = null;
        _hasAnchor = false;
        _dragStarted = false;
        _hasPendingGhost = false;
        _ghostClock.Reset();
        IsDragging = false;
        IsOverDropTarget = false;
        IsGhostVisible = false;
        ActiveTool = null;
        ClearSelection();
        StatusText = ReadyStatus;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var group in Groups)
        {
            foreach (var item in group.Items) item.PropertyChanged -= OnToolItemPropertyChanged;
        }

        if (_input is null) return;

        _input.Input.PointerPressed -= OnPointerPressed;
        _input.Input.PointerMoved -= OnPointerMoved;
        _input.Input.PointerReleased -= OnPointerReleased;
        _input.Input.PointerExited -= OnPointerExited;
    }

    // TreeViewItem 的双向 IsSelected 绑定把「点了哪一行」写回工具项；按下来自抽象输入路由，
    // 清掉上一次选中后 TreeViewItem 会重新选中被点的行，再点同一行也能触发选中变更。
    private void OnToolItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NodeToolItem.IsSelected)) return;
        if (!_leftPressed || sender is not NodeToolItem { IsSelected: true } item) return;
        BeginPick(item);
    }

    private void BeginPick(NodeToolItem tool)
    {
        _picked = tool;
        _hasAnchor = false;
        _dragStarted = false;
        StatusText = $"拖动 {tool.Title} 到画布上松手创建";
    }

    private void ClearSelection()
    {
        foreach (var group in Groups)
        {
            group.IsSelected = false;
            foreach (var item in group.Items) item.IsSelected = false;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Button != MouseButton.Left) return;

        _leftPressed = false;
        if (_picked is not null) Cancel();

        // 冒泡路由的宿主（工具行先于路由选中）把已被选中的工具当作这次按下要拖的工具；
        // 按在画布上时不接管键盘遗留的选中。
        var preselected = IsPointOverCanvas(e.Position.Horizontal, e.Position.Vertical)
            ? null
            : FindSelectedTool();
        ClearSelection();
        _leftPressed = true;
        if (preselected is not null) preselected.IsSelected = true;
    }

    private NodeToolItem? FindSelectedTool()
    {
        foreach (var group in Groups)
        {
            foreach (var item in group.Items)
            {
                if (item.IsSelected) return item;
            }
        }

        return null;
    }

    private void OnPointerMoved(object? sender, PointerMovedEventArgs e)
    {
        if (_picked is null) return;

        double x = e.Position.Horizontal;
        double y = e.Position.Vertical;

        if (!_dragStarted)
        {
            if (!_hasAnchor)
            {
                _hasAnchor = true;
                _anchorX = x;
                _anchorY = y;
                return;
            }

            if (Math.Abs(x - _anchorX) < DragThreshold && Math.Abs(y - _anchorY) < DragThreshold)
            {
                return;
            }

            _dragStarted = true;
            IsDragging = true;
            ActiveTool = _picked;
            ActiveWidth = _picked.Width;
            ActiveHeight = _picked.Height;
            ActiveTitle = _picked.Title;
            ActiveDescription = _picked.Description;
            ActiveAccent = _picked.Accent;
            _ghostClock.Restart();
            _pendingGhostX = x;
            _pendingGhostY = y;
            _hasPendingGhost = true;
            FlushGhost();
            return;
        }

        _pendingGhostX = x;
        _pendingGhostY = y;
        _hasPendingGhost = true;
        if (_ghostClock.Elapsed.TotalMilliseconds >= GhostApplyIntervalMs) FlushGhost();
    }

    private void FlushGhost()
    {
        if (!_hasPendingGhost || _picked is null) return;
        _hasPendingGhost = false;
        _ghostClock.Restart();
        UpdateGhost(_picked, _pendingGhostX, _pendingGhostY);
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Button != MouseButton.Left) return;

        _leftPressed = false;
        if (_picked is null) return;

        if (_dragStarted)
        {
            _pendingGhostX = e.Position.Horizontal;
            _pendingGhostY = e.Position.Vertical;
            _hasPendingGhost = true;
            FlushGhost();
        }

        var tool = _picked;
        bool drop = _dragStarted && IsOverDropTarget;
        double worldX = _dropWorldX;
        double worldY = _dropWorldY;

        Cancel();

        if (drop)
        {
            CreateNode(tool, worldX, worldY);
        }
    }

    private void OnPointerExited(object? sender, PointerExitedEventArgs e)
    {
        // 路由在指针从一个组件换到另一个组件时也会合成 Exited（Target 是刚离开的组件）；
        // 拖过节点不该取消拖动，只有真正离开表面（Target 为 null）才取消。
        if (e.Target is not null) return;

        _leftPressed = false;
        if (_picked is not null) Cancel();
    }

    // 指针位置是画布局部（按 Scale 坍缩过的）坐标：节点 Anchor 的 getter 读的是同一帧，
    // 写入则要用 Expand 回到世界帧；预览尺寸用 Collapse 停在坍缩帧，与节点视图同源。
    private void UpdateGhost(NodeToolItem tool, double x, double y)
    {
        var scale = _tree.Layout.Scale;
        var world = new Anchor(x, y, 0).Expand(scale);
        var collapsed = new Size(tool.Width, tool.Height).Collapse(scale);

        GhostWidth = collapsed.Width;
        GhostHeight = collapsed.Height;
        GhostLeft = x - collapsed.Width / 2d;
        GhostTop = y - collapsed.Height / 2d;
        _dropWorldX = world.Horizontal - tool.Width / 2d;
        _dropWorldY = world.Vertical - tool.Height / 2d;

        bool over = IsPointOverCanvas(x, y);
        IsOverDropTarget = over;
        IsGhostVisible = over;

        StatusText = over
            ? $"松手创建 {tool.Title} · 世界 ({_dropWorldX:0}, {_dropWorldY:0})"
            : $"把 {tool.Title} 拖到画布区域";
    }

    private bool IsPointOverCanvas(double x, double y)
    {
        var viewport = _tree.GetHelper().Viewport;
        return viewport.Width > 0d
               && viewport.Height > 0d
               && x >= viewport.Horizontal
               && x <= viewport.Horizontal + viewport.Width
               && y >= viewport.Vertical
               && y <= viewport.Vertical + viewport.Height;
    }

    private void CreateNode(NodeToolItem tool, double worldX, double worldY)
    {
        var node = tool.Factory(tool);
        node.Anchor = new Anchor(worldX, worldY, 0);
        _tree.CreateNodeCommand.Execute(node);
        StatusText = $"已创建 {tool.Title} · 世界 ({worldX:0}, {worldY:0})";
        NodeCreated?.Invoke(node);
    }

    private static ObservableCollection<NodeToolGroup> BuildGroups()
    {
        var controller = MakeTool(
            "Controller", "启动器 · 编译并驱动整张图", "#6E8BFF", typeof(ControllerViewModel),
            _ => new ControllerViewModel());
        var timer = MakeTool(
            "Timer", "定时源 · 每次触发发出时间戳", "#4FC1FF", typeof(TimerNodeViewModel),
            _ => new TimerNodeViewModel());
        var python = MakeTool(
            "Python Script", "脚本计算 · 运行 Python 并读写 JSON", "#00A7A7", typeof(PythonScriptNodeViewModel),
            _ => CreatePython());
        var selector = MakeTool(
            "Enum Selector", "路由器 · 按枚举值分发分支", "#C99BFF", typeof(EnumSelectorNodeViewModel),
            _ => new EnumSelectorNodeViewModel());

        return
        [
            new NodeToolGroup("控制", controller, timer),
            new NodeToolGroup("计算", python),
            new NodeToolGroup("路由", selector),
        ];
    }

    private static NodeToolItem MakeTool(
        string title, string description, string accent, Type nodeType, Func<NodeToolItem, INodeComponent> factory)
    {
        var size = nodeType.GetCustomAttribute<DefaultSizeAttribute>();
        return new NodeToolItem(
            title,
            description,
            accent,
            size?.Width ?? 240d,
            size?.Height ?? 160d,
            factory);
    }

    private static INodeComponent CreatePython()
    {
        var node = new PythonScriptNodeViewModel { Title = "Python Script" };
        node.InputSlots.SetSelector(new PythonPortProvider { Ports = [new PythonPort("in1")] });
        node.OutputSlots.SetSelector(new PythonPortProvider { Ports = [new PythonPort("out1")] });
        return node;
    }
}
