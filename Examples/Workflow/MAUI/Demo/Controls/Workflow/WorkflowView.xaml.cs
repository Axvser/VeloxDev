using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using Microsoft.Maui.Dispatching;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.SubAgents;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using WorkflowBehaviors = VeloxDev.WorkflowSystem.AttachedBehaviors;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;

namespace Demo.Controls;

public partial class WorkflowView : ContentView
{
    private static readonly Color AccentColor = Color.FromArgb("#0078D4");
    private static readonly Color ActivityActiveColor = Color.FromArgb("#14FFFFFF");

    private TreeViewModel _workflowViewModel = new();
    private readonly WorkflowElementCatalog _elements = new();
    private bool _layoutRefreshPending;
    private NodeSelectionViewModel? _boundNodeSelection;
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _nativeRightTapHost;
    private Microsoft.UI.Xaml.Input.RightTappedEventHandler? _nativeRightTapHandler;
#endif

    // ── Node tool tree (drag a tool onto the canvas to create a node) ─────
    private NodeToolboxViewModel? _hookedToolbox;
    private bool _toolboxPointerActive;
    private readonly List<(Border Row, NodeToolItem Item)> _toolRows = [];
#if WINDOWS
    private Microsoft.UI.Xaml.UIElement? _nativeRoot;
    private readonly List<Microsoft.UI.Xaml.Input.KeyboardAccelerator> _nativeAccelerators = [];
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativePressedHandler;
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativeMovedHandler;
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativeReleasedHandler;
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativeCanceledHandler;
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativeCaptureLostHandler;
    private Microsoft.UI.Xaml.Input.PointerEventHandler? _nativeExitedHandler;
    private readonly Dictionary<object, NodeToolItem> _toolRowByPlatform =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Border, object> _toolRowPlatform = [];
#endif

    private bool _syncingElementSelection;
    private WorkflowElementKind _elementKind = WorkflowElementKind.Node;

    // The sub-agent panel is a projection of the helper's scope, rebuilt by the view. It keeps its
    // own flat list because MAUI has no hierarchical tree control.
    private SubAgentTreeViewModel? _subAgentTree;
    private IDispatcherTimer? _subAgentTick;
    private readonly ObservableCollection<SubAgentTreeNodeViewModel> _subAgentRows = [];
    private readonly HashSet<SubAgentTreeNodeViewModel> _subAgentHooked = [];

    private Page MainPage => Application.Current?.Windows[0].Page ?? throw new InvalidOperationException();

    public WorkflowView()
    {
        InitializeComponent();
        LayoutMenu.StatusSink = status => ElementStatus.Text = status;

        // Keep the canvas-info HUD current on every scroll / viewport change (it reads helper.Viewport,
        // which the surface behavior refreshes; the model events cover scale / visible counts).
        PART_ScrollViewer.Scrolled += (_, _) => InfoOverlay.Update();
        PART_ScrollViewer.SizeChanged += (_, _) => InfoOverlay.Update();

        _elements.Changed += (_, _) => ElementStatus.Text = _elements.Summary;
        _elements.SetTree(_workflowViewModel);
        ElementStatus.Text = _elements.Summary;

        SelectElementKind(WorkflowElementKind.Node);
        ShowSidebarPage("explorer");
        ShowInspectorPage("properties");
        SelectMainTab("canvas");
        MinimapToggle.IsToggled = PART_MinimapOverlay.IsMinimapVisible;

        AbsoluteLayout.SetLayoutFlags(ToolDropGhost, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
        AbsoluteLayout.SetLayoutFlags(NodeSelectionFrameBlocker, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
        AbsoluteLayout.SetLayoutFlags(NodeSelectionFrame, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
        AbsoluteLayout.SetLayoutFlags(NodeSelectionMarquee, Microsoft.Maui.Layouts.AbsoluteLayoutFlags.None);
#if WINDOWS
        PART_SurfaceBorder.HandlerChanged += OnRightTapHostHandlerChanged;
        _nativePressedHandler = OnNativePointerPressed;
        _nativeMovedHandler = OnNativePointerMoved;
        _nativeReleasedHandler = OnNativePointerReleased;
        _nativeCanceledHandler = OnNativePointerCanceled;
        _nativeCaptureLostHandler = OnNativePointerCaptureLost;
        _nativeExitedHandler = OnNativePointerExited;
        HandlerChanged += OnRootHandlerChanged;
#else
        var rootPointer = new PointerGestureRecognizer();
        rootPointer.PointerMoved += OnFallbackPointerMoved;
        rootPointer.PointerReleased += OnFallbackPointerReleased;
        rootPointer.PointerExited += OnFallbackPointerExited;
        GestureRecognizers.Add(rootPointer);
#endif
    }

    // ── Shell: panels, tabs, activity bar ───────────────────────────────────

    private static void SetTabVisual(Label label, BoxView underline, bool active)
    {
        label.TextColor = active ? Color.FromArgb("#E7E7E7") : Color.FromArgb("#6E7681");
        underline.Color = active ? AccentColor : Colors.Transparent;
    }

    private static void SetActivityVisual(Grid host, BoxView indicator, bool active)
    {
        host.BackgroundColor = active ? ActivityActiveColor : Colors.Transparent;
        indicator.Color = active ? AccentColor : Colors.Transparent;
    }

    private void OnActivityTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string view) return;

        if (view == "output")
        {
            SelectMainTab("output");
            return;
        }

        SetSidebarVisible(true);
        ShowSidebarPage(view);
    }

    private void OnInspectorActivityTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is not string view) return;

        SetInspectorVisible(true);
        ShowInspectorPage(view);
    }

    private void ShowSidebarPage(string view)
    {
        ExplorerPanel.IsVisible = view == "explorer";
        RunPanel.IsVisible = view == "run";
        McpPanel.IsVisible = view == "mcp";

        SidebarHeader.Text = view switch
        {
            "run" => "运行",
            "mcp" => "MCP 服务器",
            _ => "资源管理器",
        };

        SetActivityVisual(ActivityExplorer, ActivityExplorerIndicator, view == "explorer");
        SetActivityVisual(ActivityRun, ActivityRunIndicator, view == "run");
        SetActivityVisual(ActivityMcp, ActivityMcpIndicator, view == "mcp");
    }

    private void ShowInspectorPage(string view)
    {
        PropertiesPanel.IsVisible = view == "properties";
        AgentPanel.IsVisible = view == "agent";

        SetTabVisual(PropertiesTabLabel, PropertiesTabUnderline, view == "properties");
        SetTabVisual(AgentTabLabel, AgentTabUnderline, view == "agent");
        SetActivityVisual(ActivityProperties, ActivityPropertiesIndicator, view == "properties");
        SetActivityVisual(ActivityAgent, ActivityAgentIndicator, view == "agent");
    }

    private void SelectMainTab(string view)
    {
        WorkflowContainer.IsVisible = view == "canvas";
        OutputPanel.IsVisible = view == "output";

        SetTabVisual(CanvasTabLabel, CanvasTabUnderline, view == "canvas");
        SetTabVisual(OutputTabLabel, OutputTabUnderline, view == "output");
        SetActivityVisual(ActivityOutput, ActivityOutputIndicator, view == "output");

        // The log grows while this page is hidden; MAUI's CollectionView does not apply a scroll
        // request made against an unmeasured list, so follow the tail again on the way in.
        if (view == "output") ScrollExecutionLogToEnd();
    }

    private void ScrollExecutionLogToEnd()
    {
        var count = _workflowViewModel.ExecutionLog.Count;
        if (count == 0) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            ScrollExecutionLogToTail(count);
            // 第一次请求可能在隐藏的 CollectionView 还没被测量时到达（尤其是运行结束后才切到输出页）；
            // 等这一轮布局落定再补一次，尾行才真的在视口里。
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(80), () => ScrollExecutionLogToTail(count));
        });
    }

    private void ScrollExecutionLogToTail(int count)
    {
        try { ExecutionLogScroller?.ScrollTo(count - 1, position: ScrollToPosition.End, animate: false); }
        catch { /* UI exceptions from auto-scroll are non-fatal */ }
    }

    private void OnMainTabTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string view) SelectMainTab(view);
    }

    private void OnInspectorTabTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string view) ShowInspectorPage(view);
    }

    private void OnToggleSidebar(object? sender, EventArgs e)
        => SetSidebarVisible(!SidebarHost.IsVisible);

    private void OnToggleInspector(object? sender, EventArgs e)
        => SetInspectorVisible(!InspectorHost.IsVisible);

    private void SetSidebarVisible(bool visible)
    {
        SidebarHost.IsVisible = visible;
        WorkbenchGrid.ColumnDefinitions[1].Width = new GridLength(visible ? 272 : 0);
        WorkbenchGrid.ColumnDefinitions[2].Width = new GridLength(visible ? 1 : 0);
    }

    private void SetInspectorVisible(bool visible)
    {
        InspectorHost.IsVisible = visible;
        WorkbenchGrid.ColumnDefinitions[4].Width = new GridLength(visible ? 1 : 0);
        WorkbenchGrid.ColumnDefinitions[5].Width = new GridLength(visible ? 348 : 0);
    }

    // MAUI has no menu-bar control and Button has no click-opened Flyout, so each title-strip menu
    // opens the platform action sheet. The command centre is the same list without a section title.
    private async void OnFileMenu(object? sender, EventArgs e)
        => await ShowMenuAsync("文件", "保存工作流", "加载工作流", "重新载入示例", "退出");

    private async void OnEditMenu(object? sender, EventArgs e)
        => await ShowMenuAsync("编辑", "撤销", "重做", "命令中心");

    private async void OnViewMenu(object? sender, EventArgs e)
        => await ShowMenuAsync("视图", "资源管理器", "运行", "MCP 服务器", "属性", "AI 助手", "执行输出", "切换侧栏", "切换右侧面板");

    private async void OnHelpMenu(object? sender, EventArgs e)
        => await ShowMenuAsync("帮助", "关于 VeloxDev");

    private async void OnOpenCommandCenter(object? sender, TappedEventArgs e)
        => await ShowMenuAsync("命令中心",
            "保存工作流", "加载工作流", "重新载入示例", "撤销", "重做",
            "资源管理器", "运行", "MCP 服务器", "属性", "AI 助手", "执行输出");

    private async Task ShowMenuAsync(string title, params string[] commands)
    {
        var choice = await MainPage.DisplayActionSheetAsync(title, "取消", null, commands);
        if (choice is null || choice == "取消") return;
        ExecuteMenuCommand(choice);
    }

    private void ExecuteMenuCommand(string command)
    {
        switch (command)
        {
            case "保存工作流":
                OnSaveClicked(null, EventArgs.Empty);
                break;
            case "加载工作流":
                OnSelectClicked(null, EventArgs.Empty);
                break;
            case "重新载入示例":
                LoadNetworkDemo();
                break;
            case "退出":
                Application.Current?.Quit();
                break;
            case "撤销":
                OnUndoClicked(null, EventArgs.Empty);
                break;
            case "重做":
                OnRedoClicked(null, EventArgs.Empty);
                break;
            case "命令中心":
                _ = ShowMenuAsync("命令中心",
                    "保存工作流", "加载工作流", "重新载入示例", "撤销", "重做",
                    "资源管理器", "运行", "MCP 服务器", "属性", "AI 助手", "执行输出");
                break;
            case "资源管理器":
            case "运行":
            case "MCP 服务器":
                SetSidebarVisible(true);
                ShowSidebarPage(command switch
                {
                    "运行" => "run",
                    "MCP 服务器" => "mcp",
                    _ => "explorer",
                });
                break;
            case "属性":
            case "AI 助手":
                SetInspectorVisible(true);
                ShowInspectorPage(command == "属性" ? "properties" : "agent");
                break;
            case "执行输出":
                SelectMainTab("output");
                break;
            case "切换侧栏":
                SetSidebarVisible(!SidebarHost.IsVisible);
                break;
            case "切换右侧面板":
                SetInspectorVisible(!InspectorHost.IsVisible);
                break;
            case "关于 VeloxDev":
                OnShowAbout(null, EventArgs.Empty);
                break;
        }
    }

    private void OnMinimapToggled(object? sender, ToggledEventArgs e)
        => PART_MinimapOverlay.IsMinimapVisible = e.Value;

    // ── Element catalog ─────────────────────────────────────────────────────

    private void OnElementKindTapped(object? sender, TappedEventArgs e)
    {
        if (e.Parameter is string kind && Enum.TryParse<WorkflowElementKind>(kind, true, out var parsed))
            SelectElementKind(parsed);
    }

    private void SelectElementKind(WorkflowElementKind kind)
    {
        _elementKind = kind;

        _syncingElementSelection = true;
        try
        {
            ElementList.ItemsSource = kind switch
            {
                WorkflowElementKind.Node => _elements.Nodes,
                WorkflowElementKind.Slot => _elements.Slots,
                _ => _elements.Links,
            };

            ElementList.SelectedItem =
                _workflowViewModel.SelectedElement is { } selected && selected.Kind == kind ? selected : null;
        }
        finally
        {
            _syncingElementSelection = false;
        }

        SetTabVisual(ElementNodeTabLabel, ElementNodeTabUnderline, kind == WorkflowElementKind.Node);
        SetTabVisual(ElementSlotTabLabel, ElementSlotTabUnderline, kind == WorkflowElementKind.Slot);
        SetTabVisual(ElementLinkTabLabel, ElementLinkTabUnderline, kind == WorkflowElementKind.Link);
    }

    private void OnElementSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingElementSelection) return;
        if (ElementList.SelectedItem is WorkflowElementEntry entry)
            _workflowViewModel.SelectedElement = entry;
    }

    // The Windows CollectionView reports a tap on its item content as a child-control press, not as
    // a selection, so the row itself claims the tap. The action buttons still take their own clicks.
    private void OnElementRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as View)?.BindingContext is not WorkflowElementEntry entry) return;
        if (ReferenceEquals(_workflowViewModel.SelectedElement, entry)) return;

        _workflowViewModel.SelectedElement = entry;

        _syncingElementSelection = true;
        try { ElementList.SelectedItem = entry; }
        finally { _syncingElementSelection = false; }
    }

    private void SyncElementSelection()
    {
        if (_syncingElementSelection) return;

        _syncingElementSelection = true;
        try
        {
            ElementList.SelectedItem =
                _workflowViewModel.SelectedElement is { } selected && selected.Kind == _elementKind
                    ? selected
                    : null;
        }
        finally
        {
            _syncingElementSelection = false;
        }
    }

    private void OnWorkflowViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TreeViewModel.SelectedElement))
            SyncElementSelection();
    }

    private void OnLocateElement(object? sender, EventArgs e)
    {
        if ((sender as Button)?.BindingContext is not WorkflowElementEntry entry) return;

        ElementStatus.Text = _elements.Locate(entry)
            ? $"已定位 {entry.Label}"
            : "没有可用的表面，或该元素还没有有限坐标";
    }

    private void OnDeleteElement(object? sender, EventArgs e)
    {
        if ((sender as Button)?.BindingContext is not WorkflowElementEntry entry) return;
        DeleteElement(entry);
    }

    private void OnLocateSelectedElement(object? sender, EventArgs e)
    {
        if (_workflowViewModel.SelectedElement is not { } entry) return;

        ElementStatus.Text = _elements.Locate(entry)
            ? $"已定位 {entry.Label}"
            : "没有可用的表面，或该元素还没有有限坐标";
    }

    private void OnDeleteSelectedElement(object? sender, EventArgs e)
    {
        if (_workflowViewModel.SelectedElement is { } entry) DeleteElement(entry);
    }

    private void DeleteElement(WorkflowElementEntry entry)
    {
        _elements.Delete(entry);
        if (ReferenceEquals(_workflowViewModel.SelectedElement, entry))
            _workflowViewModel.SelectedElement = null;
        ElementStatus.Text = $"已删除 {entry.Label}";
    }

    // ── Run manager ─────────────────────────────────────────────────────────

    private static WorkflowRunTaskViewModel? RunTaskOf(object? sender)
        => (sender as Button)?.BindingContext as WorkflowRunTaskViewModel;

    private void OnPauseRunTask(object? sender, EventArgs e) => RunTaskOf(sender)?.Pause();

    private void OnResumeRunTask(object? sender, EventArgs e) => RunTaskOf(sender)?.Resume();

    private void OnStopRunTask(object? sender, EventArgs e) => RunTaskOf(sender)?.Stop();

    private void OnStartRunTask(object? sender, EventArgs e) => RunTaskOf(sender)?.Start();

    private void OnRemoveRunTask(object? sender, EventArgs e)
    {
        if (RunTaskOf(sender) is { } task) _workflowViewModel.Runs.Remove(task);
    }

    private void OnClearFinishedRuns(object? sender, EventArgs e)
        => _workflowViewModel.Runs.ClearFinished();

    // Same reason as the element rows: tapping the card body must select the task, not only the
    // CollectionView's own container. The per-row action buttons keep their own clicks.
    private void OnRunRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as View)?.BindingContext is not WorkflowRunTaskViewModel task) return;
        _workflowViewModel.Runs.Selected = task;
        RunTaskList.SelectedItem = task;
    }

    // ── Session wiring ──────────────────────────────────────────────────────

    public static readonly BindableProperty SessionProperty = BindableProperty.Create(
        nameof(Session),
        typeof(WorkflowDemoSession),
        typeof(WorkflowView),
        null,
        propertyChanged: OnSessionChanged);

    public WorkflowDemoSession? Session
    {
        get => (WorkflowDemoSession?)GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    private static void OnSessionChanged(BindableObject bindable, object? oldValue, object? newValue)
    {
        var view = (WorkflowView)bindable;
        view.AttachSession((WorkflowDemoSession?)oldValue, (WorkflowDemoSession?)newValue);
    }

    private void AttachSession(WorkflowDemoSession? oldSession, WorkflowDemoSession? newSession)
    {
        if (oldSession is not null)
        {
            UnsubscribeAutoScroll(oldSession.Tree);
        }

        _toolboxPointerActive = false;
        _hookedToolbox?.Cancel();

        _workflowViewModel = newSession?.Tree ?? new TreeViewModel();
        _elements.SetTree(_workflowViewModel);
        BindNodeSelection(_workflowViewModel.NodeSelection);
        BuildToolbox(_workflowViewModel);
        HookLinkKeys(_workflowViewModel);
        VetoFrameworkGestures(_workflowViewModel);

        // MAUI propagates BindingContext through the visual tree automatically,
        // so setting it on the ContentView root is sufficient. Do NOT set
        // BindingContext on individual child elements — that breaks the natural
        // inheritance chain and can cause missed binding updates.
        BindingContext = _workflowViewModel;
        // Propagate the tree to the HUD explicitly so its BindingContextChanged fires even if
        // inheritance does not reach the nested overlay.
        InfoOverlay.BindingContext = _workflowViewModel;

        SyncLinkInput();
        SelectElementKind(_elementKind);
        ShowSidebarPage(RunPanel.IsVisible ? "run" : McpPanel.IsVisible ? "mcp" : "explorer");

        if (newSession is not null)
        {
            SubscribeAutoScroll(newSession.Tree);
            if (newSession.Tree.GetHelper() is AgentHelper helper)
            {
                helper.Mcp.SetSynchronizationContext(SynchronizationContext.Current);
                _ = helper.LoadMcpServersAsync();
            }
            // 会话在这里才到，所以权限策略勾选的初值也得在这里取 —— 构造函数里还没有 helper 可读。
            InitializePermissionMode();
            newSession.Tree.Layout.UpdateCommand.Execute(null);
        }
    }

    private void LoadNetworkDemo()
    {
        var session = WorkflowDemoSession.Create();
        Session = session;
    }

    private async void OnSelectClicked(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "选择工作流文件",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    { DevicePlatform.WinUI, new[] { ".json" } },
                    { DevicePlatform.Android, new[] { "application/json" } },
                    { DevicePlatform.iOS, new[] { "public.json" } },
                    { DevicePlatform.MacCatalyst, new[] { "public.json" } },
                }),
            });

            if (result is null) return;

            using var stream = await result.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var json = await reader.ReadToEndAsync();
            var success = json.TryDeserialize<TreeViewModel>(out var tree);

            if (!success || tree is null)
            {
                await MainPage.DisplayAlertAsync("Load Failed", "The file format is invalid or could not be parsed.", "OK");
                return;
            }

            tree.Layout.UpdateCommand.Execute(null);

            var session = WorkflowDemoSession.FromTree(tree);
            Session = session;
        }
        catch (Exception ex)
        {
            await MainPage.DisplayAlertAsync("Error", $"Failed to load file: {ex.Message}", "OK");
        }
    }

    private async void OnSaveClicked(object? sender, EventArgs e)
    {
        try
        {
            var filePath = Path.Combine(FileSystem.AppDataDirectory, "Workflow.json");
            if (_workflowViewModel.SaveCommand is ICommand cmd)
                cmd.Execute(filePath);
            await MainPage.DisplayAlertAsync("Save Succeeded", $"Workflow saved to: {filePath}", "OK");
        }
        catch (Exception ex)
        {
            await MainPage.DisplayAlertAsync("Error", $"Failed to save file: {ex.Message}", "OK");
        }
    }

    private void OnLoadNetworkDemoClicked(object? sender, EventArgs e) => LoadNetworkDemo();

    private void OnUndoClicked(object? sender, EventArgs e) => ExecuteHistory(undo: true);

    private void OnRedoClicked(object? sender, EventArgs e) => ExecuteHistory(undo: false);

    private void ExecuteHistory(bool undo)
    {
        var command = undo ? _workflowViewModel.UndoCommand : _workflowViewModel.RedoCommand;
        if (command.CanExecute(null)) command.Execute(null);
    }

    private void OnExitClicked(object? sender, EventArgs e)
        => Application.Current?.Quit();

    private async void OnShowAbout(object? sender, EventArgs e)
        => await MainPage.DisplayAlertAsync(
            "VeloxDev — Workflow Studio",
            "演示宿主：工作流画布、运行门、Agent 与 MCP 面板都在这一套外壳里。",
            "OK");

    private bool _suppressPermission;

    /// <summary>
    /// Rebuilds the permission-group checkboxes from the helper's current grant. Run on every tree swap
    /// because a loaded tree arrives with its own helper and must not show the previous session's grant.
    /// </summary>
    private void InitializePermissionMode()
    {
        if (_workflowViewModel.GetHelper() is not AgentHelper helper) return;

        _suppressPermission = true;
        try
        {
            PermissionGroupPanel.Children.Clear();
            foreach (var group in AgentPermissionGroups.All)
            {
                var box = new CheckBox
                {
                    IsChecked = helper.Config.Permissions.HasFlag(group),
                    Color = Color.FromArgb("#7ec8ff"),
                    VerticalOptions = LayoutOptions.Center,
                };
                var label = new Label
                {
                    Text = group.ToString(),
                    TextColor = Color.FromArgb("#e0e0e0"),
                    FontSize = 11,
                    VerticalOptions = LayoutOptions.Center,
                };
                var cell = new HorizontalStackLayout { Spacing = 2, Margin = new Thickness(0, 0, 8, 0) };
                box.CheckedChanged += (_, e) => OnPermissionGroupChanged(group, e.Value);
                cell.Children.Add(box);
                cell.Children.Add(label);
                PermissionGroupPanel.Children.Add(cell);
            }
        }
        finally
        {
            _suppressPermission = false;
        }
    }

    /// <summary>Recomposes the granted flags from the checked groups and applies them at runtime.</summary>
    private void OnPermissionGroupChanged(AgentPermissions group, bool enabled)
    {
        if (_suppressPermission) return;
        if (_workflowViewModel.GetHelper() is not AgentHelper helper) return;

        var granted = helper.Config.Permissions;
        if (enabled) granted |= group;
        else granted &= ~group;

        helper.Config.Permissions = granted;
    }

    // ── Host multi-selection overlay ────────────────────────────────────────

    private void BindNodeSelection(NodeSelectionViewModel selection)
    {
        if (!ReferenceEquals(_boundNodeSelection, selection))
        {
            if (_boundNodeSelection is not null)
                _boundNodeSelection.PropertyChanged -= OnNodeSelectionPropertyChanged;
            _boundNodeSelection = selection;
            _boundNodeSelection.PropertyChanged += OnNodeSelectionPropertyChanged;
        }

        UpdateNodeSelectionOverlay();
    }

    private void OnNodeSelectionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => UpdateNodeSelectionOverlay();

    private void UpdateNodeSelectionOverlay()
    {
        if (_boundNodeSelection is not { } selection)
        {
            NodeSelectionFrameBlocker.IsVisible = false;
            NodeSelectionFrame.IsVisible = false;
            NodeSelectionMarquee.IsVisible = false;
            return;
        }

        NodeSelectionFrameBlocker.IsVisible = selection.IsFrameVisible;
        AbsoluteLayout.SetLayoutBounds(NodeSelectionFrameBlocker, new Microsoft.Maui.Graphics.Rect(
            selection.FrameLeft, selection.FrameTop,
            Math.Max(0d, selection.FrameWidth), Math.Max(0d, selection.FrameHeight)));
        NodeSelectionFrame.IsVisible = selection.IsFrameVisible;
        AbsoluteLayout.SetLayoutBounds(NodeSelectionFrame, new Microsoft.Maui.Graphics.Rect(
            selection.FrameLeft, selection.FrameTop,
            Math.Max(0d, selection.FrameWidth), Math.Max(0d, selection.FrameHeight)));

        NodeSelectionMarquee.IsVisible = selection.IsMarqueeVisible;
        AbsoluteLayout.SetLayoutBounds(NodeSelectionMarquee, new Microsoft.Maui.Graphics.Rect(
            selection.MarqueeLeft, selection.MarqueeTop,
            Math.Max(0d, selection.MarqueeWidth), Math.Max(0d, selection.MarqueeHeight)));
    }

#if WINDOWS
    private void OnRightTapHostHandlerChanged(object? sender, EventArgs e)
    {
        var next = PART_SurfaceBorder.Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
        if (ReferenceEquals(next, _nativeRightTapHost)) return;

        if (_nativeRightTapHost is not null && _nativeRightTapHandler is not null)
            _nativeRightTapHost.RemoveHandler(Microsoft.UI.Xaml.UIElement.RightTappedEvent, _nativeRightTapHandler);

        _nativeRightTapHost = next;
        if (_nativeRightTapHost is null) return;

        // 画布随负象限内容平移，负的画布局部坐标落在画布自身 bounds 之外；右键要挂在覆盖整个视口的表面边框上才收得到。
        _nativeRightTapHandler ??= OnNativeCanvasRightTapped;
        _nativeRightTapHost.AddHandler(Microsoft.UI.Xaml.UIElement.RightTappedEvent, _nativeRightTapHandler, true);
    }

    private void OnNativeCanvasRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (PART_Canvas.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement canvas) return;
        if (Handler?.PlatformView is not Microsoft.UI.Xaml.FrameworkElement host) return;
        var point = e.GetPosition(canvas);
        var tree = _workflowViewModel;

        // Cards own their own context flyout; only blank space inside the persistent frame opens the group menu.
        foreach (var node in tree.Nodes)
        {
            var anchor = node.Anchor;
            var size = node.Size;
            if (point.X >= anchor.Horizontal && point.X <= anchor.Horizontal + size.Width
                && point.Y >= anchor.Vertical && point.Y <= anchor.Vertical + size.Height)
            {
                return;
            }
        }

        if (!tree.NodeSelection.ContainsFramePoint(point.X, point.Y)) return;

        var menu = new Microsoft.UI.Xaml.Controls.MenuFlyout();
        var delete = new Microsoft.UI.Xaml.Controls.MenuFlyoutItem { Text = "删除组内所有成员" };
        delete.Click += (_, _) =>
        {
            var count = tree.NodeSelection.DeleteSelected();
            ElementStatus.Text = $"已删除 {count} 个选中节点";
            ScheduleRefresh();
        };
        menu.Items.Add(delete);

        var fork = new Microsoft.UI.Xaml.Controls.MenuFlyoutItem { Text = "Fork 组内成员（含一样的连接关系）" };
        fork.Click += (_, _) =>
        {
            var (nodes, links) = tree.NodeSelection.ForkSelected();
            ElementStatus.Text = $"已 Fork {nodes} 个节点 · {links} 条连接";
            ScheduleRefresh();
        };
        menu.Items.Add(fork);

        // 画布随滚动与负象限内容平移，画布局部坐标可能为负；以根视图为锚点才能把菜单放到指针处。
        menu.ShowAt(host, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(host) });
        e.Handled = true;
    }
#endif

    private void SubscribeAutoScroll(TreeViewModel vm)
    {
        vm.PropertyChanged += OnWorkflowViewModelPropertyChanged;
        vm.AgentLog.CollectionChanged += OnAgentLogChanged;
        vm.ExecutionLog.CollectionChanged += OnExecutionLogChanged;
        if (vm.GetHelper() is AgentHelper helper)
        {
            helper.SelectionHandler = ShowSelectionDialogAsync;
            helper.ConfirmationHandler = ShowConfirmationDialogAsync;
            helper.ToolCalled += OnAgentToolCalled;
            helper.VisualRefreshRequested += OnVisualRefreshRequested;

            AttachSubAgents(helper);
        }
    }

    private void UnsubscribeAutoScroll(TreeViewModel vm)
    {
        vm.PropertyChanged -= OnWorkflowViewModelPropertyChanged;
        vm.AgentLog.CollectionChanged -= OnAgentLogChanged;
        vm.ExecutionLog.CollectionChanged -= OnExecutionLogChanged;
        if (vm.GetHelper() is AgentHelper helper)
        {
            helper.SelectionHandler = null;
            helper.ConfirmationHandler = null;
            helper.ToolCalled -= OnAgentToolCalled;
            helper.VisualRefreshRequested -= OnVisualRefreshRequested;
        }

        // Outside the guard on purpose: the panel belongs to this view, so it goes when the view lets go of
        // the tree — whether or not the helper turned out to be an AgentHelper.
        DetachSubAgents();
    }

    private async void OnAgentLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        try
        {
            await Task.Yield();
            if (_workflowViewModel.AgentLog is { Count: > 0 } log)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    try { AgentLogScroller?.ScrollTo(log.Count - 1, position: ScrollToPosition.End, animate: false); }
                    catch { /* UI exceptions from auto-scroll are non-fatal */ }
                });
            }
        }
        catch
        {
            // Swallow cross-thread setup exceptions.
        }
    }

    // ── Sub-agents ──────────────────────────────────────────────────────────

    /// <summary>
    /// Attaches the sub-agent panel to a helper's subsystem. The subsystem is built inside
    /// <c>ProvideAgent</c>, so it is looked for at attach time rather than assumed, and a host without
    /// a key simply has no panel.
    /// </summary>
    private void AttachSubAgents(AgentHelper helper)
    {
        DetachSubAgents();

        if (helper.SubAgents is not { } scope)
        {
            SubAgentPanel.IsVisible = false;
            return;
        }

        // Built here, on the UI thread, and not in the constructor: the tree captures the context it
        // marshals its rebuilds to, so it has to be born on the thread that will render it.
        _subAgentTree = new SubAgentTreeViewModel(scope);
        SubAgentPanel.BindingContext = _subAgentTree;
        SubAgentPanel.IsVisible = true;
        SubAgentList.ItemsSource = _subAgentRows;
        RebuildSubAgentRows();
        StartSubAgentTick();
    }

    private void RebuildSubAgentRows()
    {
        foreach (var node in _subAgentHooked)
        {
            node.Children.CollectionChanged -= OnSubAgentChildrenChanged;
            node.PropertyChanged -= OnSubAgentNodeChanged;
        }
        _subAgentHooked.Clear();
        _subAgentRows.Clear();

        if (_subAgentTree is null) return;

        AddSubAgentRow(_subAgentTree.ScopeRoot);
    }

    private void AddSubAgentRow(SubAgentTreeNodeViewModel node)
    {
        _subAgentRows.Add(node);
        node.Children.CollectionChanged += OnSubAgentChildrenChanged;
        node.PropertyChanged += OnSubAgentNodeChanged;
        _subAgentHooked.Add(node);

        if (!node.IsExpanded) return;
        foreach (var child in node.Children) AddSubAgentRow(child);
    }

    private void OnSubAgentChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => RebuildSubAgentRows();

    private void OnSubAgentNodeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubAgentTreeNodeViewModel.IsExpanded))
            RebuildSubAgentRows();
    }

    private void StartSubAgentTick()
    {
        _subAgentTick ??= Dispatcher.CreateTimer();
        _subAgentTick.Interval = TimeSpan.FromSeconds(1);
        _subAgentTick.Tick -= OnSubAgentTick;
        _subAgentTick.Tick += OnSubAgentTick;
        _subAgentTick.Start();
    }

    private void OnSubAgentTick(object? sender, EventArgs e) => _subAgentTree?.TickElapsed();

    private void StopSubAgentTick()
    {
        if (_subAgentTick is null) return;
        _subAgentTick.Stop();
        _subAgentTick.Tick -= OnSubAgentTick;
    }

    private void DetachSubAgents()
    {
        StopSubAgentTick();

        foreach (var node in _subAgentHooked)
        {
            node.Children.CollectionChanged -= OnSubAgentChildrenChanged;
            node.PropertyChanged -= OnSubAgentNodeChanged;
        }
        _subAgentHooked.Clear();
        _subAgentRows.Clear();

        SubAgentPanel.BindingContext = null;
        SubAgentPanel.IsVisible = false;
        _subAgentTree?.Dispose();
        _subAgentTree = null;
    }

    // ── Agent interaction dialogs ───────────────────────────────────────────

    private Task ShowSelectionDialogAsync(AgentSelectionEventArgs args)
        => MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var isMulti = args.AllowMultiSelect;

            var page = new ContentPage
            {
                BackgroundColor = Color.FromArgb("#1a1a2e"),
                Title = isMulti ? "Agent · 请多选" : "Agent · 请选择",
            };

            var stack = new VerticalStackLayout
            {
                Spacing = 8,
                Padding = new Thickness(20),
            };

            var promptLabel = new Label
            {
                Text = args.Prompt,
                TextColor = Color.FromArgb("#e0e0e0"),
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 8),
            };
            stack.Children.Add(promptLabel);

            List<CheckBox>? checkBoxes = isMulti ? [] : null;
            var freeTextEntry = new Entry
            {
                BackgroundColor = Color.FromArgb("#2d2d2d"),
                TextColor = Colors.White,
                Placeholder = "（可选）",
                PlaceholderColor = Color.FromArgb("#666666"),
            };

            foreach (var opt in args.Options)
            {
                if (isMulti)
                {
                    var cb = new CheckBox { Color = Color.FromArgb("#7ec8ff") };
                    var label = new Label { Text = opt, TextColor = Color.FromArgb("#e0e0e0"), FontSize = 13, VerticalOptions = LayoutOptions.Center };
                    var row = new HorizontalStackLayout { Spacing = 8 };
                    row.Children.Add(cb);
                    row.Children.Add(label);
                    checkBoxes!.Add(cb);
                    stack.Children.Add(row);
                }
                else
                {
                    var captured = opt;
                    var btn = new Button
                    {
                        Text = opt,
                        BackgroundColor = Color.FromArgb("#0f3460"),
                        TextColor = Color.FromArgb("#e0e0e0"),
                        BorderColor = Color.FromArgb("#7ec8ff"),
                        BorderWidth = 1, CornerRadius = 6, HeightRequest = 40,
                        HorizontalOptions = LayoutOptions.Fill,
                    };
                    btn.Clicked += (_, _) =>
                    {
                        args.SelectedOption = captured;
                        args.FreeTextResponse = string.IsNullOrWhiteSpace(freeTextEntry.Text?.Trim()) ? null : freeTextEntry.Text.Trim();
                        _ = MainPage.Navigation.PopModalAsync(true);
                    };
                    stack.Children.Add(btn);
                }
            }

            stack.Children.Add(new Label { Text = args.FreeTextPrompt, TextColor = Color.FromArgb("#b0b0b0"), FontSize = 11, Margin = new Thickness(0, 6, 0, 2) });
            stack.Children.Add(freeTextEntry);

            if (isMulti)
            {
                var confirmBtn = new Button
                {
                    Text = "确认选择",
                    BackgroundColor = Color.FromArgb("#0f3460"),
                    TextColor = Color.FromArgb("#7ec8ff"),
                    BorderColor = Color.FromArgb("#7ec8ff"),
                    BorderWidth = 1, CornerRadius = 6, HeightRequest = 40, Margin = new Thickness(0, 10, 0, 0),
                };
                confirmBtn.Clicked += (_, _) =>
                {
                    args.SelectedOptions = checkBoxes!.Where(cb => cb.IsChecked)
                        .Select(cb => (string)((Label)((HorizontalStackLayout)cb.Parent).Children[1]).Text).ToList();
                    args.FreeTextResponse = string.IsNullOrWhiteSpace(freeTextEntry.Text?.Trim()) ? null : freeTextEntry.Text.Trim();
                    _ = MainPage.Navigation.PopModalAsync(true);
                };
                stack.Children.Add(confirmBtn);

                var cancelBtn = new Button { Text = "取消", BackgroundColor = Color.FromArgb("#2a2a3e"), TextColor = Color.FromArgb("#888888"), BorderColor = Color.FromArgb("#444444"), BorderWidth = 1, CornerRadius = 6, HeightRequest = 36 };
                cancelBtn.Clicked += (_, _) => _ = MainPage.Navigation.PopModalAsync(true);
                stack.Children.Add(cancelBtn);
            }
            else
            {
                var submitBtn = new Button { Text = "使用输入", IsEnabled = false, BackgroundColor = Color.FromArgb("#0f3460"), TextColor = Color.FromArgb("#7ec8ff"), BorderColor = Color.FromArgb("#7ec8ff"), BorderWidth = 1, CornerRadius = 6, HeightRequest = 36, Margin = new Thickness(0, 8, 0, 0) };
                freeTextEntry.TextChanged += (_, _) => submitBtn.IsEnabled = !string.IsNullOrWhiteSpace(freeTextEntry.Text);
                submitBtn.Clicked += (_, _) =>
                {
                    args.SelectedOption = null;
                    args.FreeTextResponse = string.IsNullOrWhiteSpace(freeTextEntry.Text?.Trim()) ? null : freeTextEntry.Text.Trim();
                    _ = MainPage.Navigation.PopModalAsync(true);
                };
                stack.Children.Add(submitBtn);

                var cancelBtn = new Button { Text = "取消（不选择）", BackgroundColor = Color.FromArgb("#2a2a3e"), TextColor = Color.FromArgb("#888888"), BorderColor = Color.FromArgb("#444444"), BorderWidth = 1, CornerRadius = 6, HeightRequest = 36, Margin = new Thickness(0, 8, 0, 0) };
                cancelBtn.Clicked += (_, _) =>
                {
                    args.SelectedOption = null;
                    args.FreeTextResponse = string.IsNullOrWhiteSpace(freeTextEntry.Text?.Trim()) ? null : freeTextEntry.Text.Trim();
                    _ = MainPage.Navigation.PopModalAsync(true);
                };
                stack.Children.Add(cancelBtn);
            }

            page.Content = new ScrollView { Content = stack };
            await MainPage.Navigation.PushModalAsync(page, true);
        });

    private Task ShowConfirmationDialogAsync(AgentConfirmationEventArgs args)
        => MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var allow = await MainPage.DisplayAlertAsync(
                "Agent · 操作确认", $"[Operation] {args.OperationKey}\n\n{args.Description}", "允许", "拒绝");

            if (!allow) { args.Result = AgentConfirmationResult.Deny; return; }

            args.Result = AgentConfirmationResult.AllowOnce;
        });

    private void OnAgentToolCalled() => ScheduleRefresh();
    private void OnVisualRefreshRequested() => ScheduleRefresh();

    private void OnExecutionLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleRefresh();
        ScrollExecutionLogToEnd();
    }

    /// <summary>
    /// Debounces layout refreshes to avoid flooding MAUI's layout system.
    /// MAUI layout passes are expensive — batch them.
    /// </summary>
    private void ScheduleRefresh()
    {
        if (_layoutRefreshPending) return;
        _layoutRefreshPending = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                _layoutRefreshPending = false;
                WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            }
            catch
            {
                // Swallow layout refresh exceptions during active processing.
            }
        });
    }

    // ── Agent chat ──────────────────────────────────────────────────────────

    private async void OnReloadMcp(object? sender, EventArgs e)
    {
        if (_workflowViewModel.GetHelper() is AgentHelper helper)
            await helper.LoadMcpServersAsync();
    }

    private async void OnSendToAgent(object? sender, EventArgs e)
    {
        var text = AgentInput?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        AgentInput!.Text = string.Empty;

        try
        {
            if (_workflowViewModel.AskCommand is IVeloxCommand cmd)
                await cmd.ExecuteAsync(text);
            else
                _workflowViewModel.AskCommand.Execute(text);
        }
        catch (Exception ex)
        {
            _workflowViewModel.AppendAgentError($"Send failed: {ex.Message}");
        }
    }

    private void OnAgentInputCompleted(object? sender, EventArgs e)
    {
        OnSendToAgent(sender, e);
    }

    // VeloxDev customization: 悬停高亮是这本 demo 的。overlay 默认什么都不画，订阅树的输入事件、
    // 把「现在轮到哪条线」交给它，它才照给定颜色画那一条 —— 换色/换画法都在这里改。
    private IInputEvents? _linkInput;

    private void SyncLinkInput()
    {
        if (_linkInput is not null)
        {
            _linkInput = null;
        }

        if (BindingContext is ITreeComponent tree && tree.GetHelper() is IInputEvents events)
        {
            _linkInput = events;
        }
    }

    // VeloxDev customization: Delete 归宿主 —— 库只把按键路由过来（target 就是指针停着的那条线），
    // 删不删由这里写（与悬停高亮同一条路）。
    private void HookLinkKeys(ITreeComponent tree)
    {
        if (tree.GetHelper() is not IInputEvents events) return;

        events.Input.KeyDown += (_, e) =>
        {
            if (e.Key != InputKey.Delete || e.Handle.PreventDefault) return;
            if (e.Target is not ILinkComponent link || !link.DeleteCommand.CanExecute(null)) return;

            link.DeleteCommand.Execute(null);
        };
    }

    // VeloxDev customization: 宿主自留的手势 —— 空白画布上 Shift+拖拽、落在任何地方的 Ctrl+拖拽。
    // 框架那一手（平移、节点拖动、插槽连线）在动手前都读这一笔的句柄，所以一次订阅同时覆盖空白处与卡片上。
    // 滚轮不在这张名单里：普通滚轮会以「汇报」的身份到达同一个订阅，但没有哪家适配器读它的裁决；
    // 框架真正执行到底的滚轮手势只有 Ctrl+滚轮缩放。
    // 订阅按**树实例**去重，而且用一张集合而不是「上一棵」：本 demo 的会话会被换上好几轮（A → B → A），
    // 只比上一棵的话回到 A 时会再订一遍 —— 同一棵树上挂两个订阅，每笔输入就送达两次（实测：滚动一格、
    // 日志两行、args 是同一个实例）。每换一次树都重订一次，与自动滚动同理。
    private static readonly HashSet<TreeViewModel> ProbedTrees = [];

    private static void VetoFrameworkGestures(TreeViewModel tree)
    {
        if (!ProbedTrees.Add(tree))
        {
            return;
        }

        ((IInputEvents)tree.GetHelper()).Input.PointerPressed += (_, e) =>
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
        // scroll, so this subscription is the only place that can redirect the notch.
        ((IInputEvents)tree.GetHelper()).Input.PointerWheelChanged += (_, e) =>
        {
            if (!e.Modifiers.HasFlag(InputModifiers.Shift)) return;

            e.Handle.PreventDefault = true;
            WorkflowInput.For(tree).Scroller?.ScrollBy(-e.DeltaY, 0d);
        };
    }

    // ── Node tool tree (drag a tool onto the canvas to create a node) ─────

    private void BuildToolbox(TreeViewModel tree)
    {
        if (_hookedToolbox is not null)
        {
            _hookedToolbox.PropertyChanged -= OnToolboxPropertyChanged;
            _hookedToolbox.NodeCreated -= OnToolboxNodeCreated;
        }

        ToolTreePanel.Children.Clear();
        _toolRows.Clear();
#if WINDOWS
        _toolRowByPlatform.Clear();
        _toolRowPlatform.Clear();
#endif

        var toolbox = tree.Toolbox;
        _hookedToolbox = toolbox;
        toolbox.PropertyChanged += OnToolboxPropertyChanged;
        toolbox.NodeCreated += OnToolboxNodeCreated;

        foreach (var group in toolbox.Groups)
        {
            ToolTreePanel.Children.Add(new Label
            {
                Text = $"{group.Title}  {group.CountText}",
                TextColor = Color.FromArgb("#A0A0A0"),
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                Margin = new Thickness(4, 4, 4, 2),
            });

            foreach (var item in group.Items)
            {
                var row = BuildToolRow(item);
                _toolRows.Add((row, item));
                ToolTreePanel.Children.Add(row);
            }
        }

        ApplyToolboxVisuals(toolbox);
    }

    private Border BuildToolRow(NodeToolItem item)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
            },
            ColumnSpacing = 8,
        };

        var accent = new BoxView
        {
            Color = ParseColor(item.Accent, Color.FromArgb("#94A3B8")),
            WidthRequest = 3,
            CornerRadius = 2,
            VerticalOptions = LayoutOptions.Fill,
        };

        var text = new VerticalStackLayout { Spacing = 1 };
        text.Add(new Label
        {
            Text = item.Title,
            TextColor = Color.FromArgb("#E7E7E7"),
            FontSize = 12,
            LineBreakMode = LineBreakMode.TailTruncation,
        });
        text.Add(new Label
        {
            Text = item.Description,
            TextColor = Color.FromArgb("#6E7681"),
            FontSize = 10,
            LineBreakMode = LineBreakMode.TailTruncation,
        });

        var size = new Label
        {
            Text = item.SizeText,
            TextColor = Color.FromArgb("#6E7681"),
            FontSize = 9.5,
            VerticalOptions = LayoutOptions.Center,
        };

        Grid.SetColumn(text, 1);
        Grid.SetColumn(size, 2);
        grid.Add(accent);
        grid.Add(text);
        grid.Add(size);

        var row = new Border
        {
            BackgroundColor = Colors.Transparent,
            StrokeThickness = 0,
            Padding = new Thickness(6, 5),
            Margin = new Thickness(0, 1),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
            Content = grid,
        };

#if WINDOWS
        row.HandlerChanged += (_, _) => TrackToolRow(row, item);
#else
        var recognizer = new PointerGestureRecognizer();
        recognizer.PointerPressed += (_, e) => OnFallbackToolRowPressed(item, e);
        row.GestureRecognizers.Add(recognizer);
#endif
        return row;
    }

    private void OnToolboxPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not NodeToolboxViewModel toolbox) return;
        if (Microsoft.Maui.ApplicationModel.MainThread.IsMainThread)
            ApplyToolboxVisuals(toolbox);
        else
            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => ApplyToolboxVisuals(toolbox));
    }

    private void OnToolboxNodeCreated(INodeComponent node) => ScheduleRefresh();

    private void ApplyToolboxVisuals(NodeToolboxViewModel toolbox)
    {
        ToolStatus.Text = toolbox.StatusText;

        var selection = Color.FromArgb("#1AFFFFFF");
        foreach (var (row, item) in _toolRows)
            row.BackgroundColor = item.IsSelected ? selection : Colors.Transparent;

        ToolDropGhost.IsVisible = toolbox.IsGhostVisible;
        if (!toolbox.IsGhostVisible) return;

        var accent = ParseColor(toolbox.ActiveAccent, Color.FromArgb("#94A3B8"));
        ToolDropGhost.Stroke = new SolidColorBrush(accent);
        GhostAccent.Color = accent;
        GhostChip.Stroke = new SolidColorBrush(accent);
        GhostTitle.Text = toolbox.ActiveTitle;
        GhostDesc.Text = toolbox.ActiveDescription;

        var designWidth = Math.Max(1d, toolbox.ActiveWidth);
        var designHeight = Math.Max(1d, toolbox.ActiveHeight);
        GhostContent.WidthRequest = designWidth;
        GhostContent.HeightRequest = designHeight;
        GhostContent.Scale = toolbox.ActiveWidth > 0d ? toolbox.GhostWidth / toolbox.ActiveWidth : 1d;

        AbsoluteLayout.SetLayoutBounds(ToolDropGhost, new Microsoft.Maui.Graphics.Rect(
            toolbox.GhostLeft, toolbox.GhostTop,
            Math.Max(1d, toolbox.GhostWidth), Math.Max(1d, toolbox.GhostHeight)));
    }

    private static Color ParseColor(string value, Color fallback)
    {
        try { return Color.FromArgb(value); }
        catch { return fallback; }
    }

    private static void SelectToolItem(TreeViewModel tree, NodeToolItem item)
    {
        foreach (var group in tree.Toolbox.Groups)
        {
            foreach (var tool in group.Items)
                tool.IsSelected = ReferenceEquals(tool, item);
        }
    }

    private enum ToolboxPointerKind { Pressed, Moved, Released, Exited }

    // Routes the toolbox drag through the tree's standard input relay (the shared toolbox view model
    // listens there), converting the pointer to canvas-local coordinates the same way the surface does.
    private void RouteToolboxPointer(ITreeComponent tree, ToolboxPointerKind kind, double x, double y)
    {
        var input = WorkflowInput.For(tree);
        var target = tree.HitTestVisibleLinks(x, y, input.HitRadius);
        var modifiers = InputModifiers.None;
        VeloxDev.WorkflowSystem.Input.PointerEventArgs args = kind switch
        {
            ToolboxPointerKind.Pressed => PointerEventPool.RentPressed(
                x, y, 0, modifiers, this, target,
                VeloxDev.WorkflowSystem.Input.MouseButton.Left, 1),
            ToolboxPointerKind.Moved => PointerEventPool.RentMoved(x, y, 0, modifiers, this, target),
            ToolboxPointerKind.Released => PointerEventPool.RentReleased(
                x, y, 0, modifiers, this, target,
                VeloxDev.WorkflowSystem.Input.MouseButton.Left, 1),
            _ => PointerEventPool.RentExited(0, 0, 0, modifiers, this, null),
        };
        input.Route(args);
    }

    private void EndToolboxGesture()
    {
        if (!_toolboxPointerActive) return;
        _toolboxPointerActive = false;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Exited, 0, 0);
    }

#if WINDOWS
    private void OnRootHandlerChanged(object? sender, EventArgs e)
    {
        var next = Handler?.PlatformView as Microsoft.UI.Xaml.UIElement;
        if (ReferenceEquals(next, _nativeRoot)) return;

        if (_nativeRoot is not null)
        {
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, _nativePressedHandler);
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, _nativeMovedHandler);
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerReleasedEvent, _nativeReleasedHandler);
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerCanceledEvent, _nativeCanceledHandler);
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerCaptureLostEvent, _nativeCaptureLostHandler);
            _nativeRoot.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerExitedEvent, _nativeExitedHandler);
            foreach (var accelerator in _nativeAccelerators)
                _nativeRoot.KeyboardAccelerators.Remove(accelerator);
            _nativeAccelerators.Clear();
        }

        _nativeRoot = next;
        if (_nativeRoot is null) return;

        AddNativeAccelerator(Windows.System.VirtualKey.Z, Windows.System.VirtualKeyModifiers.Control,
            () => ExecuteHistory(undo: true));
        AddNativeAccelerator(Windows.System.VirtualKey.Y, Windows.System.VirtualKeyModifiers.Control,
            () => ExecuteHistory(undo: false));
        AddNativeAccelerator(Windows.System.VirtualKey.Z,
            Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift,
            () => ExecuteHistory(undo: false));

        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, _nativePressedHandler!, true);
        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, _nativeMovedHandler!, true);
        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerReleasedEvent, _nativeReleasedHandler!, true);
        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerCanceledEvent, _nativeCanceledHandler!, true);
        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerCaptureLostEvent, _nativeCaptureLostHandler!, true);
        _nativeRoot.AddHandler(Microsoft.UI.Xaml.UIElement.PointerExitedEvent, _nativeExitedHandler!, true);
    }

    private void AddNativeAccelerator(
        Windows.System.VirtualKey key,
        Windows.System.VirtualKeyModifiers modifiers,
        Action action)
    {
        if (_nativeRoot is null) return;

        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Key = key,
            Modifiers = modifiers,
        };
        accelerator.Invoked += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        _nativeAccelerators.Add(accelerator);
        _nativeRoot.KeyboardAccelerators.Add(accelerator);
    }

    private void TrackToolRow(Border row, NodeToolItem item)
    {
        if (_toolRowPlatform.TryGetValue(row, out var previous))
        {
            _toolRowByPlatform.Remove(previous);
            _toolRowPlatform.Remove(row);
        }

        if (row.Handler?.PlatformView is not { } platformView) return;
        _toolRowByPlatform[platformView] = item;
        _toolRowPlatform[row] = platformView;
    }

    private NodeToolItem? FindToolRowItem(Microsoft.UI.Xaml.DependencyObject? source)
    {
        while (source is not null)
        {
            if (_toolRowByPlatform.TryGetValue(source, out var item)) return item;
            source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void OnNativePointerPressed(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is not Microsoft.UI.Xaml.DependencyObject source) return;
        if (FindToolRowItem(source) is not { } item) return;
        if (PART_Canvas.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement canvas) return;

        if (_toolboxPointerActive) EndToolboxGesture();

        var point = e.GetCurrentPoint(canvas).Position;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Pressed, point.X, point.Y);
        SelectToolItem(_workflowViewModel, item);
        _toolboxPointerActive = true;
    }

    private void OnNativePointerMoved(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_toolboxPointerActive) return;
        if (PART_Canvas.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement canvas) return;

        var point = e.GetCurrentPoint(canvas).Position;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Moved, point.X, point.Y);
    }

    private void OnNativePointerReleased(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_toolboxPointerActive) return;
        var tree = _workflowViewModel;
        _toolboxPointerActive = false;

        if (PART_Canvas.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement canvas)
        {
            var point = e.GetCurrentPoint(canvas).Position;
            RouteToolboxPointer(tree, ToolboxPointerKind.Moved, point.X, point.Y);
            RouteToolboxPointer(tree, ToolboxPointerKind.Released, point.X, point.Y);
        }
    }

    private void OnNativePointerCanceled(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => EndToolboxGesture();

    private void OnNativePointerCaptureLost(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => EndToolboxGesture();

    private void OnNativePointerExited(object? sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => EndToolboxGesture();
#else
    private void OnFallbackToolRowPressed(NodeToolItem item, Microsoft.Maui.Controls.PointerEventArgs e)
    {
        if (e.GetPosition(PART_Canvas) is not { } point) return;
        if (_toolboxPointerActive) EndToolboxGesture();
        _toolboxPointerActive = true;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Pressed, point.X, point.Y);
        SelectToolItem(_workflowViewModel, item);
    }

    private void OnFallbackPointerMoved(object? sender, Microsoft.Maui.Controls.PointerEventArgs e)
    {
        if (!_toolboxPointerActive || e.GetPosition(PART_Canvas) is not { } point) return;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Moved, point.X, point.Y);
    }

    private void OnFallbackPointerReleased(object? sender, Microsoft.Maui.Controls.PointerEventArgs e)
    {
        if (!_toolboxPointerActive || e.GetPosition(PART_Canvas) is not { } point) return;
        _toolboxPointerActive = false;
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Moved, point.X, point.Y);
        RouteToolboxPointer(_workflowViewModel, ToolboxPointerKind.Released, point.X, point.Y);
    }

    private void OnFallbackPointerExited(object? sender, Microsoft.Maui.Controls.PointerEventArgs e)
        => EndToolboxGesture();
#endif

}
