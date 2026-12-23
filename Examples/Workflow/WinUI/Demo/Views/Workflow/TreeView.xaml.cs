using Demo.ViewModels;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.WorkflowSystem.Input;
using WorkflowBehaviors = VeloxDev.WorkflowSystem.AttachedBehaviors;

namespace Demo.Views
{
    public sealed partial class TreeView : UserControl
    {
        private TreeViewModel ViewModel = new();
        private readonly WorkflowElementCatalog _elements;
        private readonly MenuFlyout _nodeLayoutMenu = new();
        private INodeComponent? _nodeLayoutTarget;
        private NodeToolboxViewModel? _hookedToolbox;
        private double _nodeLayoutTolerance = 8d;

        // 一次只同步一侧：用户点列表 -> 写 ViewModel，ViewModel 变化 -> 选列表。
        // 没有这两个门，两边的 SelectionChanged 会互相再触发一次。
        private bool _syncingElementSelection;
        private bool _syncingRunSelection;

        private string _sidebarPage = "explorer";
        private string _inspectorPage = "properties";
        private bool _outputTabActive;

        private static readonly SolidColorBrush ActivityAccent =
            new(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x00, 0x7A, 0xCC));
        private static readonly SolidColorBrush ActivityIdle =
            new(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0x9D, 0x9D, 0x9D));
        private static readonly SolidColorBrush TransparentBrush =
            new(Microsoft.UI.Colors.Transparent);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public TreeView()
        {
            InitializeComponent();

            // The element lists render WorkflowElementCatalog (shared with the other full demos); this
            // control only binds it and forwards Locate / Delete. Rebound per tree swap below.
            _elements = new WorkflowElementCatalog(ViewModel);
            ElementNodeList.ItemsSource = _elements.Nodes;
            ElementSlotList.ItemsSource = _elements.Slots;
            ElementLinkList.ItemsSource = _elements.Links;
            _elements.Changed += OnElementsChanged;
            ElementStatus.Text = _elements.Summary;

            // Demo-only policy: layout is offered on the node itself, so no sidebar controls are needed.
            BuildNodeLayoutMenu();
            // handledEventsToo: node children may mark the routed event handled; we still want the card's
            // layout menu, except over a text input (that keeps its own text menu).
            AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnNodeRightTapped), true);

            // Keep the canvas-info HUD current on every scroll / viewport change. The overlay subscribes to
            // the Core model itself (scale / actual size / visible items); the scroll and content offsets come
            // from the grid decorator's DPs, which WorkflowSurfaceBehavior pushes on this same event. WinUI's
            // ScrollViewer reports through ViewChanged — there is no ScrollChanged on this framework.
            PART_ScrollViewer.ViewChanged += (_, _) => InfoOverlay.Refresh();

            WorkflowBehaviors.ViewPool.SetTemplateSelector(PART_Canvas, Resources["NodeSelector"] as DataTemplateSelector);

            AddShellAccelerators();
            ApplyShellVisuals();
            InitializeNetworkDemo();
        }

        // ── 工作台外壳：活动栏 / 页签 / 面板切换 ─────────────────────────────────

        private void ApplyShellVisuals()
        {
            SelectMainTab("canvas");
            ShowSidebarPage("explorer");
            ShowInspectorPage("properties");
            ShowElementTab("nodes");
        }

        private void OnElementTabClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string view }) ShowElementTab(view);
        }

        private void ShowElementTab(string view)
        {
            ElementNodeList.Visibility = view == "nodes" ? Visibility.Visible : Visibility.Collapsed;
            ElementSlotList.Visibility = view == "slots" ? Visibility.Visible : Visibility.Collapsed;
            ElementLinkList.Visibility = view == "links" ? Visibility.Visible : Visibility.Collapsed;

            PaintTab(NodeTabButton, view == "nodes");
            PaintTab(SlotTabButton, view == "slots");
            PaintTab(LinkTabButton, view == "links");
        }

        private void AddShellAccelerators()
        {
            AddAccelerator(Windows.System.VirtualKey.S, Windows.System.VirtualKeyModifiers.Control,
                () => SaveWorkflow(this, new RoutedEventArgs()));
            AddAccelerator(Windows.System.VirtualKey.O, Windows.System.VirtualKeyModifiers.Control,
                () => SelectWorkflow(this, new RoutedEventArgs()));
            AddAccelerator(Windows.System.VirtualKey.Z, Windows.System.VirtualKeyModifiers.Control,
                () => ExecuteHistory(undo: true));
            AddAccelerator(Windows.System.VirtualKey.Y, Windows.System.VirtualKeyModifiers.Control,
                () => ExecuteHistory(undo: false));
            AddAccelerator(Windows.System.VirtualKey.Z,
                Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift,
                () => ExecuteHistory(undo: false));
            AddAccelerator(Windows.System.VirtualKey.P,
                Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift,
                () => OnOpenCommandCenter(this, new RoutedEventArgs()));
        }

        private void AddAccelerator(
            Windows.System.VirtualKey key,
            Windows.System.VirtualKeyModifiers modifiers,
            Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) =>
            {
                action();
                args.Handled = true;
            };
            KeyboardAccelerators.Add(accelerator);
        }

        private void ExecuteHistory(bool undo)
        {
            var command = undo ? ViewModel.UndoCommand : ViewModel.RedoCommand;
            if (command.CanExecute(null)) command.Execute(null);
        }

        private void OnActivityClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string view }) return;

            if (view == "output")
            {
                SelectMainTab("output");
                return;
            }

            ShowSidebarPage(view);
        }

        private void OnInspectorActivityClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string view }) return;

            SetInspectorVisible(true);
            ShowInspectorPage(view);
        }

        private void OnMainTabClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string view }) SelectMainTab(view);
        }

        private void OnRightTabClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string view }) ShowInspectorPage(view);
        }

        private void SelectMainTab(string view)
        {
            _outputTabActive = view == "output";
            WorkflowContainer.Visibility = _outputTabActive ? Visibility.Collapsed : Visibility.Visible;
            OutputPanel.Visibility = _outputTabActive ? Visibility.Visible : Visibility.Collapsed;

            PaintTab(CanvasTab, _outputTabActive == false);
            PaintTab(OutputTab, _outputTabActive);
            PaintTopActivity();

            if (_outputTabActive) ScrollToEnd(ExecutionLogScroller);
        }

        private void ShowSidebarPage(string view)
        {
            _sidebarPage = view;
            ExplorerPanel.Visibility = view == "explorer" ? Visibility.Visible : Visibility.Collapsed;
            RunPanel.Visibility = view == "run" ? Visibility.Visible : Visibility.Collapsed;
            McpPanel.Visibility = view == "mcp" ? Visibility.Visible : Visibility.Collapsed;

            SidebarHeader.Text = view switch
            {
                "run" => "运行",
                "mcp" => "MCP 服务器",
                _ => "资源管理器",
            };

            SetSidebarVisible(true);
            PaintTopActivity();
        }

        private void ShowInspectorPage(string view)
        {
            _inspectorPage = view;
            PropertiesPanel.Visibility = view == "properties" ? Visibility.Visible : Visibility.Collapsed;
            AgentPanel.Visibility = view == "agent" ? Visibility.Visible : Visibility.Collapsed;

            PaintTab(PropertiesTab, view == "properties");
            PaintTab(AgentTab, view == "agent");
            PaintBottomActivity();
        }

        private void PaintTab(Button button, bool selected)
        {
            button.BorderBrush = selected ? AccentBrush() : TransparentBrush;
            button.Foreground = selected ? AppBrush("TextPrimaryBrush") : AppBrush("TextTertiaryBrush");
        }

        private void PaintTopActivity()
        {
            foreach (var button in TopActivityBar.Children.OfType<Button>())
            {
                var tag = button.Tag as string;
                var active = tag == "output" ? _outputTabActive : tag == _sidebarPage;
                PaintActivity(button, active);
            }
        }

        private void PaintBottomActivity()
        {
            foreach (var button in BottomActivityBar.Children.OfType<Button>())
                PaintActivity(button, button.Tag as string == _inspectorPage);
        }

        private static void PaintActivity(Button button, bool active)
        {
            button.Foreground = active ? AppBrush("TextPrimaryBrush") : ActivityIdle;
            button.BorderBrush = active ? ActivityAccent : TransparentBrush;
        }

        private static SolidColorBrush AccentBrush()
            => AppBrush("AccentBrush");

        private static SolidColorBrush AppBrush(string key)
        {
            var resources = Application.Current.Resources;
            return resources.ContainsKey(key) && resources[key] is SolidColorBrush brush
                ? brush
                : TransparentBrush;
        }

        private void OnToggleSidebar(object sender, RoutedEventArgs e)
            => SetSidebarVisible(SidebarHost.Visibility == Visibility.Collapsed);

        private void OnToggleInspector(object sender, RoutedEventArgs e)
            => SetInspectorVisible(InspectorHost.Visibility == Visibility.Collapsed);

        private void SetSidebarVisible(bool visible)
        {
            SidebarHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            WorkbenchGrid.ColumnDefinitions[1].Width = new GridLength(visible ? 272 : 0);
            WorkbenchGrid.ColumnDefinitions[2].Width = new GridLength(visible ? 4 : 0);
        }

        private void SetInspectorVisible(bool visible)
        {
            InspectorHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            WorkbenchGrid.ColumnDefinitions[4].Width = new GridLength(visible ? 4 : 0);
            WorkbenchGrid.ColumnDefinitions[5].Width = new GridLength(visible ? 348 : 0);
        }

        private void OnShowPanelMenu(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuFlyoutItem { Tag: string view }) return;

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
                    ShowSidebarPage(view);
                    break;
            }
        }

        private void OnOpenCommandCenter(object sender, RoutedEventArgs e)
            => CommandCenterButton.Flyout?.ShowAt(CommandCenterButton);

        private void OnUndo(object sender, RoutedEventArgs e) => ExecuteHistory(undo: true);

        private void OnRedo(object sender, RoutedEventArgs e) => ExecuteHistory(undo: false);

        private async void OnShowAbout(object sender, RoutedEventArgs e)
        {
            await ShowMessageAsync(
                "VeloxDev — Workflow Studio",
                "演示宿主：工作流画布、运行任务、Agent 与 MCP 面板都在这一套外壳里。");
        }

        private void OnCloseWindow(object sender, RoutedEventArgs e)
        {
            var hwnd = GetActiveWindowHandle();
            if (hwnd != IntPtr.Zero) PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        }

        // ── 元素列表 / 检查器 ─────────────────────────────────────────────────

        private void OnElementsChanged(object? sender, EventArgs e)
        {
            ElementStatus.Text = _elements.Summary;

            if (ViewModel.SelectedElement is null && !_syncingElementSelection)
                ClearElementSelection();
        }

        private void OnElementSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingElementSelection) return;
            if (sender is not ListView list) return;
            if (list.SelectedItem is not WorkflowElementEntry entry) return;

            _syncingElementSelection = true;
            try
            {
                foreach (var other in new[] { ElementNodeList, ElementSlotList, ElementLinkList })
                {
                    if (!ReferenceEquals(other, list)) other.SelectedItem = null;
                }

                ViewModel.SelectedElement = entry;
            }
            finally
            {
                _syncingElementSelection = false;
            }
        }

        private void ClearElementSelection()
        {
            _syncingElementSelection = true;
            try
            {
                ElementNodeList.SelectedItem = null;
                ElementSlotList.SelectedItem = null;
                ElementLinkList.SelectedItem = null;
            }
            finally
            {
                _syncingElementSelection = false;
            }
        }

        private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TreeViewModel.SelectedElement) &&
                ViewModel.SelectedElement is null &&
                !_syncingElementSelection)
            {
                ClearElementSelection();
            }
        }

        // ── Run manager ──────────────────────────────────────────────────────

        private static WorkflowRunTaskViewModel? RunTaskOf(object? sender)
            => (sender as FrameworkElement)?.DataContext as WorkflowRunTaskViewModel;

        private void OnPauseRunTask(object sender, RoutedEventArgs e) => RunTaskOf(sender)?.Pause();

        private void OnResumeRunTask(object sender, RoutedEventArgs e) => RunTaskOf(sender)?.Resume();

        private void OnStopRunTask(object sender, RoutedEventArgs e) => RunTaskOf(sender)?.Stop();

        private void OnStartRunTask(object sender, RoutedEventArgs e) => RunTaskOf(sender)?.Start();

        private void OnRemoveRunTask(object sender, RoutedEventArgs e)
        {
            if (RunTaskOf(sender) is { } task) ViewModel.Runs.Remove(task);
        }

        private void OnClearFinishedRuns(object sender, RoutedEventArgs e)
            => ViewModel.Runs.ClearFinished();

        private void OnRunTaskSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingRunSelection) return;
            if (RunTaskList.SelectedItem is not WorkflowRunTaskViewModel task) return;

            _syncingRunSelection = true;
            try
            {
                ViewModel.Runs.Selected = task;
            }
            finally
            {
                _syncingRunSelection = false;
            }
        }

        private void OnRunsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(WorkflowRunCatalog.Selected)) return;

            // The row is inserted into the bound collection and selected in the same call; let the
            // ItemsSource see the insert before the ListView is asked to select it.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SyncRunSelection);
        }

        private void SyncRunSelection()
        {
            if (_syncingRunSelection) return;

            _syncingRunSelection = true;
            try
            {
                var selected = ViewModel.Runs.Selected;
                if (!ReferenceEquals(RunTaskList.SelectedItem, selected))
                    RunTaskList.SelectedItem = selected;

                if (selected is not null)
                    RunTaskList.ScrollIntoView(selected);
            }
            finally
            {
                _syncingRunSelection = false;
            }
        }

        // 宿主的按下路由只在画布滚动区内转发（侧栏按钮要保持自己的点击）；工具行的按下由这里
        // 补一条标准输入：标成选中，再把按下以画布外坐标送进同一棵树的输入路由，VM 的 preselected 分支接手。
        private void OnToolPointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender is not FrameworkElement element
                || element.DataContext is not NodeToolItem item
                || !e.GetCurrentPoint(element).Properties.IsLeftButtonPressed)
            {
                return;
            }

            item.IsSelected = true;
            var args = new PointerPressedEventArgs(
                new Anchor(-1e6, -1e6, 0), InputModifiers.None, this, null,
                MouseButton.Left, 1, new WorkflowEventHandle());
            WorkflowInput.For(ViewModel).Route(args);
            e.Handled = true;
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

        // ── Tree lifetime ────────────────────────────────────────────────────

        private void AttachViewModel(TreeViewModel vm)
        {
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.Runs.PropertyChanged += OnRunsPropertyChanged;
            SyncRunSelection();
        }

        private void DetachViewModel(TreeViewModel vm)
        {
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.Runs.PropertyChanged -= OnRunsPropertyChanged;
        }

        private bool _suppressPermission;

        /// <summary>
        /// Rebuilds the permission-group checkboxes from the helper's current grant. Run on every tree swap
        /// because a loaded tree arrives with its own helper and must not show the previous session's grant.
        /// </summary>
        private void InitializePermissionMode()
        {
            if (ViewModel.GetHelper() is not AgentHelper helper) return;

            _suppressPermission = true;
            try
            {
                PermissionGroupPanel.Children.Clear();
                foreach (var group in AgentPermissionGroups.All)
                {
                    var check = new CheckBox
                    {
                        Content = group.ToString(),
                        IsChecked = helper.Config.Permissions.HasFlag(group),
                        Tag = group,
                        FontSize = 10,
                        MinWidth = 0,
                        Margin = new Thickness(0),
                    };
                    check.Checked += OnPermissionGroupChanged;
                    check.Unchecked += OnPermissionGroupChanged;
                    PermissionGroupPanel.Children.Add(check);
                }
            }
            finally
            {
                _suppressPermission = false;
            }
        }

        /// <summary>Recomposes the granted flags from the checked groups and applies them at runtime.</summary>
        private void OnPermissionGroupChanged(object sender, RoutedEventArgs e)
        {
            if (_suppressPermission || ViewModel.GetHelper() is not AgentHelper helper) return;

            var granted = AgentPermissions.None;
            foreach (UIElement child in PermissionGroupPanel.Children)
            {
                if (child is CheckBox { IsChecked: true, Tag: AgentPermissions group })
                    granted |= group;
            }

            helper.Config.Permissions = granted;
        }

        private async void SaveWorkflow(object sender, RoutedEventArgs e)
        {
            var folderPicker = new Windows.Storage.Pickers.FolderPicker();
            var hwnd = GetActiveWindowHandle();
            if (hwnd != IntPtr.Zero)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(folderPicker, hwnd);
            }

            folderPicker.FileTypeFilter.Add("*");
            folderPicker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop;

            var folder = await folderPicker.PickSingleFolderAsync();
            if (folder is null)
            {
                return;
            }

            string filePath = Path.Combine(folder.Path, "Workflow.json");
            ViewModel.SaveCommand.Execute(filePath);
            await ShowMessageAsync("Save Succeeded", $"Workflow saved to: {filePath}");
        }

        private async void SelectWorkflow(object sender, RoutedEventArgs e)
        {
            var filePicker = new Windows.Storage.Pickers.FileOpenPicker();
            var hwnd = GetActiveWindowHandle();
            if (hwnd != IntPtr.Zero)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(filePicker, hwnd);
            }

            filePicker.FileTypeFilter.Add(".json");
            filePicker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Desktop;
            filePicker.ViewMode = Windows.Storage.Pickers.PickerViewMode.List;

            var file = await filePicker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            try
            {
                using var stream = await file.OpenStreamForReadAsync();
                using var reader = new StreamReader(stream);
                var json = await reader.ReadToEndAsync();
                var success = json.TryDeserialize<TreeViewModel>(out var result);

                if (!success || result is null)
                {
                    await ShowMessageAsync("Load Failed", "The file format is invalid or the parse failed.", "OK");
                    return;
                }

                // The saved OriginSize stays as it is (no AdaptTo shrink), and the surface restores the
                // saved viewport position by itself when the tree is attached below.
                result.Layout.UpdateCommand.Execute(null);

                UnsubscribeAutoScroll(ViewModel);
                DetachViewModel(ViewModel);
                ViewModel = result;
                DataContext = ViewModel;
                _elements.SetTree(ViewModel);
                BindToolbox(ViewModel);
                AttachViewModel(ViewModel);
                SubscribeAutoScroll(ViewModel);
                VetoFrameworkGestures(ViewModel);
                WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
                InitializePermissionMode();

                await ShowMessageAsync("Load Succeeded", $"Workflow loaded from {file.Name}.", "OK");
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Error", $"Failed to load file: {ex.Message}", "OK");
            }
        }

        private void LoadNetworkDemo(object sender, RoutedEventArgs e)
        {
            InitializeNetworkDemo();
        }

        private void InitializeNetworkDemo()
        {
            UnsubscribeAutoScroll(ViewModel);
            DetachViewModel(ViewModel);

            var demo = WorkflowDemoSession.Create();
            ViewModel = demo.Tree;
            HookLinkKeys(ViewModel);
            DataContext = ViewModel;
            _elements.SetTree(ViewModel);
            BindToolbox(ViewModel);
            AttachViewModel(ViewModel);
            SubscribeAutoScroll(ViewModel);
            VetoFrameworkGestures(ViewModel);
            if (ViewModel.GetHelper() is AgentHelper helper)
            {
                helper.Mcp.SetSynchronizationContext(SynchronizationContext.Current);
                _ = helper.LoadMcpServersAsync();
            }
            ViewModel.Layout.UpdateCommand.Execute(null);
            WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            InitializePermissionMode();
        }

        private async void OnReloadMcp(object sender, RoutedEventArgs e)
        {
            if (ViewModel.GetHelper() is AgentHelper helper)
                await helper.LoadMcpServersAsync();
        }

        private IntPtr GetActiveWindowHandle()
        {
            try
            {
                var hwnd = GetActiveWindow();
                if (hwnd != IntPtr.Zero)
                {
                    return hwnd;
                }

                hwnd = GetForegroundWindow();
                if (hwnd != IntPtr.Zero)
                {
                    return hwnd;
                }

                return FindDemoWindow();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to resolve window handle: {ex.Message}");
                return IntPtr.Zero;
            }
        }

        private static IntPtr FindDemoWindow()
        {
            IntPtr foundHandle = IntPtr.Zero;

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd))
                {
                    return true;
                }

                var title = new StringBuilder(256);
                GetWindowText(hWnd, title, title.Capacity);
                if (title.ToString().Contains("Demo", StringComparison.OrdinalIgnoreCase))
                {
                    foundHandle = hWnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            return foundHandle;
        }

        private void OnSendToAgent(object sender, RoutedEventArgs e)
        {
            var text = AgentInput?.Text?.Trim();
            if (string.IsNullOrEmpty(text)) return;
            ViewModel.AskCommand.Execute(text);
            AgentInput!.Text = string.Empty;
        }

        private void OnAgentInputKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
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
        /// interaction of one's own. One subscription covers the blank canvas and the cards alike, because the
        /// refusal is read wherever the framework's hand would have started: pan, node drag and slot connection.
        /// The wheel is not on that list — a plain wheel reaches this same subscription as a report and no adapter
        /// reads its verdict, while Ctrl+wheel zoom is the only wheel gesture the framework itself runs.
        /// Re-subscribed on every tree swap, the same way auto-scroll is: the tree on screen is not the one the
        /// constructor started with.
        /// </remarks>
        private static void VetoFrameworkGestures(TreeViewModel tree)
        {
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

        private void SubscribeAutoScroll(TreeViewModel vm)
        {
            vm.AgentLog.CollectionChanged += OnAgentLogChanged;
            vm.ExecutionLog.CollectionChanged += OnExecutionLogChanged;
            if (vm.GetHelper() is AgentHelper helper)
            {
                helper.SelectionHandler = ShowSelectionDialogAsync;
                helper.ConfirmationHandler = ShowConfirmationDialogAsync;
                helper.ToolCalled += OnAgentToolCalled;
                helper.VisualRefreshRequested += OnVisualRefreshRequested;
            }
        }

        private void UnsubscribeAutoScroll(TreeViewModel vm)
        {
            vm.AgentLog.CollectionChanged -= OnAgentLogChanged;
            vm.ExecutionLog.CollectionChanged -= OnExecutionLogChanged;
            if (vm.GetHelper() is AgentHelper helper)
            {
                helper.SelectionHandler = null;
                helper.ConfirmationHandler = null;
                helper.ToolCalled -= OnAgentToolCalled;
                helper.VisualRefreshRequested -= OnVisualRefreshRequested;
            }
        }

        private async Task ShowSelectionDialogAsync(AgentSelectionEventArgs args)
        {
            var tcs = new TaskCompletionSource<SelectionDialogResult>();

            DispatcherQueue.TryEnqueue(async () =>
            {
                var prompt = args.Prompt;
                var options = args.Options;
                var isMulti = args.AllowMultiSelect;

                var optionStack = new StackPanel { Spacing = 6 };
                optionStack.Children.Add(new TextBlock
                {
                    Text = prompt,
                    TextWrapping = TextWrapping.WrapWholeWords,
                    Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 8),
                });

                // Track controls
                List<CheckBox>? checkBoxes = isMulti ? [] : null;
                var freeTextBox = new TextBox
                {
                    PlaceholderText = args.FreeTextPrompt,
                    Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 8),
                };

                // The single-select dialog is referenced by the option buttons so a pick can dismiss it.
                ContentDialog? dialog = null;

                foreach (var opt in options)
                {
                    if (isMulti)
                    {
                        var cb = new CheckBox
                        {
                            Content = opt,
                            Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 4),
                        };
                        checkBoxes!.Add(cb);
                        optionStack.Children.Add(cb);
                    }
                    else
                    {
                        var captured = opt;
                        var btn = new Button
                        {
                            Content = opt,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Margin = new Microsoft.UI.Xaml.Thickness(0, 0, 0, 4),
                        };
                        btn.Click += (_, _) =>
                        {
                            tcs.TrySetResult(new SelectionDialogResult
                            {
                                SelectedOption = captured,
                                FreeTextResponse = freeTextBox.Text?.Trim(),
                            });
                            dialog?.Hide();
                        };
                        optionStack.Children.Add(btn);
                    }
                }

                // ── Free text input (always shown) ──
                optionStack.Children.Add(new TextBlock
                {
                    Text = args.FreeTextPrompt,
                    Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                        Microsoft.UI.Colors.Gray),
                    FontSize = 11,
                    Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 4),
                });
                optionStack.Children.Add(freeTextBox);

                var scroller = new ScrollViewer
                {
                    MaxHeight = 400,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = optionStack,
                };

                if (isMulti)
                {
                    // Multi-select mode: ContentDialog with confirm/cancel
                    dialog = new ContentDialog
                    {
                        Title = "Agent · 请多选",
                        PrimaryButtonText = "确认选择",
                        CloseButtonText = "取消",
                        DefaultButton = ContentDialogButton.Primary,
                        Content = scroller,
                        XamlRoot = this.XamlRoot,
                    };
                    var result = await dialog.ShowAsync();
                    if (result == ContentDialogResult.Primary)
                    {
                        tcs.TrySetResult(new SelectionDialogResult
                        {
                            SelectedOptions = checkBoxes!
                                .Where(cb => cb.IsChecked == true)
                                .Select(cb => (string)cb.Content)
                                .ToList(),
                            FreeTextResponse = freeTextBox?.Text?.Trim(),
                        });
                    }
                    else
                    {
                        // Cancelled: no box was selected, but a typed custom response still counts.
                        tcs.TrySetResult(new SelectionDialogResult
                        {
                            FreeTextResponse = freeTextBox?.Text?.Trim(),
                        });
                    }
                }
                else
                {
                    // Single-select mode: option buttons (built above) set the result and dismiss
                    // the dialog. Otherwise the free text is the answer — the submit button carries
                    // it, and so does dismissing, so a typed response is never lost.
                    var inputDialog = new ContentDialog
                    {
                        Title = "Agent · 请选择",
                        PrimaryButtonText = "使用输入",
                        CloseButtonText = "取消",
                        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(freeTextBox.Text),
                        XamlRoot = this.XamlRoot,
                        DefaultButton = ContentDialogButton.None,
                        Content = scroller,
                    };
                    dialog = inputDialog;
                    freeTextBox.TextChanged += (_, _) =>
                        inputDialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(freeTextBox.Text);

                    await inputDialog.ShowAsync();

                    // If not set yet (dismissed via ESC/backdrop/close btn, or answered with 使用输入)
                    tcs.TrySetResult(new SelectionDialogResult
                    {
                        FreeTextResponse = freeTextBox?.Text?.Trim(),
                    });
                }
            });

            var result = await tcs.Task;
            args.SelectedOption = result.SelectedOption;
            args.SelectedOptions = result.SelectedOptions;
            args.FreeTextResponse = string.IsNullOrWhiteSpace(result.FreeTextResponse) ? null : result.FreeTextResponse;
        }

        /// <summary>
        /// Internal helper to carry selection dialog results.
        /// </summary>
        private sealed class SelectionDialogResult
        {
            public string? SelectedOption { get; init; }
            public IReadOnlyList<string>? SelectedOptions { get; init; }
            public string? FreeTextResponse { get; init; }
        }

        private async Task ShowConfirmationDialogAsync(AgentConfirmationEventArgs args)
        {
            var tcs = new TaskCompletionSource<AgentConfirmationResult>();

            DispatcherQueue.TryEnqueue(async () =>
            {
                var result = AgentConfirmationResult.Deny;
                var operationKey = args.OperationKey;
                var description = args.Description;

                var bodyPanel = new StackPanel { Spacing = 8 };
                bodyPanel.Children.Add(new TextBlock
                {
                    Text = operationKey,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    FontSize = 11,
                    Opacity = 0.7,
                });
                bodyPanel.Children.Add(new TextBlock
                {
                    Text = description,
                    TextWrapping = TextWrapping.WrapWholeWords,
                });

                var dialog = new ContentDialog
                {
                    Title = "Agent · 操作确认",
                    Content = bodyPanel,
                    PrimaryButtonText = "允许",
                    CloseButtonText = "拒绝",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = this.XamlRoot,
                };

                var outcome = await dialog.ShowAsync();
                result = outcome switch
                {
                    ContentDialogResult.Primary   => AgentConfirmationResult.AllowOnce,
                    _                             => AgentConfirmationResult.Deny,
                };

                tcs.TrySetResult(result);
            });

            args.Result = await tcs.Task;
        }

        private void OnAgentToolCalled() => RequestSurfaceRefresh();

        private void OnVisualRefreshRequested() => RequestSurfaceRefresh();

        private void RequestSurfaceRefresh()
        {
            DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                () => WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this));
        }

        private void OnAgentLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (AgentLogScroller is { Items.Count: > 0 } lv)
                    lv.ScrollIntoView(lv.Items[lv.Items.Count - 1]);
            });
        }

        private void OnExecutionLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            ScrollToEnd(ExecutionLogScroller);
        }

        private static void ScrollToEnd(ListView? list)
        {
            if (list is not { Items.Count: > 0 }) return;
            list.ScrollIntoView(list.Items[list.Items.Count - 1]);
        }

        private async Task ShowMessageAsync(string title, string message, string primaryButtonText = "确定")
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = message,
                            TextWrapping = TextWrapping.WrapWholeWords
                        }
                    }
                },
                PrimaryButtonText = primaryButtonText,
                XamlRoot = this.XamlRoot
            };

            await dialog.ShowAsync();
        }

        // Demo-only: the node itself is the entry point. Right-clicking it opens this menu; the row/list
        // stays a passive index. The Core pipeline remains a pure snapshot/solve and the first invocation
        // of a layout is one undo step inside the applier.
        private void BuildNodeLayoutMenu()
        {
            var layout = new MenuFlyoutSubItem { Text = "自动布局" };
            foreach (var (label, traversal) in WorkflowLayoutDemo.Traversals)
            {
                layout.Items.Add(CreateLayoutItem(label, traversal));
            }
            _nodeLayoutMenu.Items.Add(layout);

            var tolerance = new MenuFlyoutSubItem { Text = "布局容差" };
            foreach (var (label, value) in WorkflowLayoutDemo.Tolerances)
            {
                tolerance.Items.Add(CreateToleranceItem(label, value));
            }
            _nodeLayoutMenu.Items.Add(new MenuFlyoutSeparator());
            _nodeLayoutMenu.Items.Add(tolerance);
        }

        private MenuFlyoutItem CreateLayoutItem(string text, WorkflowLayoutTraversal traversal)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => ArrangeFrom(_nodeLayoutTarget, traversal);
            return item;
        }

        private MenuFlyoutItem CreateToleranceItem(string text, double tolerance)
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) =>
            {
                _nodeLayoutTolerance = tolerance;
                ElementStatus.Text = $"布局容差 = {tolerance}";
            };
            return item;
        }

        private void OnNodeRightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (IsInsideTextInput(source)) return;

            var element = FindNodeElement(source);
            if (element?.DataContext is INodeComponent node)
            {
                if (ViewModel.NodeSelection.IsSelected(node))
                {
                    ShowGroupContextMenu(e.GetPosition(this));
                    e.Handled = true;
                    return;
                }

                _nodeLayoutTarget = node;
                _nodeLayoutMenu.ShowAt(element);
                e.Handled = true;
                return;
            }

            // Blank canvas inside the persistent selection frame opens the group menu too.
            var point = e.GetPosition(PART_ScrollViewer);
            var canvasTranslateX = 0d;
            var canvasTranslateY = 0d;
            if (PART_Canvas.RenderTransform is TranslateTransform transform)
            {
                canvasTranslateX = transform.X;
                canvasTranslateY = transform.Y;
            }

            var layout = ViewModel.Layout;
            var localX = PART_ScrollViewer.HorizontalOffset + point.X - canvasTranslateX - layout.ActualOffset.Horizontal;
            var localY = PART_ScrollViewer.VerticalOffset + point.Y - canvasTranslateY - layout.ActualOffset.Vertical;
            if (!ViewModel.NodeSelection.ContainsFramePoint(localX, localY)) return;

            ShowGroupContextMenu(e.GetPosition(this));
            e.Handled = true;
        }

        private void ShowGroupContextMenu(Windows.Foundation.Point position)
        {
            var menu = new MenuFlyout();

            var delete = new MenuFlyoutItem { Text = "删除组内所有成员" };
            delete.Click += (_, _) =>
            {
                var count = ViewModel.NodeSelection.DeleteSelected();
                ElementStatus.Text = $"已删除 {count} 个选中节点";
                WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            };
            menu.Items.Add(delete);

            var fork = new MenuFlyoutItem { Text = "Fork 组内成员（含一样的连接关系）" };
            fork.Click += (_, _) =>
            {
                var (nodes, links) = ViewModel.NodeSelection.ForkSelected();
                ElementStatus.Text = $"已 Fork {nodes} 个节点 · {links} 条连接";
                WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            };
            menu.Items.Add(fork);

            menu.ShowAt(this, new FlyoutShowOptions { Position = position });
        }

        private static bool IsInsideTextInput(DependencyObject? source)
        {
            for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is TextBox or RichEditBox or PasswordBox) return true;
            }

            return false;
        }

        private FrameworkElement? FindNodeElement(DependencyObject? source)
        {
            for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is FrameworkElement element && element.DataContext is INodeComponent)
                {
                    return element;
                }

                if (ReferenceEquals(current, this)) break;
            }

            return null;
        }

        private void ArrangeFrom(INodeComponent? start, WorkflowLayoutTraversal traversal)
        {
            if (start is null) return;

            // The node is the entry point: it finds its tree, which finds the solver registered on that
            // tree's helper. The demo therefore exercises the same path a host would use.
            try
            {
                var result = WorkflowLayoutDemo.Arrange(start, traversal, _nodeLayoutTolerance);
                ElementStatus.Text = WorkflowLayoutDemo.Describe(result, $"从 {start.GetType().Name}");
                WorkflowBehaviors.WorkflowSurfaceBehavior.Refresh(this);
            }
            catch (Exception ex)
            {
                ElementStatus.Text = $"布局失败：{ex.Message}";
            }
        }

        private void OnLocateElement(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WorkflowElementEntry entry) return;

            ElementStatus.Text = _elements.Locate(entry)
                ? $"已定位 {entry.Label}"
                : "没有可用的表面，或该元素还没有有限坐标";
        }

        private void OnDeleteElement(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not WorkflowElementEntry entry) return;

            DeleteElement(entry);
        }

        private void OnLocateSelectedElement(object sender, RoutedEventArgs e)
        {
            if (ViewModel.SelectedElement is not { } entry) return;

            ElementStatus.Text = _elements.Locate(entry)
                ? $"已定位 {entry.Label}"
                : "没有可用的表面，或该元素还没有有限坐标";
        }

        private void OnDeleteSelectedElement(object sender, RoutedEventArgs e)
        {
            if (ViewModel.SelectedElement is { } entry) DeleteElement(entry);
        }

        private void DeleteElement(WorkflowElementEntry entry)
        {
            _elements.Delete(entry);
            if (ReferenceEquals(ViewModel.SelectedElement, entry))
                ViewModel.SelectedElement = null;
            ElementStatus.Text = $"已删除 {entry.Label}";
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
    }
}
