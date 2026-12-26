using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvalonMarkdown.ViewModels;
using AvalonMarkdown.Views;
using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using System;
using System.Collections.Specialized;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using WorkflowBehaviors = VeloxDev.WorkflowSystem.AttachedBehaviors;
using PlatformInput = Avalonia.Input;
using Wf = VeloxDev.WorkflowSystem;

namespace Demo;

public partial class WorkflowView : UserControl
{
    private TreeViewModel _workflowViewModel = new();
    private readonly WorkflowElementCatalog _elements;
    private WindowNotificationManager _manager;

    // 当前树背后的会话：它持有日志文件的句柄与控制器上的会话配置。换树时先释放它，
    // 否则第二棵树第一次运行会去开同一个 log 文件（FileShare.Read）而失败。
    private WorkflowDemoSession? _session;
    private NodeToolboxViewModel? _hookedToolbox;
    private double _nodeLayoutTolerance = 8d;

    // 面板的树，建立在当前显示的 helper 子系统上。留成字段是因为它要被从建它时的作用域上摘下来：
    // 换工作流会换 helper，留在旧树上的订阅会一直重建一个没人看的面板。
    private SubAgentTreeViewModel? _subAgentTree;

    // 面板计时背后的时钟。库有意不持有定时器——会 tick 的面板与承载它的进程生命周期不同——所以由演示提供
    // 它已经有的那一个；一秒是「分/秒」标签还显得活着的最粗速率。
    private DispatcherTimer? _subAgentTick;

    // 把一串「表面过期」请求合并成一次刷新。一轮 Agent 会发几十次工具调用、每次都要刷新，而这里的刷新是全量的——
    // 没有它，编辑器整轮都在背靠背地刷新。按视图一次而不是按请求一次，合并正是要点；刷新在调用时才解析树，
    // 所以跨会话切换仍然有效。
    private readonly CoalescedRefresh _surfaceRefresh;
    private TopLevel? _shortcutScope;

    // 面板按增量喂：正文追加尾块，推理与工具调用走按 id 更新的步骤块。
    private readonly ConversationMarkdownStream _conversationStream;

    public WorkflowView()
    {
        InitializeComponent();

        _conversationStream = new ConversationMarkdownStream(ConversationView);

        // 跳到 Background 是有意的——本视图给 Agent 自身更新用的就是这个优先级——这样一串刷新永远抢不到输入前面。
        _surfaceRefresh = new CoalescedRefresh(
            () => WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this),
            action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background));

        // 每次滚动/视口变化都让画布信息 HUD 保持最新：它读 helper.Viewport（由表面行为刷新），其余订阅模型。
        PART_ScrollViewer.ScrollChanged += (_, _) => InfoOverlay.Refresh();

        DataContext = _workflowViewModel;
        _elements = new WorkflowElementCatalog(_workflowViewModel);
        ElementNodeList.ItemsSource = _elements.Nodes;
        ElementSlotList.ItemsSource = _elements.Slots;
        ElementLinkList.ItemsSource = _elements.Links;
        _elements.Changed += (_, _) => ElementStatus.Text = _elements.Summary;
        ElementStatus.Text = _elements.Summary;
        _manager = new WindowNotificationManager(TopLevel.GetTopLevel(this)) { MaxItems = 3 };

        ConversationView.OnReady += OnConversationReady;
        ConversationView.ChoiceSubmitted += OnChoiceSubmitted;

        // The command-center hint is a promise: wire the shortcuts it advertises. Tunnel at the TopLevel so
        // focus lost after a deletion still reaches them.
        AttachedToVisualTree += (_, _) => AttachShortcuts();
        DetachedFromVisualTree += (_, _) => DetachShortcuts();

        SubscribeAutoScroll(_workflowViewModel);
        VetoFrameworkGestures(_workflowViewModel);

        InitializeNetworkDemo();
        InitializeMcp();
    }

    // 侧栏是恒暗的；预览默认跟随系统主题，浅色模式下会露出一块白底。按同一套配色钉死，并把状态徽标的
    // 光晕换成侧栏标题的蓝色。
    private async void OnConversationReady(object? sender, EventArgs e)
    {
        var theme = new MarkdownThemeViewModel
        {
            ChatAccentR = 126,
            ChatAccentG = 200,
            ChatAccentB = 255,
        };

        try
        {
            await ConversationView.ApplyCustomCssAsync(theme.GenerateCss());
        }
        catch (Exception ex)
        {
            // 样式是增强项：应用失败最多让预览换个底色，不该影响 Agent 面板本身。
            System.Diagnostics.Debug.WriteLine($"[Demo] Markdown theme failed: {ex}");
        }
    }

    // 左侧活动栏在资源管理器 / 运行 / MCP 之间切换；同一时刻只显示一页。
    private void OnActivityClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string view }) return;

        SetSidebarVisible(true);
        ShowSidebarPage(view);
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
    }

    // 底部两个入口：把右侧检查器切到属性 / AI。它们与面板内的标签是同一状态的两个入口。
    private void OnInspectorActivityClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string view }) return;

        SetInspectorVisible(true);
        ShowInspectorPage(view);
    }

    private void OnRightTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string view }) return;
        ShowInspectorPage(view);
    }

    private void ShowInspectorPage(string view)
    {
        PropertiesPanel.IsVisible = view == "properties";
        AgentPanel.IsVisible = view == "agent";
        PropertiesTab.IsChecked = view == "properties";
        AgentTab.IsChecked = view == "agent";
        InspectorPropertiesActivity.IsChecked = view == "properties";
        InspectorAgentActivity.IsChecked = view == "agent";
    }

    // 主区域标签：流程图与执行输出共用同一块画布区，切页而不是另开窗口。
    private void OnMainTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string view }) return;
        SelectMainTab(view);
    }

    private void SelectMainTab(string view)
    {
        WorkflowContainer.IsVisible = view == "canvas";
        OutputPanel.IsVisible = view == "output";
        CanvasTab.IsChecked = view == "canvas";
        OutputTab.IsChecked = view == "output";
        OutputActivity.IsChecked = view == "output";
    }

    private void OnOutputActivityClick(object? sender, RoutedEventArgs e)
        => SelectMainTab("output");

    // 菜单/命令中心的统一入口：面板名的词表与活动栏、右侧标签一致。
    private void OnShowPanelMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string view }) return;

        switch (view)
        {
            case "properties":
            case "agent":
                SetInspectorVisible(true);
                ShowInspectorPage(view);
                break;
            case "output":
                SelectMainTab("output");
                break;
            default:
                SetSidebarVisible(true);
                ShowSidebarPage(view);
                ExplorerActivity.IsChecked = view == "explorer";
                RunActivity.IsChecked = view == "run";
                McpActivity.IsChecked = view == "mcp";
                break;
        }
    }

    private void OnToggleSidebar(object? sender, RoutedEventArgs e)
        => SetSidebarVisible(!SidebarHost.IsVisible);

    private void OnToggleInspector(object? sender, RoutedEventArgs e)
        => SetInspectorVisible(!InspectorHost.IsVisible);

    private void SetSidebarVisible(bool visible)
    {
        SidebarHost.IsVisible = visible;
        LeftSplitter.IsVisible = visible;
        WorkbenchGrid.ColumnDefinitions[1].Width = new GridLength(visible ? 272 : 0);
        WorkbenchGrid.ColumnDefinitions[2].Width = new GridLength(visible ? 4 : 0);
    }

    private void SetInspectorVisible(bool visible)
    {
        InspectorHost.IsVisible = visible;
        RightSplitter.IsVisible = visible;
        WorkbenchGrid.ColumnDefinitions[4].Width = new GridLength(visible ? 4 : 0);
        WorkbenchGrid.ColumnDefinitions[5].Width = new GridLength(visible ? 348 : 0);
    }

    private void OnOpenCommandCenter(object? sender, RoutedEventArgs e)
        => CommandCenterButton.Flyout?.ShowAt(CommandCenterButton);

    private void OnShowAbout(object? sender, RoutedEventArgs e)
    {
        _manager.Show(new Notification(
            "VeloxDev — Workflow Studio",
            "演示宿主：工作流画布、运行门、Agent 与 MCP 面板都在这一套外壳里。",
            NotificationType.Information));
    }

    private void AttachShortcuts()
    {
        var top = TopLevel.GetTopLevel(this);
        if (ReferenceEquals(_shortcutScope, top)) return;
        DetachShortcuts();
        _shortcutScope = top;
        _shortcutScope?.AddHandler(PlatformInput.InputElement.KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
    }

    private void DetachShortcuts()
    {
        _shortcutScope?.RemoveHandler(PlatformInput.InputElement.KeyDownEvent, OnGlobalKeyDown);
        _shortcutScope = null;
    }

    private void OnGlobalKeyDown(object? sender, PlatformInput.KeyEventArgs e)
    {
        if ((e.KeyModifiers & PlatformInput.KeyModifiers.Control) == 0) return;

        bool shift = (e.KeyModifiers & PlatformInput.KeyModifiers.Shift) != 0;

        switch (e.Key)
        {
            case PlatformInput.Key.P when shift:
                OnOpenCommandCenter(null, new RoutedEventArgs());
                e.Handled = true;
                break;
            case PlatformInput.Key.S:
                SaveWorkflow(null, new RoutedEventArgs());
                e.Handled = true;
                break;
            case PlatformInput.Key.O:
                SelectWorkflow(null, new RoutedEventArgs());
                e.Handled = true;
                break;
            case PlatformInput.Key.Z:
                ExecuteHistory(undo: !shift);
                e.Handled = true;
                break;
            case PlatformInput.Key.Y:
                ExecuteHistory(undo: false);
                e.Handled = true;
                break;
        }
    }

    private void ExecuteHistory(bool undo)
    {
        var command = undo ? _workflowViewModel.UndoCommand : _workflowViewModel.RedoCommand;
        if (command.CanExecute(null)) command.Execute(null);
    }

    // 自定义标题栏：空白处拖动窗口，双击切换最大化；按钮与菜单自己处理点击。
    private void OnTitleBarPointerPressed(object? sender, PlatformInput.PointerPressedEventArgs e)
    {
        if (e.Source is Control source &&
            (source.FindAncestorOfType<Button>(includeSelf: true) is not null ||
             source.FindAncestorOfType<MenuItem>(includeSelf: true) is not null))
            return;

        if (TopLevel.GetTopLevel(this) is not Window window) return;

        if (e.ClickCount == 2)
        {
            ToggleMaximize(window);
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            window.BeginMoveDrag(e);
    }

    private void OnMinimizeWindow(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.WindowState = WindowState.Minimized;
    }

    private void OnMaximizeWindow(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            ToggleMaximize(window);
    }

    private void OnCloseWindow(object? sender, RoutedEventArgs e)
        => (TopLevel.GetTopLevel(this) as Window)?.Close();

    private void ToggleMaximize(Window window)
    {
        window.WindowState = window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    /// <summary>
    /// Rebuilds the permission-group checkboxes from the helper's current grant. Run on every tree swap
    /// because a loaded tree arrives with its own helper and must not show the previous session's grant.
    /// </summary>
    private void InitializePermissionMode()
    {
        if (_workflowViewModel.GetHelper() is not AgentHelper helper) return;

        PermissionGroupPanel.Children.Clear();
        foreach (var group in AgentPermissionGroups.All)
        {
            var check = new CheckBox
            {
                Content = group.ToString(),
                IsChecked = helper.Config.Permissions.HasFlag(group),
                Tag = group,
                FontSize = 11,
                Margin = new Thickness(0, 0, 8, 0),
            };
            check.IsCheckedChanged += OnPermissionGroupChanged;
            
            PermissionGroupPanel.Children.Add(check);
        }
    }

    /// <summary>Recomposes the granted permission flags from the checked groups and applies them at runtime.</summary>
    private void OnPermissionGroupChanged(object? sender, RoutedEventArgs e)
    {
        if (_workflowViewModel.GetHelper() is not AgentHelper helper) return;

        var granted = AgentPermissions.None;
        foreach (var child in PermissionGroupPanel.Children)
        {
            if (child is CheckBox { IsChecked: true, Tag: AgentPermissions group })
                granted |= group;
        }

        helper.Config.Permissions = granted;
    }

    private void InitializeMcp()
    {
        if (_workflowViewModel.GetHelper() is not AgentHelper helper) return;
        helper.Mcp.SetSynchronizationContext(SynchronizationContext.Current);
        McpStatusPanel.DataContext = helper.Mcp.Status;
        _ = helper.LoadMcpServersAsync();
    }

    private async void OnReloadMcp(object? sender, RoutedEventArgs e)
    {
        if (_workflowViewModel.GetHelper() is AgentHelper helper)
            await helper.LoadMcpServersAsync();
    }

    /// <summary>
    /// Attaches the sub-agent panel to a helper's subsystem.
    /// <para>
    /// Unlike <see cref="AgentHelper.Mcp"/> — a property initializer, and so already there when the view is
    /// constructed — the sub-agent subsystem is built inside <c>ProvideAgent</c>, after the key has been read
    /// and the chat client resolved. So it is looked for at attach time rather than assumed, and a host
    /// without a key simply has no panel.
    /// </para>
    /// </summary>
    private void AttachSubAgents(AgentHelper helper)
    {
        if (helper.SubAgents is not { } scope)
        {
            SubAgentPanel.IsVisible = false;
            return;
        }

        // Built here, on the UI thread, and not in the constructor: the tree captures the context it
        // marshals its rebuilds to, so it has to be born on the thread that will render it.
        _subAgentTree = new SubAgentTreeViewModel(scope);
        SubAgentPanel.DataContext = _subAgentTree;
        SubAgentPanel.IsVisible = true;
        StartSubAgentTick();
    }

    /// <summary>
    /// Starts the elapsed-time clock. It runs for as long as the panel is attached rather than only while a
    /// child is running: a child can be spawned at any moment by an agent that is itself one of the children,
    /// so "nothing is running right now" is not a state this can reliably observe and wake up from.
    /// </summary>
    private void StartSubAgentTick()
    {
        _subAgentTick ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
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

    /// <summary>
    /// Detaches the panel. Disposing the tree only unsubscribes it — the children it was showing keep
    /// running, because closing a panel is not a decision about the work the panel described.
    /// </summary>
    private void DetachSubAgents()
    {
        StopSubAgentTick();
        SubAgentPanel.DataContext = null;
        SubAgentPanel.IsVisible = false;
        _subAgentTree?.Dispose();
        _subAgentTree = null;
    }

    private async void SaveWorkflow(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var folder = await topLevel.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = "保存 Workflow.json 到指定的目录中"
            });
        if (folder.Count < 1) return;
        var path = folder[0].TryGetLocalPath();
        if (path is null) return;
        _workflowViewModel.SaveCommand.Execute(Path.Combine(path, "Workflow.json"));
        _manager.Show(new Notification("OK", $"Workflow Saved At {path}"));
    }

    private async void SelectWorkflow(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var file = await topLevel.StorageProvider.OpenFilePickerAsync(
           new FilePickerOpenOptions
           {
               Title = "从Json文件加载工作流",
               AllowMultiple = false,
               FileTypeFilter = [FilePickerFileTypes.Json]
           });
        if (file.Count < 1) return;
        var path = file[0].TryGetLocalPath();
        await using var value = await file[0].OpenReadAsync();
        using var ms = new MemoryStream();
        await value.CopyToAsync(ms);
        ms.Position = 0;
        using var reader = new StreamReader(ms);
        var json = await reader.ReadToEndAsync();
        var success = json.TryDeserialize<TreeViewModel>(out var result);
        if (success && result is not null)
        {
            // The surface restores the saved viewport position by itself when the tree is attached below.
            result.Layout.UpdateCommand.Execute(null);

            UnsubscribeAutoScroll(_workflowViewModel);
            _session?.Dispose();

            // 从文件来的树也要有会话配置：否则控制器上的 Compile/Run 没有日志、观察者与运行管理器行。
            _session = WorkflowDemoSession.FromTree(result);
            _workflowViewModel = result;
            DataContext = _workflowViewModel;
            _elements.SetTree(_workflowViewModel);
            BindToolbox(_workflowViewModel);
            SubscribeAutoScroll(_workflowViewModel);
            VetoFrameworkGestures(_workflowViewModel);
            WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            InitializePermissionMode();
            _manager.Show(new Notification("OK", $"Workflow Loaded From {path}"));
        }
    }

    private void LoadNetworkDemo(object? sender, RoutedEventArgs e)
    {
        InitializeNetworkDemo();
        _manager.Show(new Notification("OK", "Workflow demo loaded."));
    }

    private void InitializeNetworkDemo()
    {
        UnsubscribeAutoScroll(_workflowViewModel);
        _session?.Dispose();
        _session = WorkflowDemoSession.Create();
        _workflowViewModel = _session.Tree;
        HookLinkKeys(_workflowViewModel);
        DataContext = _workflowViewModel;
        _elements.SetTree(_workflowViewModel);
        BindToolbox(_workflowViewModel);
        SubscribeAutoScroll(_workflowViewModel);
        VetoFrameworkGestures(_workflowViewModel);
        _workflowViewModel.Layout.UpdateCommand.Execute(null);
        WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
        InitializePermissionMode();

    }

    // ── Run manager ──────────────────────────────────────────────────────────

    private static WorkflowRunTaskViewModel? RunTaskOf(object? sender)
        => (sender as Control)?.DataContext as WorkflowRunTaskViewModel;

    private void OnPauseRunTask(object? sender, RoutedEventArgs e) => RunTaskOf(sender)?.Pause();

    private void OnResumeRunTask(object? sender, RoutedEventArgs e) => RunTaskOf(sender)?.Resume();

    private void OnStopRunTask(object? sender, RoutedEventArgs e) => RunTaskOf(sender)?.Stop();

    private void OnStartRunTask(object? sender, RoutedEventArgs e) => RunTaskOf(sender)?.Start();

    private void OnRemoveRunTask(object? sender, RoutedEventArgs e)
    {
        if (RunTaskOf(sender) is { } task) _workflowViewModel.Runs.Remove(task);
    }

    private void OnClearFinishedRuns(object? sender, RoutedEventArgs e)
        => _workflowViewModel.Runs.ClearFinished();

    private async void OnSendToAgent(object? sender, RoutedEventArgs e)
    {
        var text = AgentInput?.Text?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        await SendToAgentAsync(text);
    }

    // 选择栏的答案直接进入下一轮：模型用 choice 围栏提问，用户点选后这里把标签当回答发回去。
    private void OnChoiceSubmitted(object? sender, MarkdownChoiceEventArgs e)
    {
        // Host-owned selections are awaited by ShowSelectionDialogAsync itself; only
        // assistant-authored fences start another turn.
        if (e.Choice.Id.StartsWith("selection-", StringComparison.Ordinal)) return;
        if (e.Choice.Labels.Count == 0 && string.IsNullOrEmpty(e.Choice.FreeText)) return;

        var answer = e.Choice.Labels.Count > 0
            ? $"我选择：{string.Join("、", e.Choice.Labels)}"
            : e.Choice.FreeText!;
        if (Dispatcher.UIThread.CheckAccess()) _ = SendToAgentAsync(answer);
        else Dispatcher.UIThread.Post(() => _ = SendToAgentAsync(answer));
    }

    private async Task SendToAgentAsync(string text)
    {
        AgentInput!.Text = string.Empty;

        try
        {
            // 等这一轮真正结束再收尾：ExecuteAsync 在调用被接受时就返回，步骤块会一直停在「进行中」。
            await _workflowViewModel.AskCommand.ExecuteAndWaitAsync(text);
        }
        catch (Exception ex)
        {
            // 运行自己的失败已经进了转录；这里只保证面板的开启步骤仍然收尾。
            System.Diagnostics.Debug.WriteLine($"[Demo] Agent turn failed: {ex}");
        }
        finally
        {
            _conversationStream.Settle();
        }
    }

    private void OnAgentInputKeyDown(object? sender, PlatformInput.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter)
        {
            OnSendToAgent(sender, e);
            e.Handled = true;
        }
    }

    /// <summary>
    /// The presses this host has claimed: Shift-drag on the empty canvas, and Ctrl-drag anywhere — the
    /// framework's own hand stands down and the host's takes over.
    /// </summary>
    /// <remarks>
    /// Subscribe, test the condition, set <c>PreventDefault</c> — the whole starting point of a press-and-drag
    /// interaction of one's own. One subscription covers the blank canvas and the cards alike, because the refusal
    /// is read wherever the framework's hand would have started: pan, node drag and slot connection. The wheel is
    /// not on that list — a plain wheel reaches this same subscription as a report and no adapter reads its
    /// verdict, while Ctrl+wheel zoom is the only wheel gesture the framework itself runs. Re-subscribed on every
    /// tree swap, the same way auto-scroll is: the tree on screen is not the one the constructor started with.
    /// </remarks>
    private void VetoFrameworkGestures(TreeViewModel tree)
    {
        ((IInputEvents)tree.GetHelper()).Input.PointerPressed += (_, e) =>
        {
            if (e.Modifiers.HasFlag(InputModifiers.Control))
            {
                if (e.Target is INodeComponent node) AgentSelection.Toggle(node);
                e.Handle.PreventDefault = true;
            }
            else if (e.Button == MouseButton.Right)
            {
                if (e.Target is INodeComponent node)
                {
                    if (tree.NodeSelection.IsSelected(node))
                        ShowGroupContextMenu(e.Source as Control);
                    else
                        ShowNodeLayoutMenu(node, e.Source as Control);
                    e.Handle.PreventDefault = true;
                }
                else if (e.Target is ISlotComponent slot
                         && slot.Parent is INodeComponent owner
                         && tree.NodeSelection.IsSelected(owner))
                {
                    ShowGroupContextMenu(e.Source as Control);
                    e.Handle.PreventDefault = true;
                }
                else if (tree.NodeSelection.ContainsFramePoint(e.Position.Horizontal, e.Position.Vertical))
                {
                    ShowGroupContextMenu(e.Source as Control);
                    e.Handle.PreventDefault = true;
                }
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

    /// <summary>Demo-only: actions for the current multi-node selection.</summary>
    private void ShowGroupContextMenu(Control? source)
    {
        var tree = _workflowViewModel;
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };

        var delete = new MenuItem { Header = "删除组内所有成员" };
        delete.Click += (_, _) =>
        {
            var count = tree.NodeSelection.DeleteSelected();
            ElementStatus.Text = $"已删除 {count} 个选中节点";
            WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
        };
        menu.Items.Add(delete);

        var fork = new MenuItem { Header = "Fork 组内成员（含一样的连接关系）" };
        fork.Click += (_, _) =>
        {
            var (nodes, links) = tree.NodeSelection.ForkSelected();
            ElementStatus.Text = $"已 Fork {nodes} 个节点 · {links} 条连接";
            WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
        };
        menu.Items.Add(fork);

        menu.Open(source ?? this);
    }

    /// <summary>Demo-only: the node's own right-click menu, built from the shared layout presets.</summary>
    private void ShowNodeLayoutMenu(INodeComponent node, Control? source)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };

        var layout = new MenuItem { Header = "自动布局" };
        foreach (var (label, traversal) in WorkflowLayoutDemo.Traversals)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => ApplyNodeLayout(node, traversal);
            layout.Items.Add(item);
        }
        menu.Items.Add(layout);

        var tolerance = new MenuItem { Header = "布局容差" };
        foreach (var (label, value) in WorkflowLayoutDemo.Tolerances)
        {
            var item = new MenuItem
            {
                Header = label,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = Math.Abs(_nodeLayoutTolerance - value) < 1e-9,
            };
            item.Click += (_, _) => _nodeLayoutTolerance = value;
            tolerance.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(tolerance);

        menu.Open(source ?? this);
    }

    private void ApplyNodeLayout(INodeComponent node, WorkflowLayoutTraversal traversal)
    {
        try
        {
            var result = WorkflowLayoutDemo.Arrange(node, traversal, _nodeLayoutTolerance);
            ElementStatus.Text = WorkflowLayoutDemo.Describe(result, $"从 {node.GetType().Name}");
            WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
        }
        catch (Exception ex)
        {
            ElementStatus.Text = $"布局失败：{ex.Message}";
        }
    }

    private void SubscribeAutoScroll(TreeViewModel vm)
    {
        vm.ExecutionLog.CollectionChanged += OnExecutionLogChanged;
        if (vm.GetHelper() is AgentHelper helper)
        {
            // Inlined directly: the tool is always registered, so the handler fires as soon as it is assigned here
            helper.SelectionHandler = ShowSelectionDialogAsync;
            helper.ConfirmationHandler = ShowConfirmationDialogAsync;
            helper.ToolCalled += OnAgentToolCalled;
            helper.VisualRefreshRequested += OnVisualRefreshRequested;

            AttachSubAgents(helper);
            _conversationStream.Attach(helper.Transcript);
        }
    }

    private void UnsubscribeAutoScroll(TreeViewModel vm)
    {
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
        _conversationStream.Detach();
    }

    // ── Agent interaction dialogs ────────────────────────────────────────────

    // 选择直接落在对话面板里：Agent 通过 choice 围栏提问，答案经 WebView 桥异步返回；
    // 等待期间不占用弹窗，也不打断正文流。
    private async Task ShowSelectionDialogAsync(AgentSelectionEventArgs args)
    {
        var id = "selection-" + Guid.NewGuid().ToString("N");
        var result = await _conversationStream.AskChoiceAsync(
            id, args.Prompt, args.Options, args.AllowMultiSelect,
            args.FreeTextPrompt, CancellationToken.None);

        if (result.Multiple)
            args.SelectedOptions = result.Values;
        else
            args.SelectedOption = result.Values.Count > 0 ? result.Values[0] : null;
        args.FreeTextResponse = result.FreeText;
    }

    private async Task ShowConfirmationDialogAsync(AgentConfirmationEventArgs args)
    {
        var result = AgentConfirmationResult.Deny;
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var operationKey = args.OperationKey;
            var description = args.Description;

            var dialog = new Window
            {
                Title = "Agent · 操作确认",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false,
                Background = new SolidColorBrush(Color.Parse("#1a1a2e")),
            };

            // ── Header ────────────────────────────────────────────────────
            var headerPanel = new StackPanel { Spacing = 4, Margin = new Thickness(18, 14) };
            headerPanel.Children.Add(new TextBlock
            {
                Text = "Agent · 操作确认",
                Foreground = new SolidColorBrush(Color.Parse("#ffd166")),
                FontSize = 13,
                FontWeight = FontWeight.Bold,
            });
            headerPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#2a1f00")),
                BorderBrush = new SolidColorBrush(Color.Parse("#ffd166")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 6),
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = operationKey,
                    Foreground = new SolidColorBrush(Color.Parse("#ffd166")),
                    FontSize = 11,
                    FontFamily = new FontFamily("Consolas,Menlo,monospace"),
                },
            });
            var header = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#16213e")),
                Child = headerPanel,
            };

            // ── Body ──────────────────────────────────────────────────────
            var bodyPanel = new StackPanel { Spacing = 16, Margin = new Thickness(18, 14) };
            bodyPanel.Children.Add(new TextBlock
            {
                Text = description,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#e0e0e0")),
                FontSize = 12,
            });

            // ── Buttons ───────────────────────────────────────────────────
            static Button MakeBtn(string label, string bg, string fg, string border) => new()
            {
                Content = label,
                Padding = new Thickness(16, 9),
                FontSize = 12,
                Background = new SolidColorBrush(Color.Parse(bg)),
                Foreground = new SolidColorBrush(Color.Parse(fg)),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.Parse(border)),
                CornerRadius = new CornerRadius(6),
            };

            var denyBtn   = MakeBtn("拒绝",            "#3b0000", "#ff6b6b", "#ff6b6b");
            var onceBtn   = MakeBtn("允许",       "#0f3460", "#7ec8ff", "#7ec8ff");

            denyBtn.Click   += (_, _) => { result = AgentConfirmationResult.Deny;        dialog.Close(); };
            onceBtn.Click   += (_, _) => { result = AgentConfirmationResult.AllowOnce;   dialog.Close(); };

            bodyPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Right,
                Children = { denyBtn, onceBtn },
            });

            dialog.Content = new StackPanel
            {
                Background = new SolidColorBrush(Color.Parse("#1a1a2e")),
                Children = { header, bodyPanel },
            };

            var owner = TopLevel.GetTopLevel(this) as Window;
            if (owner is not null)
                await dialog.ShowDialog(owner);
            else
                dialog.Show();
        });
        args.Result = result;
    }

    // Both entry points land here — a tool call and an explicit visual-refresh request mean the same thing to
    // the surface, so they share the one coalescer.
    private void OnAgentToolCalled() => _surfaceRefresh.Request();

    private void OnVisualRefreshRequested() => _surfaceRefresh.Request();

    private void OnExecutionLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScrollToEnd(ExecutionLogScroller);
    }

    private static void ScrollToEnd(ScrollViewer? scroller)
    {
        if (scroller is null) return;
        scroller.Offset = new Vector(scroller.Offset.X, scroller.Extent.Height);
    }

    private void OnLocateElement(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not WorkflowElementEntry entry) return;

        ElementStatus.Text = _elements.Locate(entry)
            ? $"已定位 {entry.Label}"
            : "没有可用的表面，或该元素还没有有限坐标";
    }

    private void OnDeleteElement(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not WorkflowElementEntry entry) return;

        DeleteElement(entry);
    }

    private void OnLocateSelectedElement(object? sender, RoutedEventArgs e)
    {
        if (_workflowViewModel.SelectedElement is not { } entry) return;

        ElementStatus.Text = _elements.Locate(entry)
            ? $"已定位 {entry.Label}"
            : "没有可用的表面，或该元素还没有有限坐标";
    }

    private void OnDeleteSelectedElement(object? sender, RoutedEventArgs e)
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

    // 工具行的按下经隧道相先到树输入路由，这里只把被点的工具行标为选中；移动、落点与松手创建
    // 都由 TreeViewModel.Toolbox 订的 VeloxDev 抽象输入驱动。
    private void OnToolPointerPressed(object? sender, PlatformInput.PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: NodeToolItem item }
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            item.IsSelected = true;
            e.Handled = true;
            // Avalonia 的 MouseDevice 在按下时给命中的控件加隐式 capture；不放开的话，指针一离开工具行，
            // PointerOver 变空，宿主会收到一次假的 PointerExited 把拖动取消。
            e.Pointer.Capture(null);
        }
    }

    private void BindToolbox(TreeViewModel tree)
    {
        if (_hookedToolbox is not null) _hookedToolbox.NodeCreated -= OnToolboxNodeCreated;
        _hookedToolbox = tree.Toolbox;
        _hookedToolbox.NodeCreated += OnToolboxNodeCreated;
    }

    // 新节点走的是模型命令；表面按同一棵树重算一次可见区，新节点视图立刻物化。
    private void OnToolboxNodeCreated(INodeComponent node)
        => WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);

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
}
