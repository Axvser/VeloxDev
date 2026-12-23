using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using System.Collections.Specialized;
using System.ComponentModel;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.SubAgents;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem.Input;

namespace Demo.Components.Pages;

public partial class Workflow : ComponentBase, IDisposable
{
    [Inject]
    private IJSRuntime JS { get; set; } = null!;

    // 无虚拟列表的宿主按窗口渲染：DOM 的大小必须有上限，否则每条流式片段都要重排整篇对话。
    private const int ChatWindow = 400;
    private const int OutputWindow = 600;

    private WorkflowDemoSession? _session;
    private string _agentMessage = "";
    private bool _useStreaming = true;

    // ── Workbench shell state ──────────────────────────────────────────────
    // The activity bar owns which sidebar page and which inspector page is on. The main
    // area has its own two tabs. On a narrow viewport the side panels become overlays,
    // and the mobile-* flags say whether one is currently shown — on the desktop CSS
    // keeps both panels visible regardless of them.
    private string _sidebarView = "explorer";
    private string _mainTab = "canvas";
    private string _inspectorTab = "properties";
    private bool _mobileSidebarOpen;
    private bool _mobileInspectorOpen;

    private string SidebarTitle => _sidebarView switch
    {
        "run" => "运行",
        "mcp" => "MCP 服务器",
        _ => "资源管理器",
    };

    private void SelectSidebarView(string view)
    {
        // The output activity is a main-area tab in the final shell, not a sidebar page.
        if (view == "output")
        {
            SelectMainTab("output");
            _mobileSidebarOpen = false;
            return;
        }

        if (_sidebarView == view && _mobileSidebarOpen)
        {
            _mobileSidebarOpen = false;
            return;
        }

        _sidebarView = view;
        _mobileSidebarOpen = true;
    }

    private void SelectMainTab(string tab)
    {
        _mainTab = tab;
        if (tab == "output") _scrollExecPending = true;
        _mobileSidebarOpen = false;
    }

    /// <summary>Bottom activity entry: sets the inspector tab, or closes the overlay when it is already open.</summary>
    private void SelectInspectorFromActivity(string tab)
    {
        if (_inspectorTab == tab && _mobileInspectorOpen)
        {
            _mobileInspectorOpen = false;
            return;
        }

        _inspectorTab = tab;
        _mobileInspectorOpen = true;
        if (tab == "agent") EnsureSubAgents();
    }

    /// <summary>Panel-header tab click: always selects, never toggles.</summary>
    private void SelectInspectorTab(string tab)
    {
        _inspectorTab = tab;
        if (tab == "agent") EnsureSubAgents();
    }

    private void CloseMobilePanels()
    {
        _mobileSidebarOpen = false;
        _mobileInspectorOpen = false;
    }

    private VeloxDev.AI.MCP.McpStatusViewModel? McpStatus
        => (_session?.Tree.GetHelper() as AgentHelper)?.Mcp.Status;

    // 运行控制卡片对闸门状态的显示——空闲 / 已暂停 / …
    // Session-scoped: rebuilt on Reset / Load by SubscribeSession.
    private AgentPermissions _permissionMode = AgentPermissionGroups.Default;

    private static IReadOnlyList<AgentPermissions> PermissionGroups => AgentPermissionGroups.All;

    // ── Link selection ─────────────────────────────────────────────────────
    // 菜单的接线整个在表面组件里（右键入口、定位、开合上报）；页面只读它选中的那条线，画选中态。
    private WorkflowSurfaceBehavior? _surface;

    // ── Element list (nodes / slots / links loaded from the tree) ──────────
    // 列表状态在共享目录里，与 WPF / Avalonia 的完整 Demo 是同一份；页面只渲染它、把 Locate / Delete
    // 转给目录。目录在构造时捕获渲染器的同步上下文，所以它的 Changed 是在渲染线程上发出的。
    private WorkflowElementCatalog? _elements;
    private WorkflowElementKind _elementTab;
    private string _elementStatus = "";
    private DotNetObjectReference<Workflow>? _toolboxReference;
    private bool _groupMenuOpen;
    private double _groupMenuX;
    private double _groupMenuY;

    /// <summary>The list backing the selected tab of the element panel.</summary>
    private IReadOnlyList<WorkflowElementEntry> ElementRows => _elements is not { } elements
        ? []
        : _elementTab switch
        {
            WorkflowElementKind.Slot => elements.Slots,
            WorkflowElementKind.Link => elements.Links,
            _ => elements.Nodes,
        };

    // ── Minimap / view state ───────────────────────────────────────────────
    private bool _minimapVisible = true;

    // ── Rendering / auto-scroll ────────────────────────────────────────────
    private bool _renderPending;
    private bool _renderAgain;
    private bool _scrollExecPending;
    private bool _scrollAgentPending;
    private bool _disposed;

    // ── Agent sub-agents ───────────────────────────────────────────────────
    private SubAgentTreeViewModel? _subAgentTree;
    private INotifyPropertyChanged? _subAgentNotifier;
    private System.Threading.Timer? _subAgentTick;

    private string ZoomText
    {
        get
        {
            var scale = _session?.Tree.Layout.Scale.Horizontal ?? 1d;
            return scale > 0
                ? $"{Math.Round(100d / scale):0}%"
                : "—";
        }
    }

    // ── Agent interaction modals (RequestSelection / RequestConfirmation) ──
    private SelectionRequest? _selection;
    private ConfirmationRequest? _confirmation;

    /// <summary>Active <c>RequestSelection</c> dialog state; rendered by Workflow.razor and
    /// completed by the user's buttons. <see cref="Completion"/> unblocks the Agent tool call.</summary>
    private sealed class SelectionRequest
    {
        public string Prompt = "";
        public string[] Options = [];
        public bool AllowMultiSelect;
        public string FreeTextPrompt = "";
        public string FreeText { get; set; } = "";
        public string? SelectedOption;
        public bool[] Checked = [];
        public TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Active <c>RequestConfirmation</c> dialog state.</summary>
    private sealed class ConfirmationRequest
    {
        public string OperationKey = "";
        public string Description = "";
        public AgentConfirmationResult Result;
        public TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    protected override void OnInitialized()
    {
        _session = WorkflowDemoSession.Create();
        HookLinkKeys(_session.Tree);
        // Born on this component's own synchronization context: the catalog marshals its rebuilds to the
        // context it captured, so it has to be constructed where the page renders.
        _elements = new WorkflowElementCatalog(_session.Tree);
        _elements.Changed += OnElementsChanged;
        SubscribeSession();
    }

    private void SubscribeSession()
    {
        if (_session is null) return;
        // 换树（Reset / Load）都走这里，面板因此总挂着屏幕上那棵树。
        _elements?.SetTree(_session.Tree);
        _session.Tree.Nodes.CollectionChanged += OnNodesOrLinksChanged;
        _session.Tree.Links.CollectionChanged += OnNodesOrLinksChanged;
        // 可见元素数跟着虚拟化集合走；表面滚动时它才会变，所以侧栏要自己订这一份。
        _session.Tree.GetHelper().VisibleItems.CollectionChanged += OnVisibleItemsChanged;
        _session.Controller.PropertyChanged += OnControllerPropertyChanged;
        // The workbench status bar reads IsWorkflowRunning, and both panels read SelectedElement.
        _session.Tree.PropertyChanged += OnTreePropertyChanged;
        _session.Tree.NodeSelection.SelectionChanged += OnNodeSelectionChanged;
        if (_session.Tree.NodeSelection is INotifyPropertyChanged selectionNotify)
            selectionNotify.PropertyChanged += OnNodeSelectionPropertyChanged;
        // The run manager and the output header follow the shared run catalog.
        _session.Tree.Runs.Changed += OnRunsChanged;
        _session.Tree.ExecutionLog.CollectionChanged += OnExecutionLogChanged;
        _session.Tree.AgentLog.CollectionChanged += OnAgentLogChanged;
        _session.Tree.CompiledStructure.CollectionChanged += OnCompiledStructureChanged;
        if (_session.Tree.Layout is INotifyPropertyChanged lp)
            lp.PropertyChanged += OnLayoutPropertyChanged;
        if (_session.Tree.GetHelper() is AgentHelper helper)
        {
            helper.Mcp.Status.PropertyChanged += OnMcpStatusChanged;
            // Wire the Agent's interaction tools to the page's modal UI. The tool call is
            // marshalled onto the renderer's SynchronizationContext, so these handlers can touch
            // component state directly; the modal blocks the tool until the user answers.
            helper.SelectionHandler = ShowSelectionAsync;
            helper.ConfirmationHandler = ShowConfirmationAsync;
            _ = helper.LoadMcpServersAsync();
            // 勾选的初值：会话级设置，跟着刚挂上的这棵树的 helper 走。
            _permissionMode = helper.Config.Permissions;
            AttachSubAgents(helper);
        }
        _useStreaming = _session.Tree.UseStreamingAgentResponse;
        // 跟着会话一起订：OnInitialized / Reset / Load 三处换树都走这里，探针因此总落在屏幕上那棵树。
        VetoFrameworkGestures(_session.Tree);
        if (_session.Tree.Toolbox is INotifyPropertyChanged toolbox)
            toolbox.PropertyChanged += OnToolboxPropertyChanged;
    }

    private void UnsubscribeSession()
    {
        if (_session is null) return;
        _session.Tree.Nodes.CollectionChanged -= OnNodesOrLinksChanged;
        _session.Tree.Links.CollectionChanged -= OnNodesOrLinksChanged;
        _session.Tree.GetHelper().VisibleItems.CollectionChanged -= OnVisibleItemsChanged;
        _session.Controller.PropertyChanged -= OnControllerPropertyChanged;
        _session.Tree.PropertyChanged -= OnTreePropertyChanged;
        _session.Tree.NodeSelection.SelectionChanged -= OnNodeSelectionChanged;
        if (_session.Tree.NodeSelection is INotifyPropertyChanged selectionNotify)
            selectionNotify.PropertyChanged -= OnNodeSelectionPropertyChanged;
        _session.Tree.Runs.Changed -= OnRunsChanged;
        _session.Tree.ExecutionLog.CollectionChanged -= OnExecutionLogChanged;
        _session.Tree.AgentLog.CollectionChanged -= OnAgentLogChanged;
        _session.Tree.CompiledStructure.CollectionChanged -= OnCompiledStructureChanged;
        if (_session.Tree.Layout is INotifyPropertyChanged lp)
            lp.PropertyChanged -= OnLayoutPropertyChanged;
        if (_session.Tree.GetHelper() is AgentHelper helper)
        {
            helper.SelectionHandler = null;
            helper.ConfirmationHandler = null;
            helper.Mcp.Status.PropertyChanged -= OnMcpStatusChanged;
        }
        if (_session.Tree.Toolbox is INotifyPropertyChanged toolbox)
            toolbox.PropertyChanged -= OnToolboxPropertyChanged;
        DetachSubAgents();
    }

    private void OnMcpStatusChanged(object? sender, PropertyChangedEventArgs e) => QueueRender();

    // ── Node tool tree (drag a tool onto the canvas to create a node) ─────
    private void OnToolboxPropertyChanged(object? sender, PropertyChangedEventArgs e) => QueueRender();

    private static string Num(double value)
        => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private async Task OnToolPointerDown(NodeToolItem item, Microsoft.AspNetCore.Components.Web.PointerEventArgs e)
    {
        if (_session is null || e.Button != 0) return;

        foreach (var group in _session.Tree.Toolbox.Groups)
        {
            foreach (var tool in group.Items)
                tool.IsSelected = ReferenceEquals(tool, item);
        }

        _toolboxReference ??= DotNetObjectReference.Create(this);
        try
        {
            await JS.InvokeVoidAsync("veloxToolbox.start", _toolboxReference, e.PointerId);
        }
        catch
        {
            // Pointer capture is an enhancement; the routed press below still arms the drag.
        }

        if (_surface is not null)
        {
            await _surface.RoutePointerAsync(
                SurfacePointerKind.Pressed, e.ClientX, e.ClientY,
                VeloxDev.WorkflowSystem.Input.MouseButton.Left,
                modifiers: ToInputModifiers(e));
        }
    }

    [JSInvokable]
    public async Task OnToolboxPointerMove(double clientX, double clientY)
    {
        if (_surface is not null)
            await _surface.RoutePointerAsync(SurfacePointerKind.Moved, clientX, clientY);
    }

    [JSInvokable]
    public async Task OnToolboxPointerUp(double clientX, double clientY)
    {
        if (_surface is not null)
        {
            // Land the preview on the release point before the drop is decided: the rAF-coalesced
            // moves may lag one frame behind pointerup.
            await _surface.RoutePointerAsync(SurfacePointerKind.Moved, clientX, clientY);
            await _surface.RoutePointerAsync(
                SurfacePointerKind.Released, clientX, clientY,
                VeloxDev.WorkflowSystem.Input.MouseButton.Left);
        }
        await InvokeAsync(StateHasChanged);
    }

    [JSInvokable]
    public Task OnToolboxPointerCancel()
    {
        _session?.Tree.Toolbox.Cancel();
        return InvokeAsync(StateHasChanged);
    }

    private static InputModifiers ToInputModifiers(Microsoft.AspNetCore.Components.Web.PointerEventArgs e)
    {
        var modifiers = InputModifiers.None;
        if (e.CtrlKey) modifiers |= InputModifiers.Control;
        if (e.ShiftKey) modifiers |= InputModifiers.Shift;
        if (e.AltKey) modifiers |= InputModifiers.Alt;
        if (e.MetaKey) modifiers |= InputModifiers.Meta;
        return modifiers;
    }

    private async Task ReloadMcpAsync()
    {
        if (_session?.Tree.GetHelper() is AgentHelper helper)
        {
            await helper.LoadMcpServersAsync();
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>Recomposes the granted flags from the checked groups and applies them at runtime.</summary>
    private void OnPermissionGroupChanged(AgentPermissions group, ChangeEventArgs e)
    {
        if (_session?.Tree.GetHelper() is not AgentHelper helper) return;

        var granted = helper.Config.Permissions;
        if (e.Value is true) granted |= group;
        else granted &= ~group;

        _permissionMode = granted;
        helper.Config.Permissions = granted;
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // ActualSize and Scale drive the status bar (element counts and zoom). ViewportOffset is
        // written by the surface on every scroll — re-rendering the page for it would re-render
        // the whole tree each frame.
        if (e.PropertyName is nameof(CanvasLayout.ActualSize) or nameof(CanvasLayout.Scale))
            QueueRender();
    }

    // 树/连线的重渲染归表面组件；页面订阅只是为了让状态栏的计数与编译分段跟着变。
    private void OnNodesOrLinksChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => QueueRender();

    private void OnVisibleItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => QueueRender();

    private void OnControllerPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => QueueRender();

    private void OnNodeSelectionChanged() => QueueRender();

    private void OnNodeSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e) => QueueRender();

    private async Task OnCanvasContextMenu(MouseEventArgs e)
    {
        if (_session is null) return;
        var selection = _session.Tree.NodeSelection;
        if (!selection.IsFrameVisible) return;

        var inside = await JS.InvokeAsync<bool>(
            "workflowCanvasContext",
            "wf-canvas", e.ClientX, e.ClientY,
            selection.FrameLeft, selection.FrameTop, selection.FrameWidth, selection.FrameHeight);
        if (!inside) return;

        _groupMenuX = e.ClientX;
        _groupMenuY = e.ClientY;
        _groupMenuOpen = true;
        StateHasChanged();
    }

    private void CloseGroupMenu() => _groupMenuOpen = false;

    private async Task DeleteGroupAsync()
    {
        _groupMenuOpen = false;
        if (_session is null) return;
        var count = _session.Tree.NodeSelection.DeleteSelected();
        _elementStatus = $"已删除 {count} 个选中节点";
        await InvokeAsync(StateHasChanged);
    }

    private async Task ForkGroupAsync()
    {
        _groupMenuOpen = false;
        if (_session is null) return;
        var (nodes, links) = _session.Tree.NodeSelection.ForkSelected();
        _elementStatus = $"已 Fork {nodes} 个节点 · {links} 条连接";
        await InvokeAsync(StateHasChanged);
    }

    private void OnTreePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TreeViewModel.IsWorkflowRunning)
            or nameof(TreeViewModel.SelectedElement)
            or nameof(TreeViewModel.HasSelectedElement))
        {
            QueueRender();
        }
    }

    private void OnRunsChanged(object? sender, EventArgs e)
    {
        // A run manager that is not on screen does not need a page render per 250ms tick.
        if (_sidebarView == "run" || _mainTab == "output") QueueRender();
    }

    private void OnCompiledStructureChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => QueueRender();

    private void OnExecutionLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_mainTab != "output") return;
        _scrollExecPending = true;
        QueueRender();
    }

    private void OnAgentLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_inspectorTab != "agent") return;
        _scrollAgentPending = true;
        QueueRender();
    }

    /// <summary>Coalesces a burst of model changes into one render.</summary>
    private void QueueRender()
    {
        if (_disposed) return;
        if (_renderPending)
        {
            _renderAgain = true;
            return;
        }

        _renderPending = true;
        _ = InvokeAsync(StateHasChanged);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        _renderPending = false;
        if (_renderAgain)
        {
            // 渲染启动后又有模型变化：当前批次读到的可能是旧值，补一轮把最新几何送上 DOM。
            _renderAgain = false;
            QueueRender();
        }

        if (_scrollExecPending)
        {
            _scrollExecPending = false;
            _ = ScrollToEnd("wf-exec-log");
        }

        if (_scrollAgentPending)
        {
            _scrollAgentPending = false;
            _ = ScrollToEnd("wf-agent-log");
        }
    }

    private async Task ScrollToEnd(string elementId)
    {
        try
        {
            await JS.InvokeVoidAsync("scrollElementToEnd", elementId);
        }
        catch
        {
            // The log is an enhancement; a missing JS hook must not take the page down.
        }
    }

    // ── Element list ───────────────────────────────────────────────────────
    private void OnElementsChanged(object? sender, EventArgs e) => QueueRender();

    private void SelectElementTab(WorkflowElementKind kind) => _elementTab = kind;

    private void SelectElement(WorkflowElementEntry entry)
    {
        if (_session is null) return;
        _session.Tree.SelectedElement = entry;
    }

    private void LocateElement(WorkflowElementEntry entry)
    {
        _elementStatus = _elements?.Locate(entry) == true
            ? $"已定位 {entry.Label}"
            : "没有可用的表面，或该元素还没有有限坐标";
    }

    private void DeleteElement(WorkflowElementEntry entry)
    {
        // 状态先落：Delete 会触发目录的 Changed → StateHasChanged，渲染可能排在这一行之前。
        _elementStatus = $"已删除 {entry.Label}";
        _elements?.Delete(entry);
    }

    private void LocateSelectedElement()
    {
        if (_session?.Tree.SelectedElement is { } entry) LocateElement(entry);
    }

    private void DeleteSelectedElement()
    {
        if (_session?.Tree.SelectedElement is { } entry) DeleteElement(entry);
    }

    /// <summary>Receives the one-line layout summary from the node card's right-click menu.</summary>
    private void SetElementStatus(string status)
    {
        _elementStatus = status;
        StateHasChanged();
    }

    private void OnMinimapToggle(ChangeEventArgs e)
        => _minimapVisible = ToBool(e);

    private static bool ToBool(ChangeEventArgs e)
        => e.Value is bool value
            ? value
            : string.Equals(e.Value?.ToString(), "true", StringComparison.OrdinalIgnoreCase);

    // ── Run manager ────────────────────────────────────────────────────────
    // 任务行自己拥有动作（CanPause / CanResume / ...），页面只把按钮转给它；选中的行由共享目录镜像到
    // ExecutionLog，输出页因此跟随选中的那一行。
    private void SelectRun(WorkflowRunTaskViewModel task)
    {
        if (_session is null) return;
        _session.Tree.Runs.Selected = task;
        _scrollExecPending = true;
        QueueRender();
    }

    private void PauseRun(WorkflowRunTaskViewModel task) => task.Pause();

    private void ResumeRun(WorkflowRunTaskViewModel task) => task.Resume();

    private void StopRun(WorkflowRunTaskViewModel task) => task.Stop();

    private void StartRun(WorkflowRunTaskViewModel task) => task.Start();

    private void RemoveRun(WorkflowRunTaskViewModel task)
        => _session?.Tree.Runs.Remove(task);

    private void ClearFinishedRuns()
        => _session?.Tree.Runs.ClearFinished();

    // ── Agent sub-agents ───────────────────────────────────────────────────
    /// <summary>
    /// Attaches the panel to the helper's subsystem, when it has one. The subsystem is built inside
    /// <c>ProvideAgent</c>, after the chat client resolves, so a host without a key simply has no panel.
    /// </summary>
    private void AttachSubAgents(AgentHelper helper)
    {
        DetachSubAgents();
        if (helper.SubAgents is not { } scope) return;

        try
        {
            // Built on the render context on purpose: the tree captures the context it marshals
            // its rebuilds to, so it has to be born where the page renders.
            _subAgentTree = new SubAgentTreeViewModel(scope);
            if (_subAgentTree is INotifyPropertyChanged notifier)
            {
                _subAgentNotifier = notifier;
                notifier.PropertyChanged += OnSubAgentChanged;
            }

            // The library owns no clock. One second is the coarsest rate at which "m:ss" still
            // looks alive, and it also keeps the panel's counts fresh.
            _subAgentTick = new System.Threading.Timer(_ => TickSubAgents(), null, 1000, 1000);
        }
        catch
        {
            DetachSubAgents();
        }
    }

    private void EnsureSubAgents()
    {
        if (_subAgentTree is null
            && _session?.Tree.GetHelper() is AgentHelper { SubAgents: not null } helper)
        {
            AttachSubAgents(helper);
        }
    }

    private void TickSubAgents()
    {
        if (_disposed || _inspectorTab != "agent") return;

        _ = InvokeAsync(() =>
        {
            try
            {
                _subAgentTree?.TickElapsed();
                StateHasChanged();
            }
            catch
            {
                // A circuit that went away during the tick has nothing left to render.
            }
        });
    }

    private void OnSubAgentChanged(object? sender, PropertyChangedEventArgs e) => QueueRender();

    private void DetachSubAgents()
    {
        _subAgentTick?.Dispose();
        _subAgentTick = null;

        if (_subAgentNotifier is not null)
        {
            _subAgentNotifier.PropertyChanged -= OnSubAgentChanged;
            _subAgentNotifier = null;
        }

        _subAgentTree?.Dispose();
        _subAgentTree = null;
    }

    // ── Session lifecycle ──────────────────────────────────────────────────
    private async Task ResetDemo()
    {
        UnsubscribeSession();
        if (_session is not null)
            await _session.Tree.GetHelper().CloseAsync();
        _session = WorkflowDemoSession.Create();
        SubscribeSession();
        StateHasChanged();
    }

    private async Task MenuActionAsync(Func<Task> action)
    {
        await CloseMenusAsync();
        await action();
    }

    private async Task MenuAction(Action action)
    {
        await CloseMenusAsync();
        action();
    }

    private Task CloseMenusAsync() => JS.InvokeVoidAsync("closeWorkbenchMenus").AsTask();

    private Task ShowAboutAsync() => JS.InvokeVoidAsync(
        "alert",
        "VeloxDev — Workflow Studio\n演示宿主：工作流画布、运行门、Agent 与 MCP 面板。").AsTask();

    private async Task Undo()
    {
        if (_session?.Tree?.UndoCommand?.CanExecute(null) == true)
            await _session.Tree.UndoCommand.ExecuteAsync(null);
    }

    private async Task Redo()
    {
        if (_session?.Tree?.RedoCommand?.CanExecute(null) == true)
            await _session.Tree.RedoCommand.ExecuteAsync(null);
    }

    private async Task SaveWorkflow()
    {
        if (_session?.Tree is null) return;
        var json = _session.Tree.Serialize();
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        var base64 = Convert.ToBase64String(bytes);
        await JS.InvokeVoidAsync("downloadFile", "workflow.json", "application/json", base64);
    }

    private async Task LoadWorkflow()
    {
        try
        {
            var json = await JS.InvokeAsync<string>("openFileDialog", ".json");
            if (string.IsNullOrEmpty(json)) return;

            UnsubscribeSession();
            if (_session is not null)
                await _session.Tree.GetHelper().CloseAsync();

            var tree = json.Deserialize<TreeViewModel>();
            _session = WorkflowDemoSession.FromTree(tree);
            HookLinkKeys(_session.Tree);
            SubscribeSession();
            // The surface restores the saved viewport position by itself when the new tree reaches it.
            StateHasChanged();
        }
        catch { }
    }

    private async Task SendToAgent()
    {
        if (_session?.Tree is null || string.IsNullOrWhiteSpace(_agentMessage)) return;
        EnsureSubAgents();
        var msg = _agentMessage;
        _agentMessage = "";
        await _session.Tree.AskCommand.ExecuteAsync(msg);
        StateHasChanged();
    }

    private async Task OnAgentKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Enter")
            await SendToAgent();
    }

    private void OnStreamingToggle(ChangeEventArgs e)
    {
        _useStreaming = ToBool(e);
        if (_session?.Tree is not null)
            _session.Tree.UseStreamingAgentResponse = _useStreaming;
    }

    // ── Agent interaction handlers ─────────────────────────────────────────

    private async Task ShowSelectionAsync(AgentSelectionEventArgs args)
    {
        var req = new SelectionRequest
        {
            Prompt = args.Prompt,
            Options = args.Options.ToArray(),
            AllowMultiSelect = args.AllowMultiSelect,
            FreeTextPrompt = args.FreeTextPrompt,
            Checked = new bool[args.Options.Count],
        };
        _selection = req;
        await InvokeAsync(StateHasChanged);

        // Block until the user answers. The TCS is completed by the modal's buttons below.
        await req.Completion.Task;

        if (req.AllowMultiSelect)
        {
            var selected = new List<string>();
            for (int i = 0; i < req.Options.Length; i++)
                if (req.Checked[i]) selected.Add(req.Options[i]);
            args.SelectedOptions = selected;
        }
        else
        {
            args.SelectedOption = req.SelectedOption;
        }
        args.FreeTextResponse = string.IsNullOrWhiteSpace(req.FreeText) ? null : req.FreeText.Trim();

        _selection = null;
        await InvokeAsync(StateHasChanged);
    }

    private async Task ShowConfirmationAsync(AgentConfirmationEventArgs args)
    {
        var req = new ConfirmationRequest
        {
            OperationKey = args.OperationKey,
            Description = args.Description,
        };
        _confirmation = req;
        await InvokeAsync(StateHasChanged);

        await req.Completion.Task;

        args.Result = req.Result;

        _confirmation = null;
        await InvokeAsync(StateHasChanged);
    }

    private void OnCheckChanged(SelectionRequest sel, int idx, bool value)
        => sel.Checked[idx] = value;

    private void PickOption(string? option)
    {
        if (_selection is not { } sel || sel.AllowMultiSelect) return;
        sel.SelectedOption = option;
        sel.Completion.TrySetResult(true);
    }

    private void ConfirmMultiSelection()
    {
        if (_selection is not { } sel || !sel.AllowMultiSelect) return;
        sel.Completion.TrySetResult(true);
    }

    /// <summary>Answers a single-select request with the typed text, leaving no option chosen.</summary>
    private void SubmitFreeTextSelection()
    {
        if (_selection is not { } sel || sel.AllowMultiSelect) return;
        if (string.IsNullOrWhiteSpace(sel.FreeText)) return;
        sel.SelectedOption = null;
        sel.Completion.TrySetResult(true);
    }

    private void CancelSelection()
    {
        if (_selection is not { } sel) return;
        if (sel.AllowMultiSelect)
            Array.Fill(sel.Checked, false);
        sel.Completion.TrySetResult(true);
    }

    private void CompleteConfirmation(AgentConfirmationResult result)
    {
        if (_confirmation is not { } conf) return;
        conf.Result = result;
        conf.Completion.TrySetResult(true);
    }

    public void Dispose()
    {
        _disposed = true;
        try { _ = JS.InvokeVoidAsync("veloxToolbox.stop"); } catch { }
        _toolboxReference?.Dispose();
        _toolboxReference = null;
        // 目录没有 Dispose：先摘 Changed（页面此后不再重渲染），再把树连同它的集合订阅一起放掉。
        if (_elements is not null)
        {
            _elements.Changed -= OnElementsChanged;
            _elements.SetTree(null);
        }
        UnsubscribeSession();
    }

    // VeloxDev customization: Delete 归宿主 —— 库只把按键路由过来（target 就是指针停着的那条线），
    // 删不删由这里写（与悬停高亮同一条路）。
    private void HookLinkKeys(ITreeComponent? tree)
    {
        if (tree?.GetHelper() is not IInputEvents events) return;

        events.Input.KeyDown += (_, e) =>
        {
            if (e.Key != InputKey.Delete || e.Handle.PreventDefault) return;
            if (e.Target is not ILinkComponent link || !link.DeleteCommand.CanExecute(null)) return;

            link.DeleteCommand.Execute(null);
        };
    }

    /// <summary>
    /// The gestures this host has claimed: Shift-drag on the empty canvas, and Ctrl-drag anywhere — the
    /// framework's own hand stands down and the host's takes over.
    /// </summary>
    /// <remarks>
    /// Subscribe, test the condition, set <c>PreventDefault</c> — the whole starting point of an interaction of
    /// one's own. The press subscription covers the blank canvas and the cards alike, because the refusal is read
    /// wherever the framework's hand would have started: pan, node drag and slot connection. Re-subscribed on every
    /// tree swap, the same way the session's own wiring is: this component renders many times and the tree is
    /// replaced wholesale by Reset / Load, so a subscription kept on the tree the component first saw would go on
    /// hearing a tree that is no longer on screen.
    /// </remarks>
    private static void VetoFrameworkGestures(TreeViewModel tree)
    {
        var input = ((IInputEvents)tree.GetHelper()).Input;

        input.PointerPressed += (_, e) =>
        {
            if (e.Modifiers.HasFlag(InputModifiers.Control))
            {
                if (e.Target is INodeComponent node) AgentSelection.Toggle(node);
                e.Handle.PreventDefault = true;
            }
            else if (e.Target is null && e.Modifiers.HasFlag(InputModifiers.Shift))
            {
                e.Handle.PreventDefault = true;
            }
        };

        // Shift+wheel scrolls the canvas horizontally; the adapter otherwise applies the default vertical
        // scroll, so this subscription is the only place that can redirect the notch. Ctrl+wheel reaches the
        // zoom handler and never arrives here.
        input.PointerWheelChanged += (_, e) =>
        {
            if (!e.Modifiers.HasFlag(InputModifiers.Shift)) return;

            e.Handle.PreventDefault = true;
            WorkflowInput.For(tree).Scroller?.ScrollBy(-e.DeltaY, 0d);
        };
    }
}
