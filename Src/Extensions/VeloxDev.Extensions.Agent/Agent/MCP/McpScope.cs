using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using CliWrap;
using VeloxDev.AI.Pipelines;
using CliWrap.Buffered;
using Microsoft.Agents.AI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using VeloxDev.Serialization;

namespace VeloxDev.AI.MCP;

/// <summary>
/// Local MCP environment configuration.
/// <para>
/// Manages the MCP installation root directory and provides <see cref="LoadAsync"/>
/// to install MCP server packages and connect via stdio.
/// </para>
/// <para>
/// The <see cref="McpServerConfiguration.Package"/> is a runtime-relative path:
/// <c>{root}/node/{Package}</c> (npm),
/// <c>{root}/py/{Package}</c> (Python),
/// <c>{root}/dotnet/{Package}</c> (.NET),
/// <c>{root}/exe/{Package}</c> (any executable).
/// For Dotnet mode, Package includes the DLL name, e.g. "sharp-email-mcp/SharpEmailMcp.dll".
/// For Exe mode, Package is the path to any executable, e.g. "tools/my-tool.exe".
/// </para>
/// </summary>
public class McpScope : IAsyncDisposable
{
    // ── Events ─────────────────────────────────────────────────────────────

    /// <summary>Raised when a server fails to load. The error is not rethrown.</summary>
    public event Action<McpServerConfiguration, Exception>? ServerError;

    // ── Local configuration ────────────────────────────────────────────────

    /// <summary>
    /// MCP installation root (relative to <see cref="AppContext.BaseDirectory"/>).
    /// Defaults to <c>".evn/mcp"</c>.
    /// </summary>
    public string McpRootRelative { get; private set; } = ".evn/mcp";

    // ── Internal state ─────────────────────────────────────────────────────

    private static readonly SemaphoreSlim s_installLock = new(1, 1);
    private static readonly List<string> s_installed = [];

    // ── Fluent configuration ───────────────────────────────────────────────

    /// <summary>Sets the root directory, relative to the application base, that MCP servers are resolved from.</summary>
    public McpScope SetMcpRoot(string relativePath)
    {
        McpRootRelative = relativePath;
        return this;
    }

    /// <summary>
    /// The session's permission policy, when a workflow scope composed this one. Called with a synthesised
    /// invocation for the calls whose <i>arguments</i> decide the answer — adding a server is the one case:
    /// from a local package it installs and runs software, over Http it only sends data out, and a rule layer
    /// that can only match tool names cannot tell those apart.
    /// </summary>
    internal Func<ToolInvocation, PermissionDecision>? PermissionCheck { get; set; }

    /// <summary>Whether a composed host is deciding this scope's calls, and so whether the tools must ask.</summary>
    /// <remarks>
    /// A standalone <see cref="McpScope"/> has no wrapper around its tools, so nothing else can put a call to
    /// the user. Without this the two write tools would run unasked the moment the ladder they used to climb
    /// was removed — a loosening this scope never asked for.
    /// </remarks>
    internal bool IsComposed => PermissionCheck is not null;

    /// <summary>Independent permission gate used when this scope runs without a workflow host.</summary>
    public AgentPermissionGate PermissionGate { get; } = new();

    /// <summary>What the policy says about a synthesised call.</summary>
    internal PermissionDecision Judge(string name, IReadOnlyDictionary<string, object?> arguments)
    {
        var invocation = new ToolInvocation(
            new AgentToolDescriptor
            {
                Name = name,
                Source = new AgentToolSource(AgentToolSourceKind.McpManagement),
                RequiredPermissions = AgentPermissions.Configure,
                BudgetBucket = AgentToolBudgetBucket.Write,
            },
            arguments);
        return PermissionCheck?.Invoke(invocation) ?? PermissionGate.Evaluate(invocation);
    }

    /// <summary>
    /// Asks the user to approve an operation the Agent requested. Returns <c>true</c> to proceed.
    /// Registered on this scope so MCP self-service can gate itself without depending on the workflow
    /// layer; <c>WorkflowAgentScope.SetMcps</c> wires this to the scope's own confirmation handler.
    /// When no handler is registered the answer is <c>false</c> — an unanswerable prompt must deny, not
    /// silently allow.
    /// </summary>
    public McpScope SetConfirmationHandler(Func<string, string, Task<bool>> handler)
    {
        _confirmationHandler = handler;
        return this;
    }

    private Func<string, string, Task<bool>>? _confirmationHandler;

    /// <summary>Runs the registered confirmation handler, denying when there is none.</summary>
    internal Func<string, string, Task<bool>> ConfirmationResolver =>
        _confirmationHandler ?? ((_, _) => Task.FromResult(false));

    /// <summary>
    /// Global connection timeout (Http mode only). Acts as the remote server's transport-layer
    /// connection timeout + MCP initialization timeout, with a hard fallback via the host-side CTS
    /// (SDK 2.x internal timeouts may fail for some remote servers — see csharp-sdk#784).
    /// Per-server override via <see cref="McpServerConfiguration.Options"/> (the <c>connectionTimeout</c> key).
    /// </summary>
    public McpScope SetConnectionTimeout(TimeSpan? timeout)
    {
        ConnectionTimeout = timeout;
        return this;
    }

    internal TimeSpan? ConnectionTimeout { get; private set; }

    // ── Global bindable status ─────────────────────────────────────────────

    /// <summary>
    /// Globally bindable server status view-model. The host UI binds <see cref="McpStatusViewModel.Servers"/> to show
    /// each server's alive/installing/connecting/error status. Driven live during <see cref="LoadAsync"/>.
    /// </summary>
    public McpStatusViewModel Status { get; } = new();

    // ── Loaded MCP server tools (dynamic, supports mid-session add/remove) ──

    private readonly object _loadedToolsLock = new();
    private readonly Dictionary<string, IReadOnlyList<AITool>> _loadedToolSets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The servers this scope hosts, keyed as <see cref="_loadedToolSets"/> is.
    /// <para>
    /// A hosted server owns its live client for as long as it offers tools: every tool it hands out holds a
    /// reference to that client, and for stdio modes the client owns the child process — dropping the reference
    /// without releasing it leaks the process. That is why a same-named reload goes through the host rather than
    /// overwriting a map entry, and why the map holds the host instead of the client.
    /// </para>
    /// </summary>
    private readonly Dictionary<string, HostedMcpServer> _hosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// All tools of currently connected MCP servers (aggregated per server). Once a server loads
    /// successfully mid-session (<see cref="LoadAsync"/> / <see cref="AddAsync"/>), its tools are
    /// immediately available; they disappear automatically after unloading
    /// (<see cref="UnloadServer"/> / <see cref="UnloadServerAsync"/>).
    /// </summary>
    public IReadOnlyList<AITool> LoadedTools
    {
        get
        {
            lock (_loadedToolsLock)
                return
                [
                    .. _loadedToolSets
                        .Where(kv => !_disabledServers.Contains(kv.Key))
                        .SelectMany(kv => kv.Value.Where(t => !_disabledServerTools.Contains(ToolKey(kv.Key, t.Name))))
                ];
        }
    }

    /// <summary>
    /// Every offered tool paired with the server that exports it, honouring the same switches as
    /// <see cref="LoadedTools"/>.
    /// </summary>
    /// <remarks>
    /// The pair is what a permission rule aimed at one server needs: two servers can export a tool of the same
    /// name, so a rule that could only see the name would either miss it or catch both.
    /// </remarks>
    internal IReadOnlyList<(string Server, AITool Tool)> LoadedToolsByServer
    {
        get
        {
            lock (_loadedToolsLock)
                return
                [
                    .. _loadedToolSets
                        .Where(kv => !_disabledServers.Contains(kv.Key))
                        .SelectMany(kv => kv.Value
                            .Where(t => !_disabledServerTools.Contains(ToolKey(kv.Key, t.Name)))
                            .Select(t => (kv.Key, t)))
                ];
        }
    }

    /// <summary>
    /// Individual server tools switched off via <see cref="SetToolEnabled"/>, keyed
    /// <c>server/tool</c> so two servers exposing the same tool name stay independent.
    /// </summary>
    private readonly HashSet<string> _disabledServerTools = new(StringComparer.OrdinalIgnoreCase);

    private static string ToolKey(string server, string tool) => server + "/" + tool;

    /// <summary>
    /// Servers switched off via <see cref="SetServerEnabled"/>. Their tools stay loaded and their
    /// connection stays up; they are simply not offered to the model. Empty by default.
    /// </summary>
    private readonly HashSet<string> _disabledServers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Switches one server's tools on or off <b>without touching its connection</b> — the counterpart of
    /// <see cref="UnloadServer"/>, and a deliberately different operation. Disabling is instant, costs no
    /// reconnect, and is undone by switching back on; unloading tears the process/transport down and has
    /// to be paid for again on the next load.
    /// <para>
    /// Works for a server that is not connected yet too: the switch is remembered, so a server disabled
    /// before it loads stays out of the tool set once it does.
    /// </para>
    /// </summary>
    /// <param name="name">Server name as it appears in <see cref="Status"/>.</param>
    /// <param name="enabled">Whether the server's tools should reach the Agent.</param>
    /// <returns>Whether the switch actually moved.</returns>
    public bool SetServerEnabled(string name, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        bool changed;
        lock (_loadedToolsLock)
            changed = enabled ? _disabledServers.Remove(name) : _disabledServers.Add(name);

        if (!changed) return false;

        // 版本先推进：即使下面那次投递失败，禁用集也已经变了，按版本缓存提示词的 provider
        // 必须看到这次变化，否则会继续把已关闭的工具交给模型。
        Interlocked.Increment(ref _version);

        // Mirror into the status row so a bound checkbox follows.
        //
        // Posted, not awaited: the mirror is a pure UI concern with no ordering contract, and blocking a
        // background caller on the UI thread is the deadlock this file warns about elsewhere.
        // UpdateStatus short-circuits when there is no UI context (or we are already on it), so unit tests
        // still observe the mirror synchronously. A dispatcher that is already shut down must not turn a
        // completed switch into an exception; the failure goes to the existing error channel instead.
        try
        {
            UpdateStatus(() =>
            {
                var row = Status.Servers.FirstOrDefault(
                    s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                if (row is not null) row.IsEnabled = enabled;
            });
        }
        catch (Exception ex)
        {
            var config = RegisteredServers.FirstOrDefault(
                c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? new McpServerConfiguration { Name = name };
            ServerError?.Invoke(config, ex);
        }

        return true;
    }

    /// <summary>Whether the named server's tools are currently offered to the model.</summary>
    public bool IsServerEnabled(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        lock (_loadedToolsLock)
            return !_disabledServers.Contains(name);
    }

    /// <summary>A snapshot of the switched-off server names.</summary>
    public IReadOnlyList<string> DisabledServerNames
    {
        get { lock (_loadedToolsLock) return [.. _disabledServers]; }
    }

    /// <summary>
    /// Switches one tool of one server on or off, independently of the server itself. Narrower than
    /// <see cref="SetServerEnabled"/>: the server keeps offering its other tools.
    /// <para>
    /// The switch is remembered by name, so it survives a reload of the same server and works before the
    /// tool is known.
    /// </para>
    /// </summary>
    /// <param name="serverName">Server the tool belongs to.</param>
    /// <param name="toolName">Tool name as reported by <see cref="GetServerTools"/>.</param>
    /// <param name="enabled">Whether the tool should reach the Agent.</param>
    /// <returns>Whether the switch actually moved.</returns>
    public bool SetToolEnabled(string serverName, string toolName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(toolName)) return false;

        bool changed;
        lock (_loadedToolsLock)
        {
            var key = ToolKey(serverName, toolName);
            changed = enabled ? _disabledServerTools.Remove(key) : _disabledServerTools.Add(key);
        }

        if (!changed) return false;
        Interlocked.Increment(ref _version);
        return true;
    }

    /// <summary>
    /// Whether the named tool of the named server is currently offered. A tool is offered only when both
    /// it and its server are switched on.
    /// </summary>
    public bool IsToolEnabled(string serverName, string toolName)
    {
        if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(toolName)) return false;
        lock (_loadedToolsLock)
            return !_disabledServers.Contains(serverName) && !_disabledServerTools.Contains(ToolKey(serverName, toolName));
    }

    private long _version;
    private int _configurationChange;

    internal bool TryBeginConfigurationChange() => Interlocked.Exchange(ref _configurationChange, 1) == 0;

    internal void EndConfigurationChange() => Volatile.Write(ref _configurationChange, 0);

    /// <summary>
    /// Monotonic version of the loaded-server set. Advances whenever a server is loaded, added, unloaded
    /// or removed, or when its status changes, so a prompt provider caching on it knows when its tool
    /// list went stale.
    /// </summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>
    /// Identifies this scope for a context provider's session-state key. The Agent Framework throws when
    /// two providers attached to one agent share a key, and keys default to the provider's type name — so
    /// the discriminator has to live on the scope, not on the provider.
    /// <para>
    /// Per scope, deliberately: two providers built from <i>one</i> scope then collide and fail loudly at
    /// agent construction, which is the right outcome. A per-provider id would instead let both through
    /// and duplicate every MCP tool and the inventory block in the same turn.
    /// </para>
    /// </summary>
    internal string InstanceId { get; } = Guid.NewGuid().ToString("N");

    // ── Registered configurations ───────────────────────────────────────────

    private readonly object _registeredLock = new();
    private readonly List<McpServerConfiguration> _registered = [];

    /// <summary>
    /// The configurations the Agent may load by name. Populated by <see cref="SetServers"/>, and also by
    /// whatever <see cref="LoadAsync"/> or <see cref="AddAsync"/> was actually given — so a host that
    /// only loads directly still gets a reloadable set rather than an empty one.
    /// </summary>
    public IReadOnlyList<McpServerConfiguration> RegisteredServers
    {
        get
        {
            lock (_registeredLock)
                return [.. _registered];
        }
    }

    /// <summary>
    /// Pre-registers configurations for the Agent to load by name. A later call with the same name
    /// replaces the earlier one.
    /// </summary>
    public McpScope SetServers(params McpServerConfiguration[] servers)
    {
        var changed = false;
        foreach (var config in servers ?? [])
        {
            if (config is null) continue;
            Remember(config);
            changed = true;

            // Already connected: point the host at the new configuration. Nothing is torn down here — the next
            // call that server takes is what rebuilds it, so a host rewriting its list every turn does not pay
            // for reconnecting servers nobody is using.
            HostedMcpServer? host;
            lock (_loadedToolsLock) _hosts.TryGetValue(config.Name, out host);
            host?.SetConfiguration(config);
        }
        // What the Agent may load by name is part of what it is told, so a cached render is stale now.
        if (changed) Interlocked.Increment(ref _version);
        return this;
    }

    /// <summary>
    /// Points a server at a new configuration and, when it is connected, applies it now.
    /// </summary>
    /// <param name="config">The configuration to move the server to, by name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>
    /// Whether the new configuration was reached, or <see langword="null"/> when the server is registered but
    /// not connected — nothing is running to reconfigure, so it takes effect the next time it is loaded.
    /// </returns>
    /// <remarks>
    /// The difference from <see cref="SetServers"/> is when the work happens: that one only marks the
    /// connection stale, because a host rewriting its list has no reason to reconnect a server nobody is
    /// using. A caller that has just been told to change something wants to know whether it worked.
    /// </remarks>
    internal async Task<bool?> ReconfigureAsync(McpServerConfiguration config, CancellationToken ct)
    {
        SetServers(config);
        var host = FindHost(config.Name);
        return host is null ? null : await host.ReloadAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Records a configuration under its name, replacing any earlier one with that name.</summary>
    private void Remember(McpServerConfiguration config)
    {
        lock (_registeredLock)
        {
            _registered.RemoveAll(c => string.Equals(c.Name, config.Name, StringComparison.OrdinalIgnoreCase));
            _registered.Add(config);
        }
    }

    /// <summary>
    /// Makes a server's tools available without connecting to anything. Internal for tests.
    /// <para>
    /// The loaded-server path is the one a composing host is most likely to duplicate, and it is otherwise
    /// unreachable without a live MCP server or a fake transport — so without this seam the tests that
    /// guard it would assert against an empty set and pass no matter what.
    /// </para>
    /// </summary>
    /// <param name="name">Server name, as it would appear in the status list.</param>
    /// <param name="tools">The tools to expose as that server's.</param>
    internal void SeedLoadedTools(string name, IEnumerable<AITool> tools)
    {
        lock (_loadedToolsLock)
            _loadedToolSets[name] = [.. tools];

        UpdateStatus(() => Status.Track(new McpServerStatusViewModel
        {
            Name = name,
            State = McpServerStatus.Connected,
            ToolCount = _loadedToolSets[name].Count,
            // A switch flipped before the server was known has to survive the row being created now.
            IsEnabled = IsServerEnabled(name),
        }));

        Interlocked.Increment(ref _version);
    }

    /// <summary>
    /// What the model is told about the currently connected servers, as a Markdown table. Empty when no
    /// server has been registered.
    /// <para>
    /// Reads the status snapshot rather than the bound collection: a prompt is rendered on the agent
    /// invocation thread, not the UI thread.
    /// </para>
    /// </summary>
    public string BuildInventoryBlock()
    {
        var servers = Status.Snapshot;
        if (servers.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("## Connected MCP servers");
        sb.AppendLine();
        sb.AppendLine("| Server | State | Tools |");
        sb.AppendLine("| ------ | ----- | ----- |");
        foreach (var server in servers)
        {
            // A disabled server keeps its connection and its tool count, but offers the Agent nothing.
            // Reporting the real count here would contradict the tool set actually contributed this turn.
            var state = server.IsEnabled ? server.State.ToString() : $"{server.State} (disabled by host)";
            var offered = server.IsEnabled ? server.ToolCount : 0;
            sb.AppendLine($"| {server.Name} | {state} | {offered} |");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Whether this scope is a view granted to a spawned child rather than a host's own MCP surface.
    /// <para>
    /// A granted view is read-only: it holds the tools of the servers it was given and nothing else, it
    /// owns no client, and it refuses to load, unload, remove or add a server. See <see cref="CreateGrantedView"/>.
    /// </para>
    /// </summary>
    internal bool IsGrantedView { get; private set; }

    /// <summary>
    /// The server names a spawn may ask for: connected <i>and</i> switched on. The same set
    /// <see cref="LoadedTools"/> draws from, so a grant list built from here never names a server whose
    /// tools this scope is not offering.
    /// </summary>
    internal IReadOnlyList<string> GrantableNames
        => [.. Status.Snapshot.Where(s => s.IsActive).Select(s => s.Name)];

    /// <summary>
    /// A read-only view of <paramref name="parent"/>'s servers restricted to <paramref name="granted"/>,
    /// for a spawned child.
    /// <para>
    /// <b>Why a view rather than the scope itself.</b> Handing the child the parent's scope would hand it
    /// <c>LoadMcpServers</c>, <c>UnloadMcpServer</c> and <c>RemoveMcpServer</c> too — power over processes that the parent's own
    /// turn is suspended behind. A view is a different object with a different tool set, so the child's
    /// boundary is a fact about what it holds rather than a rule it is asked to respect.
    /// </para>
    /// <para>
    /// <b>Why it owns no client.</b> <see cref="_loadedClients"/> and <see cref="_loadedConfigs"/> stay
    /// empty, so disposing the view — which happens when the child's scope is disposed — cannot tear down
    /// a connection the parent is still using. The tools it exposes still reference the parent's clients;
    /// those outlive the view by construction, because the parent's scope is what owns them.
    /// </para>
    /// <para>
    /// <b>What it copies.</b> Only the granted servers, and only the tools of theirs the parent currently
    /// offers: a tool the host switched off on the parent is not a capability the parent has, so it is not
    /// one it can hand down. A granted name that is not connected simply produces no row — the grant list
    /// is intersected with reality rather than trusted.
    /// </para>
    /// <para>
    /// <b>Why the tool filter is here and not in the caller.</b> An MCP tool is switched on by the pair
    /// <c>server/tool</c> on this scope, not by its bare name on the workflow scope — so a caller that
    /// wanted to take one away by name would find that
    /// <c>WorkflowAgentScope.SetToolEnabled(name, false)</c> looks like a removal and removes nothing. The
    /// only place that switch can be honoured is where its key lives, which is this view.
    /// </para>
    /// </summary>
    /// <param name="parent">The scope whose servers are being drawn on.</param>
    /// <param name="granted">The server names to copy.</param>
    /// <param name="grantedTools">
    /// When non-null, the only tool names the view may offer — a spawn that named its tools takes away every
    /// MCP tool it did not name. Null means the parent's own set, unfiltered, which is what an inheriting
    /// spawn gets.
    /// </param>
    internal static McpScope CreateGrantedView(
        McpScope parent, IReadOnlyCollection<string> granted, IReadOnlyCollection<string>? grantedTools = null)
    {
        var allowed = new HashSet<string>(granted, StringComparer.OrdinalIgnoreCase);
        var toolsAllowed = grantedTools is null
            ? null
            : new HashSet<string>(grantedTools, StringComparer.OrdinalIgnoreCase);
        var view = new McpScope { IsGrantedView = true };
        view.SetSynchronizationContext(parent.UIContext);

        // Rows come from the parent's thread-safe snapshot, not from its bound collection: a spawn runs on
        // whatever thread the spawning tool was marshalled to, and enumerating `Servers` there races the UI.
        var rows = parent.Status.Snapshot
            .Where(s => s.IsActive && allowed.Contains(s.Name))
            .ToArray();

        Dictionary<string, IReadOnlyList<AITool>> offered;
        lock (parent._loadedToolsLock)
        {
            offered = rows
                .Where(r => parent._loadedToolSets.ContainsKey(r.Name))
                .ToDictionary(
                    r => r.Name,
                    r => (IReadOnlyList<AITool>)
                        [.. parent._loadedToolSets[r.Name]
                            .Where(t => parent.IsToolEnabled(r.Name, t.Name))
                            .Where(t => toolsAllowed is null || toolsAllowed.Contains(AgentToolNameEncoding.ForMcp(r.Name, t.Name)))],
                    StringComparer.OrdinalIgnoreCase);
        }

        lock (view._loadedToolsLock)
            foreach (var kvp in offered)
                view._loadedToolSets[kvp.Key] = kvp.Value;

        foreach (var row in rows)
        {
            var count = offered.TryGetValue(row.Name, out var tools) ? tools.Count : 0;
            view.Status.Track(new McpServerStatusViewModel
            {
                Name = row.Name,
                Description = row.Description,
                RunMode = row.RunMode,
                State = row.State,
                ToolCount = count,
                Error = row.Error,
                Endpoint = row.Endpoint,
                // Everything still in the view passed the parent's own switch, so the row says so.
                IsEnabled = true,
            });
        }

        return view;
    }

    /// <summary>
    /// Creates the context provider that contributes this scope's server inventory, its management tools
    /// and every connected server's tools on each agent invocation — everything a host needs to use MCP
    /// without the workflow layer.
    /// </summary>    /// <param name="policy">
    /// How the contributed tools behave. Omit for standalone use: the provider then builds a thread-only
    /// policy from this scope's own <see cref="SetSynchronizationContext"/>. A composing host passes
    /// <i>its</i> policy instead, so its budgets, callbacks and side effects still apply — and must pass
    /// the same instance it gives every other source, or the call counts diverge.
    /// </param>
    public AIContextProvider CreateContextProvider(
        ToolPipeline? tools = null, AgentPipeline? pipeline = null, bool contributeTools = true)
        => new McpAgentContextProvider(this, tools, pipeline, contributeTools);

    /// <summary>
    /// Unloads a server (mid-session teardown): removes its tool set, resets its status row to
    /// <see cref="McpServerStatus.NotStarted"/> and disposes the underlying client (terminating the
    /// child process for stdio modes). The server stays registered so it can be loaded again.
    /// <para>
    /// Returns whether <paramref name="name"/> was known to this scope — registered, tracked in status,
    /// hosted, or carrying loaded tools. An unknown name changes nothing and returns <see langword="false"/>.
    /// </para>
    /// <para>
    /// Blocks until disposal completes. Prefer <see cref="UnloadServerAsync"/> in async code — this
    /// overload exists for the synchronous callers the public surface already had.
    /// </para>
    /// </summary>
    public bool UnloadServer(string name)
        => UnloadServerAsync(name).GetAwaiter().GetResult();

    /// <summary>
    /// Unloads a server (mid-session teardown): removes its tool set, resets its status row to
    /// <see cref="McpServerStatus.NotStarted"/> (clearing any error and tool count) and disposes the
    /// underlying client. The server stays registered so it can be loaded again later via
    /// <see cref="LoadAsync"/>, <see cref="AddAsync"/> or <c>LoadMcpServers</c>.
    /// <para>
    /// Returns whether <paramref name="name"/> was known to this scope — registered, tracked in status,
    /// hosted, or carrying loaded tools. An unknown name changes nothing and returns <see langword="false"/>.
    /// </para>
    /// </summary>
    public async Task<bool> UnloadServerAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        HostedMcpServer? host;
        bool hadTools;
        bool hadHost;
        lock (_loadedToolsLock)
        {
            hadTools = _loadedToolSets.Remove(name);
            hadHost = _hosts.TryGetValue(name, out host);
            if (hadHost) _hosts.Remove(name);
        }

        var hadRow = false;
        var rowChanged = false;
        await RunOnUIAsync(() =>
        {
            var status = Status.Servers.FirstOrDefault(
                s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (status is null) return;

            hadRow = true;
            if (status.State != McpServerStatus.NotStarted || status.ToolCount != 0 || status.Error is not null)
            {
                status.State = McpServerStatus.NotStarted;
                // The tools went with the client. Leaving the old count behind made the row claim
                // "3 tools" for a server that now has none; a stale error would contradict NotStarted.
                status.ToolCount = 0;
                status.Error = null;
                rowChanged = true;
            }
        }).ConfigureAwait(false);

        bool hadConfig;
        lock (_registeredLock)
            hadConfig = _registered.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        // 未知名前不做任何状态改动，也不推进版本；已知但当前无连接/工具时仍算处理成功。
        if (!hadTools && !hadHost && !hadRow && !hadConfig)
            return false;

        if (host is not null)
            await host.DisposeAsync().ConfigureAwait(false);

        if (hadTools || hadHost || rowChanged)
            Interlocked.Increment(ref _version);
        return true;
    }

    /// <summary>
    /// Removes a server from this scope entirely: unregisters its configuration, drops its tools and
    /// host, removes its status row and clears every switch remembered for it. Returns whether anything
    /// was known for that name.
    /// <para>
    /// Unlike <see cref="UnloadServerAsync"/>, which tears the connection down but keeps the
    /// configuration so the server can be loaded again, removal forgets the server. A failed
    /// <see cref="AddAsync"/> leaves its configuration registered with status
    /// <see cref="McpServerStatus.Error"/>; remove it here.
    /// </para>
    /// <para>
    /// Blocks until disposal completes. Prefer <see cref="RemoveServerAsync"/> in async code.
    /// </para>
    /// </summary>
    public bool RemoveServer(string name)
        => RemoveServerAsync(name).GetAwaiter().GetResult();

    /// <summary>
    /// Removes a server from this scope entirely: unregisters its configuration, drops its tools and
    /// host, removes its status row and clears every switch remembered for it.
    /// <para>
    /// Returns whether anything was known for <paramref name="name"/>; an unknown name changes nothing
    /// and returns <see langword="false"/>.
    /// </para>
    /// </summary>
    public async Task<bool> RemoveServerAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        HostedMcpServer? host;
        bool hadTools;
        bool hadHost;
        bool hadSwitches;
        lock (_loadedToolsLock)
        {
            hadTools = _loadedToolSets.Remove(name);
            hadHost = _hosts.TryGetValue(name, out host);
            if (hadHost) _hosts.Remove(name);
            hadSwitches = _disabledServers.Remove(name);
            hadSwitches |= _disabledServerTools.RemoveWhere(
                key => key.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)) > 0;
        }

        bool hadConfig;
        lock (_registeredLock)
            hadConfig = _registered.RemoveAll(
                c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;

        var hadRow = false;
        await RunOnUIAsync(() => hadRow = Status.Remove(name)).ConfigureAwait(false);

        if (!hadTools && !hadHost && !hadConfig && !hadSwitches && !hadRow)
            return false;

        if (host is not null)
            await host.DisposeAsync().ConfigureAwait(false);

        Interlocked.Increment(ref _version);
        return true;
    }

    /// <summary>
    /// Disposes every connected server's client. For stdio modes this terminates the child processes,
    /// which would otherwise outlive the scope. Safe to call more than once.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        var failures = await ReleaseHostsAsync(DetachAllHosts()).ConfigureAwait(false);
        lock (_loadedToolsLock)
            _loadedToolSets.Clear();

        // Unlike the replace path, explicit disposal surfaces teardown failures to its caller.
        if (failures.Count > 0)
            throw new AggregateException("One or more MCP clients failed to dispose.", failures);
    }

    /// <summary>
    /// UI thread context (optional). When registered, all status updates marshal to this context,
    /// for hosts that bind on a UI thread (WPF/Avalonia, etc.); when not registered, updates run
    /// on the caller's thread.
    /// </summary>
    public McpScope SetSynchronizationContext(SynchronizationContext? context)
    {
        UIContext = context;
        return this;
    }

    internal SynchronizationContext? UIContext { get; private set; }

    /// <summary>Marshals a status update to the UI thread (when registered and not already on it).</summary>
    private void UpdateStatus(Action update)
    {
        var ui = UIContext;
        if (ui is null || ReferenceEquals(ui, SynchronizationContext.Current))
        {
            update();
            return;
        }
        ui.Post(_ => update(), null);
    }

    // 把界面更新投递到 UI 线程并等待它完成，调用方紧接着就能观察到状态。
    // 用 Post+等待而不是阻塞的 Send：调用方在别的线程，UI 线程可能正在等这个操作，Send 会死锁。
    internal Task RunOnUIAsync(Action update)
    {
        var ui = UIContext;
        if (ui is null || ReferenceEquals(ui, SynchronizationContext.Current))
        {
            update();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ =>
        {
            try
            {
                update();
                tcs.TrySetResult(null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }, null);
        return tcs.Task;
    }

    // ── Remote (Http) OAuth redirect ─────────────────────────────────────────

    private Func<Uri, Uri, CancellationToken, Task<string?>>? _oauthAuthorizationRedirect;

    /// <summary>
    /// Registers the OAuth authorization-redirect handler for remote (<see cref="McpServerRunMode.Http"/>)
    /// servers. The handler receives the <paramref name="authorizationUri"/> to open in the user's browser
    /// and the expected <paramref name="redirectUri"/>, waits for authorization, and returns the final
    /// redirect URL carrying the auth code (as a string). When not set, the MCP SDK's default console-input
    /// handler is used (headless scenarios should always register this). Replaces any previously registered handler.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The returned URL must carry the <c>state</c> parameter</b>, and the <c>iss</c> parameter whenever the
    /// authorization server sends one. The SDK matches <c>state</c> against the value it sent before it will
    /// exchange the code, and validates <c>iss</c> per
    /// <see href="https://datatracker.ietf.org/doc/html/rfc9207">RFC 9207</see> when present; a response that
    /// omits <c>state</c> is rejected. Both checks exist to bind the response to the request that started the
    /// flow, which is what mitigates authorization-response mix-up and CSRF.
    /// </para>
    /// <para>
    /// This is stricter than the pre-9.0.228 behaviour, where the returned URL was handed to the SDK as-is and
    /// neither parameter was verified.
    /// </para>
    /// </remarks>
    public McpScope SetOAuthAuthorizationRedirect(Func<Uri, Uri, CancellationToken, Task<string?>> handler)
    {
        _oauthAuthorizationRedirect = handler;
        return this;
    }

    /// <summary>
    /// Adapts the host's "return the final redirect URL" hook to the SDK's response-bound callback.
    /// <para>
    /// The host keeps returning a URL; this pulls <c>code</c>, <c>state</c> and <c>iss</c> out of it. That split
    /// exists because the SDK's obsolete redirect delegate delivered only the code, so <c>state</c> and the
    /// RFC 9207 issuer were skipped — see <see cref="SetOAuthAuthorizationRedirect"/>.
    /// </para>
    /// </summary>
    private static Func<AuthorizationCallbackContext, CancellationToken, Task<AuthorizationResult?>>
        BuildAuthorizationCallbackHandler(Func<Uri, Uri, CancellationToken, Task<string?>> handler)
        => async (context, cancellationToken) =>
        {
            var callback = await handler(context.AuthorizationUri, context.RedirectUri, cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(callback))
                return new AuthorizationResult { Code = string.Empty, State = string.Empty };

            // The host may hand back either the whole callback URL or just its query. Try the URL first and
            // fall back to treating the rest as a query, so both shapes work.
            var query = Uri.TryCreate(callback, UriKind.Absolute, out var callbackUri)
                ? callbackUri.Query
                : callback;

            return new AuthorizationResult
            {
                Code = ReadQueryParameter(query, "code") ?? string.Empty,
                State = ReadQueryParameter(query, "state") ?? string.Empty,
                Iss = ReadQueryParameter(query, "iss"),
            };
        };

    /// <summary>
    /// Reads one parameter out of a query string. Absent and empty are both <c>null</c>: the SDK treats a
    /// missing <c>state</c> as a mismatch, and an empty string would be indistinguishable from a real one.
    /// </summary>
    private static string? ReadQueryParameter(string? query, string name)
    {
        // 显式判空而不是 string.IsNullOrEmpty：netstandard2.0 上后者没有 [NotNullWhen(false)]，不会缩小可空性。
        if (query is null || query.Length == 0) return null;

        foreach (var pair in query.TrimStart('?').Split('&'))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0) continue;
            if (!string.Equals(pair.Substring(0, separator), name, StringComparison.OrdinalIgnoreCase)) continue;

            var value = Uri.UnescapeDataString(pair.Substring(separator + 1).Replace('+', ' '));
            return value.Length == 0 ? null : value;
        }

        return null;
    }

    // ── Execution ──────────────────────────────────────────────────────────

    /// <summary>Loads <paramref name="servers"/>, replacing whatever was loaded before, and returns their tools.</summary>
    public async Task<AITool[]> LoadAsync(
        IEnumerable<McpServerConfiguration> servers, CancellationToken ct = default)
    {
        var mcpRoot = ResolveMcpRoot();

        await RunOnUIAsync(() => { Status.Reset(); Status.SetLoading(true); }).ConfigureAwait(false);
        // REPLACE semantics: whatever was loaded before is going away, so its clients must be released
        // here — otherwise the stdio child processes of the replaced servers outlive the reload.
        await ReleaseHostsAsync(DetachAllHosts()).ConfigureAwait(false);
        lock (_loadedToolsLock)
            _loadedToolSets.Clear();
        try
        {
            var allTools = new List<AITool>();
            foreach (var config in servers)
            {
                if (config is null) continue;
                // Loading a configuration makes it reloadable by name afterwards, so the Agent's
                // management tools can bring it back without the host handing the list over again.
                Remember(config);
                allTools.AddRange(await LoadOneAsync(config, mcpRoot, ct).ConfigureAwait(false));
            }
            return [.. allTools];
        }
        finally
        {
            await RunOnUIAsync(() => Status.SetLoading(false)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pre-registers the servers in an <c>.mcp.json</c> document (<see cref="McpConfigurationFile"/>) so the
    /// Agent can load them by name. The document is read once here; re-reading it is a host decision.
    /// </summary>
    /// <param name="path">The <c>.mcp.json</c> path.</param>
    /// <returns>This scope, for chaining.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The document is not a valid MCP server map.</exception>
    public McpScope SetServersFromFile(string path)
        => SetServers([.. McpConfigurationFile.Load(path)]);

    /// <summary>
    /// Loads the servers in an <c>.mcp.json</c> document, replacing whatever was loaded before — the same
    /// replace semantics as <see cref="LoadAsync"/>.
    /// </summary>
    /// <param name="path">The <c>.mcp.json</c> path.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The tools contributed by the loaded servers.</returns>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The document is not a valid MCP server map.</exception>
    public Task<AITool[]> LoadConfigurationFileAsync(string path, CancellationToken ct = default)
        => LoadAsync(McpConfigurationFile.Load(path), ct);

    /// <summary>
    /// Loads <b>one</b> server without disturbing any server that is already loaded: the others keep
    /// their tools, their status entries and their live clients. This is the incremental counterpart to
    /// the destructive <see cref="LoadAsync"/>, and the entry point for adding a server mid-session.
    /// Returns the server's tools (empty when it failed — the failure is recorded on its status and
    /// raised through <see cref="ServerError"/>).
    /// <para>
    /// The configuration is registered before connecting. A failed connect therefore leaves it registered
    /// with a status row in <see cref="McpServerStatus.Error"/>, so it can be retried with
    /// <see cref="LoadAsync"/> or cleaned up with <see cref="RemoveServerAsync"/>.
    /// </para>
    /// </summary>
    public async Task<AITool[]> AddAsync(McpServerConfiguration config, CancellationToken ct = default)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        var mcpRoot = ResolveMcpRoot();
        Remember(config);

        await RunOnUIAsync(() => Status.SetLoading(true)).ConfigureAwait(false);
        try
        {
            return await LoadOneAsync(config, mcpRoot, ct).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUIAsync(() => Status.SetLoading(false)).ConfigureAwait(false);
        }
    }

    /// <summary>Resolves and ensures the MCP installation root.</summary>
    private string ResolveMcpRoot()
    {
        var mcpRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, McpRootRelative));
        Directory.CreateDirectory(mcpRoot);
        return mcpRoot;
    }

    /// <summary>Takes every hosted server out of the map, so callers can release them without holding the lock.</summary>
    private HostedMcpServer[] DetachAllHosts()
    {
        lock (_loadedToolsLock)
        {
            var hosts = _hosts.Values.ToArray();
            _hosts.Clear();
            return hosts;
        }
    }

    /// <summary>
    /// Releases hosted servers, reporting each failure against its own server and never letting one
    /// unresponsive server strand the rest. Returns the failures for callers that must surface them.
    /// </summary>
    private async Task<List<Exception>> ReleaseHostsAsync(HostedMcpServer[] hosts)
    {
        var failures = new List<Exception>();
        foreach (var host in hosts)
        {
            var config = host.Configuration;
            try
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ServerError?.Invoke(config, ex);
                failures.Add(ex);
            }
        }
        return failures;
    }

    private async Task<AITool[]> LoadOneAsync(McpServerConfiguration config, string mcpRoot, CancellationToken ct)
    {
        var status = await TrackServerAsync(config).ConfigureAwait(false);
        var existing = FindHost(config.Name);

        try
        {
            if (existing is not null)
            {
                // Already hosted: hand the host the new configuration. It connects that one and only then
                // releases the connection serving now, so a configuration that cannot be reached changes
                // nothing — and the connection it replaces is released properly, which the map overwrite this
                // replaces got wrong.
                existing.SetConfiguration(config);
                await SetServerStateAsync(status, McpServerStatus.Connecting).ConfigureAwait(false);

                // The failure case has already reported itself; the surviving tools stay offered.
                return await existing.ReloadAsync(ct).ConfigureAwait(false) ? [.. existing.OfferedTools] : [];
            }

            // First load: a local mode installs its runtime before anything connects.
            if (config.RunMode is McpServerRunMode.Npm or McpServerRunMode.Pip)
            {
                await SetServerStateAsync(status, McpServerStatus.Installing).ConfigureAwait(false);
                if (config.RunMode == McpServerRunMode.Npm)
                    await EnsureNpmPackageAsync(config.Package, config.Version, mcpRoot, ct).ConfigureAwait(false);
                else
                    await EnsurePipPackageAsync(config.Package, config.Version, mcpRoot, ct).ConfigureAwait(false);
            }

            await SetServerStateAsync(status, McpServerStatus.Connecting).ConfigureAwait(false);

            var host = new HostedMcpServer(config.Name, config, BindConnector(mcpRoot), ReportFor(config.Name));
            var tools = await host.StartAsync(ct).ConfigureAwait(false);

            var inserted = false;
            lock (_loadedToolsLock)
            {
                // 同名并发加载：先到的一个已经占住名字时，这个 host 没有主人。若照旧覆盖，
                // 败者的 client（stdio 下还有子进程）就再没有引用可以释放。
                if (!_hosts.ContainsKey(config.Name))
                {
                    _hosts[config.Name] = host;
                    _loadedToolSets[config.Name] = tools;
                    inserted = true;
                }
            }

            if (!inserted)
            {
                await host.DisposeAsync().ConfigureAwait(false);
                var winner = FindHost(config.Name);
                return winner is null ? [] : [.. winner.OfferedTools];
            }

            await PublishConnectedAsync(status, tools.Count).ConfigureAwait(false);
            Interlocked.Increment(ref _version);
            return [.. tools];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await RunOnUIAsync(() =>
            {
                status.Error = ex.Message;
                status.State = McpServerStatus.Error;
            }).ConfigureAwait(false);
            ServerError?.Invoke(config, ex);
            // A failed server changes observable state (a new status entry in Error) even though it
            // contributes no tools, so caches keyed on Version must still be invalidated.
            Interlocked.Increment(ref _version);
            return [];
        }
    }

    /// <summary>
    /// Replaces the connect step. Internal for tests: the lazy rebuild is otherwise unreachable without a live
    /// MCP server or a child process, and a test that could not reach it would assert against an empty tool set
    /// and pass whatever the rebuild did.
    /// </summary>
    /// <remarks>Receives the configuration, the resolved installation root, and cancellation.</remarks>
    internal Func<McpServerConfiguration, string, CancellationToken, Task<McpConnection>>? ConnectOverride { get; set; }

    /// <summary>Lists a connected server's MCP resources. Throws when the server is unknown or not connected.</summary>
    public Task<IReadOnlyList<McpClientResource>> ListResourcesAsync(string serverName, CancellationToken ct = default)
        => RequireHost(serverName).ListResourcesAsync(ct);

    /// <summary>Reads one resource from a connected server by URI or URI template.</summary>
    public Task<ReadResourceResult> ReadResourceAsync(string serverName, string uri, CancellationToken ct = default)
        => RequireHost(serverName).ReadResourceAsync(uri, ct);

    /// <summary>Lists a connected server's MCP prompts. Throws when the server is unknown or not connected.</summary>
    public Task<IReadOnlyList<McpClientPrompt>> ListPromptsAsync(string serverName, CancellationToken ct = default)
        => RequireHost(serverName).ListPromptsAsync(ct);

    /// <summary>Expands one prompt from a connected server, with optional arguments.</summary>
    public Task<GetPromptResult> GetPromptAsync(
        string serverName, string promptName, IReadOnlyDictionary<string, object?>? arguments = null, CancellationToken ct = default)
        => RequireHost(serverName).GetPromptAsync(promptName, arguments, ct);

    private HostedMcpServer RequireHost(string name)
        => FindHost(name) ?? throw new InvalidOperationException(
            $"MCP server '{name}' is not connected. Load it first, then retry.");

    /// <summary>The hosted server of that name, or null.</summary>
    private HostedMcpServer? FindHost(string name)
    {
        lock (_loadedToolsLock) return _hosts.TryGetValue(name, out var host) ? host : null;
    }

    /// <summary>Binds the installation root — resolved per load — into the connector a host is built with.</summary>
    private HostedMcpServer.Connector BindConnector(string mcpRoot)
        => (config, ct) => ConnectOverride is { } over
            ? over(config, mcpRoot, ct)
            : ConnectServerAsync(config, mcpRoot, ct);

    /// <summary>
    /// Turns a hosted server's reports into status rows and version moves. Raised from outside the server's lock,
    /// so taking this scope's lock here is safe — the order is always scope then server, never the reverse.
    /// </summary>
    private Action<HostedMcpServer.Phase, McpServerConfiguration, Exception?> ReportFor(string name)
        => (phase, config, error) =>
        {
            switch (phase)
            {
                case HostedMcpServer.Phase.Connecting:
                    UpdateStatus(() => SetRow(name, static row => row.State = McpServerStatus.Connecting));
                    break;

                case HostedMcpServer.Phase.Refreshed:
                    var tools = RefreshOfferedTools(name);
                    UpdateStatus(() => SetRow(name, row =>
                    {
                        row.State = McpServerStatus.Connected;
                        row.Error = null;
                        row.ToolCount = tools.Count;
                    }));
                    break;

                case HostedMcpServer.Phase.Failed:
                    if (error is not null) ServerError?.Invoke(config, error);
                    // The previous connection is still serving, so the row reports what is actually on offer
                    // rather than the zero a torn-down server would leave behind.
                    var kept = FindHost(name)?.OfferedTools.Count ?? 0;
                    UpdateStatus(() => SetRow(name, row =>
                    {
                        row.State = McpServerStatus.Error;
                        row.Error = error?.Message;
                        row.ToolCount = kept;
                    }));
                    break;
            }
        };

    /// <summary>
    /// Re-reads what a hosted server offers, and advances the version only when the tool names moved — a rebuild
    /// that changed nothing the model can see leaves the cached render valid, which is what makes a pure
    /// configuration change invisible to it.
    /// </summary>
    private IReadOnlyList<AITool> RefreshOfferedTools(string name)
    {
        lock (_loadedToolsLock)
        {
            if (!_hosts.TryGetValue(name, out var host)) return [];

            var tools = host.OfferedTools;
            // The proxies are stable, so an unchanged set is the very same instances in the very same order.
            var changed = !_loadedToolSets.TryGetValue(name, out var previous) || !previous.SequenceEqual(tools);
            _loadedToolSets[name] = tools;

            if (changed) Interlocked.Increment(ref _version);
            return tools;
        }
    }

    private void SetRow(string name, Action<McpServerStatusViewModel> mutate)
    {
        var row = Status.Servers.FirstOrDefault(
            s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (row is not null) mutate(row);
    }

    private Task PublishConnectedAsync(McpServerStatusViewModel status, int toolCount)
        => RunOnUIAsync(() =>
        {
            status.ToolCount = toolCount;
            status.Error = null;
            status.State = McpServerStatus.Connected;
        });

    /// <summary>The tools of a connected server (empty when not connected).</summary>
    public IReadOnlyList<AITool> GetServerTools(string name)
    {
        lock (_loadedToolsLock)
            return _loadedToolSets.TryGetValue(name, out var tools) ? tools : [];
    }

    // ── Status driving helpers ─────────────────────────────────────────────

    /// <summary>
    /// Ensures a status entry exists for <paramref name="config"/> and returns it, reusing a same-named
    /// entry rather than duplicating it. The lookup and the mutation both run inside the marshalled
    /// block: <see cref="McpStatusViewModel.Servers"/> is an <c>ObservableCollection</c> bound to the
    /// host UI, so reading it from the loading thread is a cross-thread access.
    /// </summary>
    private async Task<McpServerStatusViewModel> TrackServerAsync(McpServerConfiguration config)
    {
        McpServerStatusViewModel? status = null;
        await RunOnUIAsync(() =>
        {
            var existing = Status.Servers.FirstOrDefault(
                s => string.Equals(s.Name, config.Name, StringComparison.OrdinalIgnoreCase));

            if (existing is not null)
            {
                existing.Description = config.Description;
                existing.RunMode = config.RunMode;
                existing.Endpoint = config.Endpoint;
                existing.Error = null;
                existing.ToolCount = 0;
                existing.State = McpServerStatus.NotStarted;
                status = existing;
                return;
            }

            var created = new McpServerStatusViewModel
            {
                Name = config.Name,
                Description = config.Description,
                RunMode = config.RunMode,
                Endpoint = config.Endpoint,
                // A switch flipped before the server was known has to survive the row being created now.
                IsEnabled = IsServerEnabled(config.Name),
            };
            Status.Track(created);
            status = created;
        }).ConfigureAwait(false);

        return status!;
    }

    private Task SetServerStateAsync(McpServerStatusViewModel status, McpServerStatus state)
        => RunOnUIAsync(() => status.State = state);

    // ── Runtime directory helpers ──────────────────────────────────────────

    /// <summary>Returns the runtime-specific subdirectory name for a run mode.</summary>
    private static string GetRuntimeDir(McpServerRunMode mode) => mode switch
    {
        McpServerRunMode.Npm or McpServerRunMode.Npx => "node",
        McpServerRunMode.Pip or McpServerRunMode.Uvx  => "py",
        McpServerRunMode.Dotnet                       => "dotnet",
        McpServerRunMode.Exe                           => "exe",
        _ => "node",
    };

    /// <summary>
    /// Gets the working/installation directory for a configuration.
    /// <c>{mcpRoot}/{runtime}/{Package}</c>. If Package includes a filename
    /// (e.g. "sharp-email-mcp/SharpEmailMcp.dll"), uses the directory part.
    /// </summary>
    private static string GetPackageDir(McpServerConfiguration config, string mcpRoot)
    {
        var fullPath = Path.Combine(mcpRoot, GetRuntimeDir(config.RunMode), config.Package);
        return Path.HasExtension(fullPath)
            ? Path.GetDirectoryName(fullPath)!
            : fullPath;
    }

    // ── npm install (Node.js, isolated per package) ────────────────────────

    private static async Task EnsureNpmPackageAsync(
        string package, string? version, string mcpRoot, CancellationToken ct)
    {
        var key = "node:" + (version is not null ? $"{package}@{version}" : package);
        if (s_installed.Contains(key)) return;

        await s_installLock.WaitAsync(ct);
        try
        {
            if (s_installed.Contains(key)) return;

            var pkgDir = Path.Combine(mcpRoot, "node", package);
            Directory.CreateDirectory(pkgDir);

            var ver = version ?? "latest";
            var packageJson = "{\"name\":\"mcp-" + package + "\",\"private\":true,\"dependencies\":{"
                + "\"" + package + "\":\"" + ver + "\"}}";
            File.WriteAllText(Path.Combine(pkgDir, "package.json"), packageJson);

            var result = await Cli.Wrap("npm")
                .WithArguments("install --no-audit --no-fund")
                .WithWorkingDirectory(pkgDir)
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (result.ExitCode != 0)
                throw new InvalidOperationException(
                    "npm install failed (exit " + result.ExitCode + "):\n" + result.StandardError);

            s_installed.Add(key);
        }
        finally { s_installLock.Release(); }
    }

    // ── pip + venv (Python, isolated) ─────────────────────────────────────

    private static async Task EnsurePipPackageAsync(
        string package, string? version, string mcpRoot, CancellationToken ct)
    {
        var key = "py:" + (version is not null ? $"{package}@{version}" : package);
        if (s_installed.Contains(key)) return;

        await s_installLock.WaitAsync(ct);
        try
        {
            if (s_installed.Contains(key)) return;

            var venvDir = Path.Combine(mcpRoot, "py", "venvs", package);
            var pythonExe = GetVenvPythonExe(venvDir);

            // Step 1: create venv
            if (!File.Exists(pythonExe))
            {
                Directory.CreateDirectory(venvDir);
                var createResult = await Cli.Wrap("python")
                    .WithArguments($"-m venv \"{venvDir}\"")
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteBufferedAsync(ct);

                if (createResult.ExitCode != 0)
                    throw new InvalidOperationException(
                        "Failed to create venv:\n" + createResult.StandardError);
            }

            // Step 2: pip install into the venv
            var ver = version ?? "";
            var installResult = await Cli.Wrap(pythonExe)
                .WithArguments($"-m pip install {package}{ver} --quiet")
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(ct);

            if (installResult.ExitCode != 0)
                throw new InvalidOperationException(
                    $"pip install {package} failed:\n" + installResult.StandardError);

            s_installed.Add(key);
        }
        finally { s_installLock.Release(); }
    }

    // ── MCP protocol connection ────────────────────────────────────────────

    private async Task<McpConnection> ConnectServerAsync(
        McpServerConfiguration config, string mcpRoot, CancellationToken ct)
    {
        var transport = config.RunMode == McpServerRunMode.Http
            ? (IClientTransport)CreateHttpTransport(config)
            : CreateStdioTransport(config, mcpRoot);

        var effectiveTimeout = GetEffectiveConnectionTimeout(config);

        // Host-side hard fallback: SDK 2.x internal timeouts may fail for some remote servers
        // (csharp-sdk#784). Use a linked CTS so connection/initialization can never hang forever.
        // Only when OUR timeout fires (not caller cancellation) wrap it as a TimeoutException and
        // hand it back to LoadAsync to be handled as a per-server error.
        using var timeoutCts = effectiveTimeout is { } t && config.RunMode == McpServerRunMode.Http
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        if (timeoutCts is not null)
            timeoutCts.CancelAfter(effectiveTimeout!.Value);

        var connectCt = timeoutCts?.Token ?? ct;
        var options = effectiveTimeout is { } to && config.RunMode == McpServerRunMode.Http
            ? new McpClientOptions { InitializationTimeout = to }
            : null;

        var client = await McpClient.CreateAsync(transport, options, null, connectCt).ConfigureAwait(false);
        try
        {
            var tools = await client.ListToolsAsync().ConfigureAwait(false);
            return new McpConnection(client, [.. tools.Cast<AIFunction>()]);
        }
        catch (OperationCanceledException) when (
            timeoutCts is { IsCancellationRequested: true } && !ct.IsCancellationRequested)
        {
            await SafeDisposeAsync(client).ConfigureAwait(false);
            throw new TimeoutException(
                $"MCP server '{config.Name}' connection timed out after {effectiveTimeout}.");
        }
        catch
        {
            // Listing failed after the client (and, for stdio, its child process) already exists. The
            // caller never gets a reference in this path, so it must be released here.
            await SafeDisposeAsync(client).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Disposes during a failure path, where a teardown error must not mask the original one.</summary>
    private static async Task SafeDisposeAsync(McpClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Intentionally ignored: the caller is already unwinding a more informative failure.
        }
    }

    private static IClientTransport CreateStdioTransport(McpServerConfiguration config, string mcpRoot)
        => new StdioClientTransport(BuildStdioTransportOptions(config, mcpRoot));

    /// <summary>Builds the stdio transport options: command line + Options (env / workingDirectory). Internal for tests.</summary>
    internal static StdioClientTransportOptions BuildStdioTransportOptions(McpServerConfiguration config, string mcpRoot)
    {
        // Every local mode resolves to the same (command, arguments) pair and then goes through the one
        // StdioClientTransport below. Normal is that pair as written; the other modes only prepend their
        // install/launch wrapper (npx -y, uvx, dotnet, venv python, mcpRoot/exe) to the same contract.
        var (cmd, args) = config.RunMode switch
        {
            McpServerRunMode.Normal => BuildNormalArgs(config),
            McpServerRunMode.Npx    => BuildNpxArgs(config),
            McpServerRunMode.Uvx    => BuildUvxArgs(config),
            McpServerRunMode.Dotnet => BuildDotnetArgs(config, mcpRoot),
            McpServerRunMode.Pip    => BuildPipArgs(config, mcpRoot),
            McpServerRunMode.Exe    => BuildExeArgs(config, mcpRoot),
            _                       => BuildNpmArgs(config, mcpRoot),
        };

        var stdioOptions = new StdioClientTransportOptions
        {
            Name = config.Name,
            Command = cmd,
            Arguments = [.. args],
        };

        var j = ParseOptions(config.Options);
        EnsureKnownKeys(j, StdioOptionKeys, config.Name);
        if (TryGetOption(j, "env", out var env))
            stdioOptions.EnvironmentVariables = ReadStringMap(env, "env");
        if (TryGetOption(j, "workingDirectory", out var wd))
            stdioOptions.WorkingDirectory = (wd as VeloxJsonScalar)?.AsString();

        return stdioOptions;
    }

    /// <summary>
    /// Builds an HTTP (Streamable HTTP, SSE fallback) client transport for a remote
    /// <see cref="McpServerRunMode.Http"/> server. The 2-arg transport constructor owns its own
    /// <see cref="HttpClient"/>; extra headers come from <see cref="HttpClientTransportOptions.AdditionalHeaders"/>.
    /// </summary>
    internal HttpClientTransport CreateHttpTransport(McpServerConfiguration config)
        => new(BuildHttpTransportOptions(config), null);

    /// <summary>
    /// Builds the <see cref="HttpClientTransportOptions"/> for a remote server: endpoint (structural),
    /// plus the flexible <see cref="McpServerConfiguration.Options"/> blob — known keys map to
    /// <c>headers</c> / <c>oauth</c> / <c>connectionTimeout</c> / <c>transportMode</c> / <c>ownsSession</c>;
    /// unknown keys are rejected.
    /// </summary>
    internal HttpClientTransportOptions BuildHttpTransportOptions(McpServerConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(config.Endpoint))
            throw new InvalidOperationException($"MCP Http run mode requires an Endpoint URL. Server '{config.Name}' has none.");

        var options = new HttpClientTransportOptions
        {
            Endpoint = new Uri(config.Endpoint),
            Name = config.Name,
        };

        var j = ParseOptions(config.Options);
        EnsureKnownKeys(j, HttpOptionKeys, config.Name);

        if (TryGetOption(j, "headers", out var headersToken))
            options.AdditionalHeaders = ReadHeaderMap(headersToken);

        if (TryGetOption(j, "oauth", out var oauthToken) && oauthToken is VeloxJsonObject o)
        {
            var redirectUri = (o["redirectUri"] as VeloxJsonScalar)?.AsString();
            options.OAuth = new ClientOAuthOptions
            {
                ClientId = (o["clientId"] as VeloxJsonScalar)?.AsString() ?? string.Empty,
                ClientSecret = (o["clientSecret"] as VeloxJsonScalar)?.AsString(),
                // RedirectUri is a `required` member of ClientOAuthOptions; fall back to a loopback default when the config omits it.
                RedirectUri = redirectUri is not null ? new Uri(redirectUri) : new Uri("http://localhost/oauth/callback"),
                Scopes = o["scopes"] is VeloxJsonArray scopes ? ReadStringArray(scopes) : null,
                // Set the callback handler, never the obsolete redirect delegate: the two are mutually
                // exclusive on ClientOAuthOptions, and only the former carries state/iss back to the SDK.
                AuthorizationCallbackHandler = _oauthAuthorizationRedirect is null
                    ? null
                    : BuildAuthorizationCallbackHandler(_oauthAuthorizationRedirect),
            };
        }

        // Connection timeout: Options.connectionTimeout takes priority, otherwise the scope-wide SetConnectionTimeout.
        if (TryGetOption(j, "connectionTimeout", out var ct))
            options.ConnectionTimeout = ParseTimeSpan(ct);
        else if (ConnectionTimeout is { } globalTimeout)
            options.ConnectionTimeout = globalTimeout;
        if (TryGetOption(j, "transportMode", out var tm)
            && Enum.TryParse<HttpTransportMode>((tm as VeloxJsonScalar)?.AsString(), ignoreCase: true, out var mode))
            options.TransportMode = mode;
        if (TryGetOption(j, "ownsSession", out var os))
            options.OwnsSession = os is VeloxJsonScalar ownsSession && ownsSession.AsBoolean();

        return options;
    }

    // ── McpServerConfiguration.Options (anonymous-object JSON blob) ────────

    private static readonly string[] HttpOptionKeys = ["headers", "oauth", "connectionTimeout", "transportMode", "ownsSession"];
    private static readonly string[] StdioOptionKeys = ["env", "workingDirectory"];

    // 把 Options 的键值对读成树；null 返回空对象。
    private static VeloxJsonObject ParseOptions(IReadOnlyDictionary<string, object?>? options)
    {
        if (options is null) return new VeloxJsonObject();

        return (VeloxJsonObject)VeloxJsonValue.From(options);
    }

    private static bool TryGetOption(VeloxJsonObject j, string key, out VeloxJsonValue token)
    {
        foreach (var member in j)
        {
            // 键名大小写不敏感：Options 是手工写的配置，大小写不该成为陷阱。
            if (string.Equals(member.Key, key, StringComparison.OrdinalIgnoreCase) && !member.Value.IsNull)
            {
                token = member.Value;
                return true;
            }
        }
        token = VeloxJsonValue.Null;
        return false;
    }

    private static void EnsureKnownKeys(VeloxJsonObject j, IEnumerable<string> allowed, string serverName)
    {
        var unknown = j.Names
            .Where(n => !allowed.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (unknown.Count > 0)
            throw new InvalidOperationException(
                $"MCP server '{serverName}' has unknown Options key(s): {string.Join(", ", unknown)}. Allowed: {string.Join(", ", allowed)}.");
    }

    private static TimeSpan ParseTimeSpan(VeloxJsonValue token)
    {
        if (token is VeloxJsonScalar number && number.IsNumber)
            return TimeSpan.FromSeconds(double.Parse(number.AsString()!, System.Globalization.CultureInfo.InvariantCulture));
        var s = (token as VeloxJsonScalar)?.AsString();
        if (s is not null && TimeSpan.TryParse(s, out var ts))
            return ts;
        throw new InvalidOperationException($"Invalid connectionTimeout value: {token.ToJson()}.");
    }

    // 把配置里的一层对象读成字符串映射，env 的值允许为 null。
    private static Dictionary<string, string?> ReadStringMap(VeloxJsonValue value, string option)
    {
        if (value is not VeloxJsonObject obj)
            throw new InvalidOperationException($"MCP Options '{option}' must be an object.");

        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var member in obj)
            map[member.Key] = (member.Value as VeloxJsonScalar)?.AsString();
        return map;
    }

    // headers 的值按非空字符串读。
    private static Dictionary<string, string> ReadHeaderMap(VeloxJsonValue value)
    {
        if (value is not VeloxJsonObject obj)
            throw new InvalidOperationException("MCP Options 'headers' must be an object.");

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in obj)
            map[member.Key] = (member.Value as VeloxJsonScalar)?.AsString() ?? string.Empty;
        return map;
    }

    // 把配置里的字符串数组读成 string[]。
    private static string[] ReadStringArray(VeloxJsonArray array)
        => [.. array.Select(item => (item as VeloxJsonScalar)?.AsString() ?? string.Empty)];

    /// <summary>Per-server connection timeout: Options.connectionTimeout (seconds or a TimeSpan string) overrides the global value.</summary>
    internal TimeSpan? GetEffectiveConnectionTimeout(McpServerConfiguration config)
    {
        var j = ParseOptions(config.Options);
        return TryGetOption(j, "connectionTimeout", out var ct) ? ParseTimeSpan(ct) : ConnectionTimeout;
    }

    // ── npm: npm install + node ────────────────────────────────────────────

    private static (string cmd, List<string> args) BuildNpmArgs(
        McpServerConfiguration config, string mcpRoot)
    {
        var pkgDir = Path.Combine(mcpRoot, "node", config.Package);
        var npmName = config.Package;
        var entry = npmName;
        var pkgJson = Path.Combine(pkgDir, "node_modules", npmName, "package.json");
        if (File.Exists(pkgJson))
        {
            var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(pkgJson));
            entry = doc.RootElement.TryGetProperty("main", out var main)
                ? main.GetString()
                : (doc.RootElement.TryGetProperty("bin", out var bin)
                    ? (bin.ValueKind == System.Text.Json.JsonValueKind.String
                        ? bin.GetString()
                        : bin.EnumerateObject().First().Value.GetString())
                    : null);
        }

        if (string.IsNullOrWhiteSpace(entry))
            throw new FileNotFoundException(
                "MCP server entry not found. Ensure package.json has 'main' or 'bin' field. Package dir: " + pkgDir);

        var serverJs = Path.Combine(pkgDir, "node_modules", npmName, entry);
        if (!File.Exists(serverJs))
            throw new FileNotFoundException(
                "MCP server entry not found: " + serverJs +
                ". Run npm install first in: " + pkgDir);

        return ("node", BuildArgs(serverJs, config.Arguments));
    }

    // ── Node.js: npx ───────────────────────────────────────────────────────

    // ── Generic command: the raw form the other local modes wrap ─────────────

    private static (string cmd, List<string> args) BuildNormalArgs(
        McpServerConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(config.Package))
            throw new InvalidOperationException(
                $"MCP server '{config.Name}' uses Normal mode but has no command in Package.");

        return (config.Package, config.Arguments?.ToList() ?? []);
    }

    // ── Node: npx ──────────────────────────────────────────────────────────

    private static (string cmd, List<string> args) BuildNpxArgs(
        McpServerConfiguration config)
        => ("npx", BuildArgs("-y", config.Package, config.Arguments));

    // ── Python: uvx ────────────────────────────────────────────────────────

    private static (string cmd, List<string> args) BuildUvxArgs(
        McpServerConfiguration config)
        => ("uvx", BuildArgs(config.Package, config.Arguments));

    // ── .NET: dotnet ───────────────────────────────────────────────────────

    private static (string cmd, List<string> args) BuildDotnetArgs(
        McpServerConfiguration config, string mcpRoot)
    {
        var dllPath = Path.Combine(mcpRoot, "dotnet", config.Package);

        if (!File.Exists(dllPath))
            throw new FileNotFoundException(
                "MCP server DLL not found: " + dllPath +
                ". Publish the project to: " + Path.GetDirectoryName(dllPath));

        return ("dotnet", BuildArgs(dllPath, config.Arguments));
    }

    // ── Any executable: direct execution ──────────────────────────────────

    private static (string cmd, List<string> args) BuildExeArgs(
        McpServerConfiguration config, string mcpRoot)
    {
        var exePath = Path.Combine(mcpRoot, "exe", config.Package);

        if (!File.Exists(exePath))
            throw new FileNotFoundException(
                "Executable not found: " + exePath +
                ". Place it under: " + Path.GetDirectoryName(exePath));

        // Command is the executable path itself; no interpreter prefix
        return (exePath, config.Arguments?.ToList() ?? []);
    }

    // ── Python: pip + venv ─────────────────────────────────────────────────

    private static (string cmd, List<string> args) BuildPipArgs(
        McpServerConfiguration config, string mcpRoot)
    {
        var venvDir = Path.Combine(mcpRoot, "py", "venvs", config.Package);
        var pythonExe = GetVenvPythonExe(venvDir);
        var module = config.Package.Replace("-", "_");

        return (pythonExe, BuildArgs("-m", module, config.Arguments));
    }

    // ── Args helper ────────────────────────────────────────────────────────

    /// <summary>Returns the Python executable path inside a venv, cross-platform.</summary>
    private static string GetVenvPythonExe(string venvDir)
        => Path.Combine(venvDir, RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? Path.Combine("Scripts", "python.exe")
            : Path.Combine("bin", "python"));

    private static List<string> BuildArgs(string first, params string?[]? rest)
    {
        var list = new List<string> { first };
        if (rest is not null)
            foreach (var r in rest)
                if (r is not null) list.Add(r);
        return list;
    }

    private static List<string> BuildArgs(string first, string second, string[]? rest)
    {
        var list = new List<string> { first, second };
        if (rest is not null)
            list.AddRange(rest);
        return list;
    }
}
