using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.MVVM;

namespace VeloxDev.AI.Dashboard;

/// <summary>
/// The host-facing panel over one <see cref="WorkflowAgentScope"/>: what the Agent can currently do, how
/// busy each piece is, and a switch per member.
/// <list type="bullet">
///   <item><see cref="SystemTools"/> — the workflow built-ins plus developer-registered tools.</item>
///   <item><see cref="SkillTools"/> — the four skill-management tools.</item>
///   <item><see cref="McpServers"/> — one row per configured server, each expandable to its tools.</item>
///   <item><see cref="Skills"/> — the discovered skills.</item>
///   <item><see cref="SubAgents"/> — the children this session dispatched, when the subsystem is attached.</item>
/// </list>
/// <para>
/// <b>Threading.</b> The dashboard captures the <see cref="SynchronizationContext"/> it is constructed on
/// and marshals every scope-driven update onto it, so it can be built on the UI thread and still follow a
/// scope that the Agent drives from somewhere else. With no context captured it is fully synchronous,
/// which is what makes it testable without a dispatcher.
/// </para>
/// <para>
/// <b>Rebuild coalescing.</b> <see cref="WorkflowAgentScope.Changed"/> is raised by every configuring
/// <c>Set*</c> call — <c>SetAutoDiscovery</c> alone raises it once per discovered type. Rebuilds are
/// therefore coalesced into a single posted pass rather than run per event.
/// </para>
/// </summary>
public sealed partial class AgentDashboardViewModel : IDisposable
{
    private readonly WorkflowAgentScope _scope;
    private readonly SynchronizationContext? _ui;

    private bool _rebuildQueued;
    private bool _disposed;

    private ObservableCollection<SkillStatusViewModel>? _skillRows;
    private ObservableCollection<McpServerStatusViewModel>? _mcpRows;
    private SubAgentScope? _boundSubAgents;

    [VeloxProperty] private ObservableCollection<ToolMemberViewModel> systemTools = [];
    [VeloxProperty] private ObservableCollection<ToolMemberViewModel> skillTools = [];
    [VeloxProperty] private ObservableCollection<McpServerMemberViewModel> mcpServers = [];
    [VeloxProperty] private ObservableCollection<SkillMemberViewModel> skills = [];
    [VeloxProperty] private ObservableCollection<SubAgentStatusViewModel> subAgents = [];
    [VeloxProperty] private string summaryText = string.Empty;

    private AgentDashboardViewModel(WorkflowAgentScope scope)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _ui = SynchronizationContext.Current;

        _scope.Changed += OnScopeChanged;
        _scope.ToolCalled += OnToolCalled;

        Rebuild();
    }

    /// <summary>
    /// Builds the panel over <paramref name="scope"/>. The scope is normally read directly, so it does not
    /// have to be configured beforehand — a <c>Set*</c> call afterwards arrives through
    /// <see cref="WorkflowAgentScope.Changed"/> and the panel follows.
    /// </summary>
    public static AgentDashboardViewModel Create(WorkflowAgentScope scope) => new(scope);

    /// <summary>Tools switched on, over tools offered.</summary>
    public string SystemToolSummary => $"{SystemTools.Count(t => t.IsEnabled)}/{SystemTools.Count}";

    /// <summary>Skills switched on, over skills discovered.</summary>
    public string SkillSummary => $"{Skills.Count(s => s.IsEnabled)}/{Skills.Count}";

    /// <summary>Servers connected, over servers configured.</summary>
    public string McpSummary => $"{McpServers.Count(s => s.IsConnected)}/{McpServers.Count}";

    /// <summary>Sub-agents still running, over sub-agents dispatched.</summary>
    public string SubAgentSummary => $"{SubAgents.Count(s => s.IsRunning)}/{SubAgents.Count}";

    /// <summary>
    /// Alive / failed split, the aggregate the MCP rows roll up to. Counted from the servers' own states,
    /// which are exclusive — counting "has an error message" would let one server appear in both buckets.
    /// </summary>
    public string McpStatusText =>
        $"存活 {McpServers.Count(s => s.IsConnected)} · 错误 {McpServers.Count(s => s.IsFailedState)}";

    /// <summary>Whether a server is mid-connect, so a reload would be fighting one already in flight.</summary>
    public bool CanReloadMcp => _scope.Mcp is not null && McpServers.All(s => !s.IsWorking);

    /// <summary>
    /// Reconnects every server the host registered. This is the aggregate counterpart of a server row's own
    /// reload, and replaces the standalone MCP panel's reload button.
    /// </summary>
    public async System.Threading.Tasks.Task ReloadAllServersAsync()
    {
        if (_scope.Mcp is null) return;
        // 用 LoadAsync 而不是 AddAsync：这个聚合动作就是为了重建整个集合，而 LoadAsync 自己会重新跟踪每个服务器的状态行。
        await _scope.Mcp.LoadAsync(_scope.Mcp.RegisteredServers).ConfigureAwait(false);
    }

    /// <summary>Clients that connected, were switched off, and fell back to a stopwatch.</summary>
    public string CallSummary => $"{AllMembers().Sum(m => m.CallCount)} 次调用";

    // ── Wiring ──────────────────────────────────────────────────────────────

    private void OnScopeChanged(object? sender, EventArgs e) => QueueRebuild();

    private void OnToolCalled(object? sender, AgentToolCallEventArgs e)
    {
        // This runs inside TrackedAIFunction's try block, whose catch turns any exception into the tool's
        // error result — so a throw here would be reported to the model as the tool failing. Never throw.
        try { Post(() => RecordCall(e.ToolName)); }
        catch { /* a panel must not be able to break a tool call */ }
    }

    private void RecordCall(string toolName)
    {
        var member = AllMembers().FirstOrDefault(
            m => string.Equals(m.Name, toolName, StringComparison.OrdinalIgnoreCase));
        if (member is null && toolName.StartsWith("mcp__", StringComparison.Ordinal))
        {
            foreach (var server in McpServers)
            {
                member = server.Tools.FirstOrDefault(t => string.Equals(
                    AgentToolNameEncoding.ForMcp(server.Name, t.Name), toolName, StringComparison.OrdinalIgnoreCase));
                if (member is not null) break;
            }
        }
        member?.RecordCall(DateTime.Now);
        OnPropertyChanged(nameof(CallSummary));
    }

    private IEnumerable<AgentMemberViewModel> AllMembers()
    {
        foreach (var t in SystemTools) yield return t;
        foreach (var t in SkillTools) yield return t;
        foreach (var s in McpServers)
        {
            yield return s;
            foreach (var t in s.Tools) yield return t;
        }
        foreach (var s in Skills) yield return s;
    }

    private void Post(Action action)
    {
        var ui = _ui;
        if (ui is null || ReferenceEquals(ui, SynchronizationContext.Current)) { action(); return; }
        ui.Post(_ => action(), null);
    }

    /// <summary>
    /// Queues one rebuild. Safe to call from any thread; at most one pass is pending at a time, so a burst
    /// of <see cref="WorkflowAgentScope.Changed"/> events costs one rebuild rather than one each.
    /// </summary>
    private void QueueRebuild()
    {
        if (_disposed || _rebuildQueued) return;
        _rebuildQueued = true;
        try
        {
            Post(() =>
            {
                _rebuildQueued = false;
                if (_disposed) return;
                Rebuild();
            });
        }
        catch (Exception ex)
        {
            // 投递失败（调度器已关闭）时标记必须复位，否则之后每一次变更都会以为已有一轮排队而被丢掉。
            _rebuildQueued = false;
            Debug.WriteLine($"[AgentDashboard] rebuild dispatch failed: {ex.Message}");
        }
    }

    // ── Rebuild ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Re-reads every member from the scope. Public so a host can force a pass after changing a scope
    /// directly, and so a test can drive it deterministically.
    /// </summary>
    public void Rebuild()
    {
        RebuildSystemTools();
        RebuildSkillTools();
        BindSkills();
        BindMcp();
        RebuildSkills();
        RebuildMcpServers();
        RebuildSubAgents();
        NotifyAggregates();
    }

    /// <summary>
    /// Mirrors the attached subsystem's roster. The rows are the subsystem's own bindable view-models, so the
    /// panel and the sub-agent tree show the same objects rather than two drifting copies.
    /// </summary>
    private void RebuildSubAgents()
    {
        var source = _scope.SubAgents;
        if (!ReferenceEquals(source, _boundSubAgents))
        {
            if (_boundSubAgents is not null)
                _boundSubAgents.Changed -= OnSubAgentsChanged;
            _boundSubAgents = source;
            if (source is not null)
                source.Changed += OnSubAgentsChanged;
        }

        // Published as a new collection rather than cleared in place: a view or test enumerating the one it
        // was handed must not be invalidated by the roster moving.
        var next = new ObservableCollection<SubAgentStatusViewModel>();
        if (source is not null)
            foreach (var row in source.Children) next.Add(row);
        SubAgents = next;
    }

    private void OnSubAgentsChanged(object? sender, EventArgs e) => QueueRebuild();

    private void RebuildSystemTools()
    {
        // CreateAllTools, not CreateTools: the panel has to list the switched-off ones too, or nothing
        // could ever be switched back on. Same for the four skill tools below.
        var live = _scope.CreateToolkit().CreateAllTools();
        SystemTools = SyncTools(SystemTools, live);
    }

    private void RebuildSkillTools()
    {
        var tools = _scope.Skills is null
            ? []
            : _scope.CreateSkillToolkit().CreateTools();

        SkillTools = SyncTools(SkillTools, tools);
    }

    // Builds the next collection instead of clearing and refilling the current one: the collection is bound,
    // and mutating it in place invalidates any enumerator already walking it.
    private ObservableCollection<ToolMemberViewModel> SyncTools(
        ObservableCollection<ToolMemberViewModel> current, IEnumerable<Microsoft.Extensions.AI.AITool> tools)
    {
        var kept = current.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var next = new ObservableCollection<ToolMemberViewModel>();
        foreach (var tool in tools)
            next.Add(kept.TryGetValue(tool.Name, out var existing)
                ? existing
                : new ToolMemberViewModel(_scope, tool.Name, tool.Description ?? string.Empty, GateNote(tool.Name)));
        return next;
    }

    /// <summary>
    /// Why a registered tool still refuses. These gates live in code rather than in the tool set — the tool
    /// is offered and returns "disabled by host policy" — so the panel says so instead of showing a green
    /// row for something the model cannot actually use.
    /// </summary>
    private string GateNote(string toolName)
    {
        switch (toolName)
        {
            case "ExecuteNode":
            case "ExecuteNodes":
            case "BroadcastNode":
            case "ReverseBroadcastNode":
            case "RunCompiledWorkflow":
            case "GetNodeResult":
                return _scope.AllowNodeExecution ? string.Empty : "宿主未开启节点执行（Config.AllowNodeExecution）";
            case "ExecuteCommandOnNode":
            case "ExecuteCommandById":
                return _scope.HasAllowedGenericCommands ? string.Empty : "宿主未放行任何通用命令（Config.AllowedGenericCommands）";
            default:
                return string.Empty;
        }
    }

    // ── Skills ──────────────────────────────────────────────────────────────

    private void BindSkills()
    {
        var rows = _scope.Skills?.Status.Skills;
        if (ReferenceEquals(rows, _skillRows)) return;

        if (_skillRows is not null)
        {
            _skillRows.CollectionChanged -= OnSkillRowsChanged;
            foreach (var row in _skillRows) row.PropertyChanged -= OnSkillRowChanged;
        }

        _skillRows = rows;

        if (_skillRows is not null)
        {
            _skillRows.CollectionChanged += OnSkillRowsChanged;
            foreach (var row in _skillRows) row.PropertyChanged += OnSkillRowChanged;
        }
    }

    private void OnSkillRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Refresh() and SetEnabled both go through Status.Reset(), so Add/Remove alone would leave the
        // panel bound to rows the scope has already discarded.
        if (e.OldItems is not null)
            foreach (SkillStatusViewModel row in e.OldItems) row.PropertyChanged -= OnSkillRowChanged;
        if (e.NewItems is not null)
            foreach (SkillStatusViewModel row in e.NewItems) row.PropertyChanged += OnSkillRowChanged;

        if (e.Action == NotifyCollectionChangedAction.Reset) BindSkills();
        QueueRebuild();
    }

    private void OnSkillRowChanged(object? sender, PropertyChangedEventArgs e) => QueueRebuild();

    private void RebuildSkills()
    {
        var rows = _scope.Skills?.Status.Skills;
        if (rows is null) { Skills = []; return; }

        var kept = Skills.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var next = new ObservableCollection<SkillMemberViewModel>();
        foreach (var row in rows)
        {
            if (kept.TryGetValue(row.Name, out var existing)) { existing.Sync(row); next.Add(existing); }
            else next.Add(new SkillMemberViewModel(_scope.Skills!, row));
        }
        Skills = next;
    }

    // ── MCP ─────────────────────────────────────────────────────────────────

    private void BindMcp()
    {
        var rows = _scope.Mcp?.Status.Servers;
        if (ReferenceEquals(rows, _mcpRows)) return;

        if (_mcpRows is not null)
        {
            _mcpRows.CollectionChanged -= OnMcpRowsChanged;
            foreach (var row in _mcpRows) row.PropertyChanged -= OnMcpRowChanged;
        }

        _mcpRows = rows;

        if (_mcpRows is not null)
        {
            _mcpRows.CollectionChanged += OnMcpRowsChanged;
            foreach (var row in _mcpRows) row.PropertyChanged += OnMcpRowChanged;
        }
    }

    private void OnMcpRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // LoadAsync() calls Status.Reset(), which the demo hits on every reload.
        if (e.OldItems is not null)
            foreach (McpServerStatusViewModel row in e.OldItems) row.PropertyChanged -= OnMcpRowChanged;
        if (e.NewItems is not null)
            foreach (McpServerStatusViewModel row in e.NewItems) row.PropertyChanged += OnMcpRowChanged;

        if (e.Action == NotifyCollectionChangedAction.Reset) BindMcp();
        QueueRebuild();
    }

    private void OnMcpRowChanged(object? sender, PropertyChangedEventArgs e) => QueueRebuild();

    private void RebuildMcpServers()
    {
        var rows = _scope.Mcp?.Status.Servers;
        if (rows is null) { McpServers = []; return; }

        var kept = McpServers.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var next = new ObservableCollection<McpServerMemberViewModel>();
        foreach (var row in rows)
        {
            var member = kept.TryGetValue(row.Name, out var existing)
                ? existing
                : new McpServerMemberViewModel(_scope.Mcp!, row);
            member.Sync(row);
            member.RebuildTools();
            member.DescribeTools();
            next.Add(member);
        }
        McpServers = next;
    }

    private void NotifyAggregates()
    {
        SummaryText = $"工具 {SystemToolSummary} · Skill {SkillSummary} · MCP {McpStatusText} · 子代理 {SubAgentSummary} · {CallSummary}";
        OnPropertyChanged(nameof(SystemToolSummary));
        OnPropertyChanged(nameof(SkillSummary));
        OnPropertyChanged(nameof(McpSummary));
        OnPropertyChanged(nameof(McpStatusText));
        OnPropertyChanged(nameof(CanReloadMcp));
        OnPropertyChanged(nameof(SubAgentSummary));
        OnPropertyChanged(nameof(CallSummary));
    }

    /// <summary>Detaches from the scope. Call when the view that owns the panel goes away.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _scope.Changed -= OnScopeChanged;
        _scope.ToolCalled -= OnToolCalled;

        if (_boundSubAgents is not null)
        {
            _boundSubAgents.Changed -= OnSubAgentsChanged;
            _boundSubAgents = null;
        }

        if (_skillRows is not null)
        {
            _skillRows.CollectionChanged -= OnSkillRowsChanged;
            foreach (var row in _skillRows) row.PropertyChanged -= OnSkillRowChanged;
        }
        if (_mcpRows is not null)
        {
            _mcpRows.CollectionChanged -= OnMcpRowsChanged;
            foreach (var row in _mcpRows) row.PropertyChanged -= OnMcpRowChanged;
        }
    }
}
