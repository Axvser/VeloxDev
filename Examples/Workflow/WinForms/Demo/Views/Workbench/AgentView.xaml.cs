using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Forms;
using Demo.ViewModels.Workflow.Helper;
using Demo.Workflow;
using Easel.Visuals;
using VeloxDev.AI.Safety;
using VeloxDev.AI.SubAgents;
using CheckBox = Easel.Visuals.Controls.CheckBox;
using StackPanel = Easel.Visuals.Controls.StackPanel;
using TextBlock = Easel.Visuals.Controls.TextBlock;

namespace Demo.Views.Workbench;

/// <summary>
/// The inspector's AI page: permission mode, the transcript and the prompt box, above the sub-agent roster.
/// The host owns the session; this view pushes the helper's mode and the tree's ask command.
/// </summary>
public sealed partial class AgentView : WorkbenchViewBase
{
    private WorkflowDemoSession? _demo;
    private SubAgentScope? _scope;
    private ObservableCollection<string>? _log;

    // Same constraint as the output pane: this ListBox rebuilds every row on a collection change.
    private const int ChatWindow = 400;
    private bool _logQueued;

    /// <summary>Creates the page from XAML.</summary>
    public AgentView()
    {
        InitializeComponent();
    }

    /// <summary>Binds the page to a session, or unbinds it.</summary>
    public void SetSession(WorkflowDemoSession? demo)
    {
        _demo = demo;
        PermissionGroupPanel.Children.Clear();
        if (demo?.Tree.GetHelper() is AgentHelper helper)
        {
            foreach (var group in AgentPermissionGroups.All)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    VerticalAlignment = Easel.Controls.VerticalAlignment.Center,
                };
                var check = new CheckBox
                {
                    IsChecked = helper.Config.Permissions.HasFlag(group),
                    VerticalAlignment = Easel.Controls.VerticalAlignment.Center,
                    Command = new AgentPermissionGroupCommand(
                        group,
                        () => helper.Config.Permissions,
                        granted => helper.Config.Permissions = granted),
                };
                var label = new TextBlock
                {
                    Text = group.ToString(),
                    FontSize = 10,
                    Foreground = WorkbenchPalette.TextPrimary,
                    VerticalAlignment = Easel.Controls.VerticalAlignment.Center,
                };
                row.Add(check);
                row.Add(label);
                PermissionGroupPanel.Add(row);
            }
        }

        if (_log is not null)
        {
            _log.CollectionChanged -= OnLogChanged;
        }

        _log = demo?.Tree.AgentLog;
        if (_log is not null)
        {
            _log.CollectionChanged += OnLogChanged;
        }

        RebuildLog();
        SyncSubAgents();
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => WorkbenchDispatcher.Post(QueueLogRebuild);

    private void QueueLogRebuild()
    {
        if (_logQueued) return;

        _logQueued = true;
        _ = FlushLogAsync();
    }

    private async Task FlushLogAsync()
    {
        await Task.Delay(200);
        _logQueued = false;
        RebuildLog();
    }

    private void RebuildLog()
    {
        if (_log is null)
        {
            AgentLog.ItemsSource = Array.Empty<string>();
            return;
        }

        AgentLog.ItemsSource = _log.Count <= ChatWindow
            ? _log.ToList()
            : _log.Skip(_log.Count - ChatWindow).ToList();
    }

    /// <summary>Rebinds the sub-agent card when the Agent scope appears or is replaced.</summary>
    public void SyncSubAgents()
    {
        var scope = (_demo?.Tree.GetHelper() as AgentHelper)?.SubAgents;
        if (ReferenceEquals(scope, _scope))
        {
            return;
        }

        _scope = scope;
        SubAgents.SetScope(scope);
    }

    private void OnSend(object? sender, EventArgs e)
    {
        var text = AgentInput.Text?.Trim();
        if (string.IsNullOrEmpty(text) || _demo is null)
        {
            return;
        }

        _demo.Tree.AskCommand.Execute(text);
        AgentInput.Text = string.Empty;
    }

    private void OnInputKeyDown(object? sender, VisualKeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        OnSend(sender, EventArgs.Empty);
        e.Handled = true;
    }
}
