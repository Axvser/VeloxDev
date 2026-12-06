using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;
using VeloxDev.AI;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Cli;

/// <summary>
/// One loaded archive and the native surface that operates it.
/// <para>
/// The scope and its toolkit are the same objects an embedded host uses. The MCP server adds a transport, not a
/// second implementation: every tool the client sees is the library's own <see cref="AIFunction"/>, wrapped with
/// the same tool wrapper, permission gate and argument validation as an in-process Agent.
/// </para>
/// </summary>
internal sealed class WorkflowSession : IAsyncDisposable
{
    /// <summary>
    /// Tools the CLI deliberately does not expose.
    /// <para>
    /// <c>LoadWorkflow</c> would replace the tree behind the state tracker the toolkit already built;
    /// <c>MarkDirty</c> and <c>Locate*</c> exist for a GUI host; the interaction and plan tools need a human
    /// dialog; and <c>ResetToolCallLimit</c> guards a budget the CLI never sets.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "LoadWorkflow",
        "MarkDirty",
        "ResetToolCallLimit",
        "LocateNode",
        "LocateSlot",
        "LocateLink",
        "RequestSelection",
        "RequestConfirmation",
        "EnterPlanMode",
        "ExitPlanMode",
    };

    private const WorkflowToolCategory BaseCategories =
        WorkflowToolCategory.Query
        | WorkflowToolCategory.Mutation
        | WorkflowToolCategory.Graph
        | WorkflowToolCategory.Layout
        | WorkflowToolCategory.Analytics
        | WorkflowToolCategory.State;

    private readonly TextWriterLogWriter? _ownedLogWriter;
    private readonly Dictionary<string, AIFunction> _tools;
    private readonly HashSet<string> _readOnlyPolicyNames;
    private readonly CliPluginHost? _pluginHost;
    private readonly IReadOnlyList<string> _allowedCommands;
    private readonly List<string> _latePluginWarnings = [];

    private WorkflowSession(
        string archivePath,
        string? manifestPath,
        string? checkpointFile,
        string? logFile,
        WorkflowAgentScope scope,
        PluginLoader plugins,
        RedirectPolicy redirect,
        bool executionEnabled,
        bool inProcessExecution,
        int workerKillGraceMs,
        string? workspace,
        bool singleArchive,
        bool runCsv,
        int? workerMaxMemoryMb,
        TextWriterLogWriter? ownedLogWriter,
        CliPluginHost? pluginHost,
        IReadOnlyList<string> allowedCommands,
        IReadOnlyList<string> configFiles,
        ProjectConfigState projectConfig)
    {
        ArchivePath = archivePath;
        ManifestPath = manifestPath;
        CheckpointFile = checkpointFile;
        LogFile = logFile;
        Scope = scope;
        Toolkit = scope.CreateToolkit();
        Plugins = plugins;
        Redirect = redirect;
        ExecutionEnabled = executionEnabled;
        InProcessExecution = inProcessExecution;
        WorkerKillGraceMs = workerKillGraceMs;
        Workspace = workspace;
        SingleArchive = singleArchive;
        RunCsvEnabled = runCsv;
        WorkerMaxMemoryMb = workerMaxMemoryMb;
        _ownedLogWriter = ownedLogWriter;
        _pluginHost = pluginHost;
        _allowedCommands = allowedCommands;
        ConfigFiles = configFiles;
        ProjectConfig = projectConfig;
        _tools = BuildExposedFunctions().ToDictionary(
            t => t.Function.Name, t => t.Function, StringComparer.OrdinalIgnoreCase);
        _readOnlyPolicyNames = BuildReadOnlyPolicyNames();
    }

    public string ArchivePath { get; private set; }

    public string? ManifestPath { get; }

    public WorkflowAgentScope Scope { get; }

    public WorkflowAgentToolkit Toolkit { get; }

    public PluginLoader Plugins { get; }

    /// <summary>The host-level redirect fallback every run session reads.</summary>
    public RedirectPolicy Redirect { get; }

    /// <summary>Where checkpoints go, or <c>null</c> for the scope's in-memory store.</summary>
    public string? CheckpointFile { get; }

    /// <summary>Where the run log is appended, or <c>null</c> when the host did not ask for a file.</summary>
    public string? LogFile { get; }

    public bool ExecutionEnabled { get; }

    /// <summary>
    /// Whether node code runs in this process. The default is a worker; <c>--in-process-execution</c> keeps the
    /// toolkit's handle-based execution tools but gives up crash isolation.
    /// </summary>
    public bool InProcessExecution { get; }

    /// <summary>How long the server waits past a worker's timeout before killing it.</summary>
    public int WorkerKillGraceMs { get; }

    /// <summary>The optional path sandbox every read/write is checked against.</summary>
    public string? Workspace { get; }

    /// <summary>
    /// When true the process serves exactly one document: <c>LoadArchive</c> is refused, so runtime IDs stay
    /// valid for the whole process lifetime.
    /// </summary>
    public bool SingleArchive { get; }

    /// <summary>Whether every execution result also gets a CSV log under the task directory.</summary>
    public bool RunCsvEnabled { get; }

    /// <summary>The worker heap limit in MiB, or <c>null</c> for the runtime default.</summary>
    public int? WorkerMaxMemoryMb { get; }

    /// <summary>Component commands the generic command tools may invoke.</summary>
    public IReadOnlyList<string> AllowedCommands => _allowedCommands;

    // 启动时实际读入的配置文件，按优先级从低到高。只报路径，供诊断定位「哪个文件生效了」。
    public IReadOnlyList<string> ConfigFiles { get; }

    // 自动发现的项目配置的信任状态，以及未信任时被忽略的危险键。
    public ProjectConfigState ProjectConfig { get; }

    // 诊断只报文件、信任状态与被拒绝的键名，不回显配置值（其中可能有 token 或路径）。
    private object? DescribeProjectConfig()
        => ProjectConfig.File is null
            ? null
            : new
            {
                file = ProjectConfig.File,
                trusted = ProjectConfig.Trusted,
                ignoredKeys = ProjectConfig.IgnoredKeys,
            };

    /// <summary>The plugins discovered from the assemblies this session loaded.</summary>
    internal CliPluginHost? PluginHost => _pluginHost;

    /// <summary>The per-process task directory, or <c>null</c> before a dependency or run log created it.</summary>
    public string? TaskDirectory => Plugins.TaskDirectory;

    /// <summary>The directory execution CSVs go to, or <c>null</c> before the task directory exists.</summary>
    public string? RunLogDirectory => Plugins.TaskDirectory is { } directory
        ? Path.Combine(directory, "runs")
        : null;

    /// <summary>What the MCP surface does about execution.</summary>
    public string ExecutionMode => !ExecutionEnabled
        ? "disabled"
        : InProcessExecution ? "in-process" : "isolated";

    /// <summary>Host wiring behind the tool surface: plugins, their services, and each node's helper type.</summary>
    public string DescribeHost()
    {
        var nodes = new List<object>();
        for (var index = 0; index < Scope.Tree.Nodes.Count; index++)
        {
            var node = Scope.Tree.Nodes[index];
            nodes.Add(new
            {
                index,
                type = node.GetType().FullName,
                helper = node.GetHelper().GetType().FullName,
            });
        }

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            archive = ArchivePath,
            configFiles = ConfigFiles,
            projectConfig = DescribeProjectConfig(),
            configWarnings = ProjectConfig.Warnings,
            rootType = Scope.Tree.GetType().FullName,
            executionMode = ExecutionMode,
            serviceRoot = WorkflowServices.Root is not null,
            // 插件是否把某个 root attach 上来；serviceRoot 看的是进程级 facade，可能属于别的宿主。
            pluginRootAttached = _pluginHost?.RootAttached ?? false,
            // 只报路径与保留数，不建目录：诊断是只读调用，不该在磁盘上留下副作用。
            stateDirectory = WorkerStatePaths.ResolveDirectory(Workspace),
            stateRetention = WorkerStatePaths.RetainedStateFiles,
            allowedCommands = _allowedCommands,
            pluginTrust = PluginTrust(),
            plugins = DescribePlugins(),
            pluginWarnings = AllPluginWarnings(),
            nodes,
        });
    }

    // 诊断只报当前生效的策略形态，不回显证书内容。
    private PluginTrustDescription PluginTrust()
        => Plugins.TrustPolicy?.Describe() ?? PluginTrustDescription.None;

    private object[] DescribePlugins()
        => _pluginHost is null
            ? []
            : [.. _pluginHost.Plugins.Select(plugin => new
            {
                name = plugin.Name,
                type = plugin.Type,
                assembly = plugin.Assembly,
                initialized = plugin.Initialized,
                services = plugin.Services.Select(service => new
                {
                    scope = service.Scope,
                    lifetime = service.Lifetime,
                    serviceType = service.ServiceType,
                }),
                warnings = plugin.Warnings,
            })];

    private List<string> AllPluginWarnings()
    {
        var warnings = new List<string>(Plugins.Warnings);
        if (_pluginHost is not null) warnings.AddRange(_pluginHost.Warnings);
        warnings.AddRange(_latePluginWarnings);
        return warnings;
    }

    /// <summary>Single-session convenience entry used by <c>run</c> and by tests.</summary>
    public static WorkflowSession Create(CliOptions options, bool forceExecution = false)
    {
        var workspace = WorkspaceRule.Normalize(options.Workspace);
        if (!options.HostTransientArchive)
            WorkspaceRule.Ensure(workspace, options.Archive, "Archive");
        WorkspaceRule.Ensure(workspace, options.Manifest, "Manifest");
        WorkspaceRule.Ensure(workspace, options.CheckpointFile, "Checkpoint file");
        WorkspaceRule.Ensure(workspace, options.LogFile, "Log file");
        foreach (var assembly in options.Assemblies)
            WorkspaceRule.Ensure(workspace, assembly, "Dependency assembly");

        var plugins = new PluginLoader();
        plugins.StrictVersions = options.StrictPluginVersions;
        plugins.CopyAssemblies = !options.NoAssemblyCopy;
        string? logFile = null;
        TextWriterLogWriter? logWriter = null;
        if (!string.IsNullOrWhiteSpace(options.LogFile))
        {
            logFile = Path.GetFullPath(options.LogFile);
            var directory = Path.GetDirectoryName(logFile);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            // A worker opens the same file itself; opening it here would take a writer share the child cannot get.
            if (forceExecution || options.InProcessExecution)
                logWriter = TextWriterLogWriter.For(logFile);
        }

        var request = new ArchiveRequest(options.Archive!, options.Manifest, options.Assemblies, options.RootType);
        return Create(
            options, request, plugins, logWriter, logFile, options.RedirectOnError,
            executionEnabled: forceExecution ? true : null,
            inProcessExecution: forceExecution ? true : null,
            ownsLogWriter: logWriter is not null);
    }

    /// <summary>
    /// Builds a session over one archive. Assemblies are loaded into the caller's shared loader, and the log writer
    /// is owned by the caller unless <paramref name="ownsLogWriter"/> says otherwise — that is what lets the MCP
    /// host keep one log file across archive reloads.
    /// </summary>
    internal static WorkflowSession Create(
        CliOptions options,
        ArchiveRequest request,
        PluginLoader plugins,
        TextWriterLogWriter? logWriter,
        string? logFile,
        int? redirectOnError,
        bool? executionEnabled = null,
        bool? inProcessExecution = null,
        bool ownsLogWriter = false)
    {
        var workspace = WorkspaceRule.Normalize(options.Workspace);
        // The worker's snapshot is written by the parent under the process temp root; it is host-owned, not a
        // user path, so it is exempt from --workspace. Every user-supplied path below still is not.
        if (!options.HostTransientArchive)
            WorkspaceRule.Ensure(workspace, request.Path, "Archive");
        WorkspaceRule.Ensure(workspace, request.Manifest, "Manifest");
        WorkspaceRule.Ensure(workspace, options.CheckpointFile, "Checkpoint file");
        WorkspaceRule.Ensure(workspace, logFile, "Log file");

        // 宿主输入，只建一次：同一进程内的换档复用同一个策略；清单永远不是信任根。
        plugins.TrustPolicy ??= PluginTrustPolicy.Create(
            options.PluginAllowlist, options.PluginSigners, workspace);

        var archive = WorkflowArchive.Load(request.Path, request.Manifest);

        if (archive.Packages.Count > 0)
        {
            if (options.Restore)
            {
                var sources = options.RestoreSources.Count > 0
                    ? options.RestoreSources
                    : ["https://api.nuget.org/v3/index.json"];
                var restored = NuGetDependencyRestorer.Restore(
                    archive.Packages, plugins.EnsureTaskDirectory(), sources,
                    TimeSpan.FromMinutes(2), options.VerifyPackageSignatures, CancellationToken.None);
                foreach (var assembly in restored)
                    plugins.Load(assembly);
            }
            else
            {
                CliLog.Warn(
                    "restore.not-requested",
                    "the manifest declares NuGet packages; pass --restore to fetch them explicitly.");
            }
        }

        foreach (var assembly in archive.Assemblies)
        {
            WorkspaceRule.Ensure(workspace, assembly, "Dependency assembly");
            plugins.Load(assembly);
        }
        foreach (var assembly in request.Assemblies ?? [])
        {
            WorkspaceRule.Ensure(workspace, assembly, "Dependency assembly");
            plugins.Load(assembly);
        }

        var execution = executionEnabled ?? (options.AllowExecution || archive.ManifestAllowsExecution);
        var inProcess = inProcessExecution ?? options.InProcessExecution;
        var allowedCommands = options.AllowedCommands
            .Concat(archive.ManifestAllowedCommands)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var rootType = ResolveRootType(request.RootType ?? archive.ManifestRootType);

        // The plugin root must exist before deserialization: a node constructor installs its
        // ContainerNodeHelper immediately, and the locator has to be resolvable at that moment.
        CliPluginHost? pluginHost = null;
        try
        {
            pluginHost = CliPluginHost.Create(plugins.LoadedAssemblies, archive.Path, workspace, execution);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"The CLI plugin host could not be created: {ex.Message}", ex);
        }

        ITreeComponent tree;
        try
        {
            tree = VeloxJsonSerializer.Deserialize(archive.Json, rootType) as ITreeComponent
                ?? throw new InvalidDataException(
                    $"The document did not deserialize to a tree of type '{rootType.FullName}'.");
        }
        catch (Exception ex)
        {
            pluginHost.Dispose();
            throw new InvalidDataException(
                $"The workflow archive could not be read: {archive.Path}. If the document names a component type, " +
                $"load the assembly that declares it with --assembly (or list it in the archive manifest). Cause: {ex.Message}",
                ex);
        }

        try
        {
            var scope = new WorkflowAgentScope(tree);
            if (execution) scope.WithAllowNodeExecution(true);
            if (allowedCommands.Length > 0) scope.WithAllowedGenericCommands(allowedCommands);

            // Loaded assemblies register their [AgentContext] types in their module initializers; this copies them
            // into the prompt-facing customer sets. It is idempotent, so LoadAssemblies can call it again later.
            scope.WithAutoDiscovery(AgentLanguages.English);

            // Every compiled run gets the same host policy object; the agent can change its target between runs.
            var redirect = new RedirectPolicy(() => scope.Tree);
            scope.WithSessionConfiguration(context =>
            {
                context.HostRedirect = redirect.Resolve;
                // The attached root is the run's service view. A host configuration set later still wins because
                // NewSession invokes this callback after its own defaults.
                if (WorkflowServices.Root is { } root) context.Services = root;
            });
            if (redirectOnError is { } redirectIndex) redirect.Set(redirectIndex);

            if (logWriter is not null)
                scope.WithLogWriter(logWriter);

            string? checkpointFile = null;
            if (!string.IsNullOrWhiteSpace(options.CheckpointFile))
            {
                checkpointFile = System.IO.Path.GetFullPath(options.CheckpointFile);
                var directory = System.IO.Path.GetDirectoryName(checkpointFile);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                scope.WithCheckpointStore(new FileCheckpointStore(checkpointFile));
            }

            return new WorkflowSession(
                archive.Path, archive.ManifestPath, checkpointFile, logFile ?? logWriter?.Path, scope, plugins, redirect,
                execution, inProcess, options.WorkerKillGraceMs, workspace, options.SingleArchive,
                !options.NoRunCsv, options.WorkerMaxMemoryMb, ownsLogWriter ? logWriter : null,
                pluginHost, allowedCommands, options.ConfigFiles, options.ProjectConfig);
        }
        catch
        {
            // 树已经建好，后续装配失败时先关树：否则节点 helper 的 root 订阅与 tick 注册会留在进程里。
            // 关闭失败不能盖掉真正的异常。
            try { DisposeTreeAsync(tree).AsTask().GetAwaiter().GetResult(); }
            catch { /* the original failure is the one to report */ }
            pluginHost.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The tools this archive exposes over MCP, annotated for the client's approval UI.
    /// <para>
    /// Each tool is a stable proxy bound to <paramref name="host"/>, not to this session's toolkit. That is what
    /// makes <c>LoadArchive</c> possible without re-registering tools: the proxy resolves the current session at
    /// call time, while the name, description and schema come from this (the startup) session.
    /// </para>
    /// </summary>
    public IReadOnlyList<McpServerTool> CreateMcpTools(WorkflowSessionHost host)
    {
        var tools = new List<McpServerTool>();
        foreach (var (function, mutating, executable) in BuildExposedFunctions())
        {
            // The read-only profile uses the toolkit's categories, not a name list. Layout is excluded whole:
            // the category mixes preview (read) with apply (edit) and the CLI cannot see the per-tool category.
            var policyReadOnly = _readOnlyPolicyNames.Contains(function.Name);
            if (!host.Policy.IsAllowed(function.Name, policyReadOnly)) continue;

            tools.Add(McpServerTool.Create(new SessionBoundAIFunction(host, function, policyReadOnly), new McpServerToolCreateOptions
            {
                ReadOnly = !mutating && !executable,
                Destructive = mutating || executable,
                OpenWorld = executable,
            }));
        }

        return tools;
    }

    /// <summary>The exposed native tool with this name, or <c>null</c> when this session does not have it.</summary>
    internal AIFunction? FindTool(string name)
        => _tools.TryGetValue(name, out var tool) ? tool : null;

    // 批处理只允许图编辑与布局：归档工具会换会话，执行工具会起进程，查询工具没有写语义。
    internal bool IsBatchableTool(string name)
        => NamesOf(WorkflowToolCategory.Mutation).Contains(name)
           || NamesOf(WorkflowToolCategory.Layout).Contains(name);

    private static readonly HashSet<string> ExecutionResultToolNames = new(StringComparer.Ordinal)
    {
        "RunCompiledWorkflow",
        "GetNodeResult",
        "ContinueCompiledWorkflow",
    };

    // True for the execution tools whose result carries the run log.
    internal static bool IsExecutionResultTool(string name) => ExecutionResultToolNames.Contains(name);

    /// <summary>Writes the result's log/failures to a CSV and adds <c>csvFile</c>; best-effort.</summary>
    internal string AttachRunCsv(string tool, string json)
    {
        if (!RunCsvEnabled) return json;

        var path = RunLogCsv.TryWrite(Plugins.EnsureTaskDirectory(), tool, json);
        return path is null ? json : RunLogCsv.Attach(json, path);
    }

    internal ValueTask<object?> InvokeToolAsync(
        string name, AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var tool = FindTool(name)
            ?? throw new InvalidOperationException($"Tool '{name}' is not available in the current session.");
        return tool.InvokeAsync(arguments, cancellationToken);
    }

    private IEnumerable<(AIFunction Function, bool Mutating, bool Executable)> BuildExposedFunctions()
    {
        var categories = BaseCategories;
        if (ExecutionEnabled && InProcessExecution) categories |= WorkflowToolCategory.Execution;
        if (_allowedCommands.Count > 0) categories |= WorkflowToolCategory.Command;

        var mutationNames = NamesOf(WorkflowToolCategory.Mutation);
        var executionNames = NamesOf(WorkflowToolCategory.Execution);
        // The command tools are Execute-class: they must not look read-only to the MCP metadata or --read-only.
        if (_allowedCommands.Count > 0) executionNames.UnionWith(NamesOf(WorkflowToolCategory.Command));

        // Without in-process runs there is no run registry to list or clear; the tools would always answer empty.
        var excluded = new HashSet<string>(Excluded, StringComparer.OrdinalIgnoreCase);
        if (!InProcessExecution)
        {
            excluded.Add("ListCompiledRuns");
            excluded.Add("ClearFinishedRuns");
        }

        foreach (var function in Toolkit.CreateTools(categories).OfType<AIFunction>())
        {
            if (excluded.Contains(function.Name)) continue;
            yield return (function, mutationNames.Contains(function.Name), executionNames.Contains(function.Name));
        }
    }

    /// <summary>Sets or clears the host-level redirect fallback. The index is validated against the live tree.</summary>
    public void SetRedirectOnError(int? nodeIndex) => Redirect.Set(nodeIndex);

    /// <summary>Loads additional dependency assemblies and refreshes the agent-visible type registry.</summary>
    public IReadOnlyList<string> LoadAssemblies(IEnumerable<string> paths)
    {
        var loaded = new List<string>();
        var assemblies = new List<Assembly>();
        foreach (var path in paths)
        {
            var full = System.IO.Path.GetFullPath(path);
            WorkspaceRule.Ensure(Workspace, full, "Dependency assembly");
            assemblies.Add(Plugins.Load(full));
            loaded.Add(full);
        }

        if (_pluginHost is not null)
        {
            _pluginHost.ReportLateAssemblies(assemblies);
        }
        else
        {
            foreach (var type in CliPluginHost.DiscoverPluginTypes(assemblies))
            {
                var warning =
                    $"Plugin '{type.FullName}' was loaded after the session started; restart the process to activate it.";
                if (!_latePluginWarnings.Contains(warning, StringComparer.Ordinal))
                    _latePluginWarnings.Add(warning);
            }
        }

        Scope.WithAutoDiscovery(AgentLanguages.English);
        return loaded;
    }

    // dryRun 只序列化并报告，不碰磁盘、不改 ArchivePath；backup 在替换前留一份 .bak；
    // compact 使用无空白格式，默认开启，避免每次保存都把 13 MB 的缩进文档写出去。
    public SaveArchiveResult SaveArchive(
        string? path = null,
        bool dryRun = false,
        bool backup = true,
        bool compact = true)
    {
        var target = string.IsNullOrWhiteSpace(path)
            ? ArchivePath
            : System.IO.Path.GetFullPath(path);

        WorkspaceRule.Ensure(Workspace, target, "Archive");
        var json = compact
            ? Scope.Tree.Serialize(SerializationOptions.Create().WithCompact())
            : Scope.Tree.Serialize();
        var bytes = System.Text.Encoding.UTF8.GetByteCount(json);
        var format = compact ? "compact" : "indented";

        if (dryRun)
        {
            return new SaveArchiveResult(
                target,
                bytes,
                format,
                null,
                ArchivePath,
                Scope.Tree.Nodes.Count,
                Scope.Tree.Links.Count);
        }

        var directory = System.IO.Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // 先把新文档写到临时文件，再备份旧文件，最后替换：任何一步失败都不会留下半份目标文件。
        var temp = target + ".tmp";
        File.WriteAllText(temp, json);

        string? backupPath = null;
        if (backup && File.Exists(target))
        {
            backupPath = target + ".bak";
            File.Copy(target, backupPath, overwrite: true);
        }

        File.Move(temp, target, overwrite: true);
        ArchivePath = target;
        return new SaveArchiveResult(
            target,
            bytes,
            format,
            backupPath,
            ArchivePath,
            Scope.Tree.Nodes.Count,
            Scope.Tree.Links.Count);
    }

    // 一次回答「这个进程现在能做什么」：工具面、执行模式、结果上限、兼容状态，省去逐个工具猜测。
    public string DescribeCapabilities(WorkflowSessionHost host)
    {
        var tools = new List<string>(CreateMcpTools(host).Select(tool => tool.ProtocolTool.Name));

        // 归档级工具与隔离执行工具由 McpHost 直接注册，不在 CreateMcpTools 的会话工具面里。用同一份策略和
        // 同一份反射目录补上，避免手写清单与 Registration 分叉；执行/句柄整组按非只读处理。
        foreach (var (name, readOnly) in ToolRegistrar.Describe(typeof(ArchiveTools)))
        {
            if (host.Policy.IsAllowed(name, readOnly)) tools.Add(name);
        }

        if (ExecutionEnabled)
        {
            // RedirectTools 在两种执行模式下都由 McpHost 直接注册；漏掉它们会让 GetCapabilities 比客户端实际看到的少两个。
            foreach (var (name, _) in ToolRegistrar.Describe(typeof(RedirectTools), _ => false))
            {
                if (host.Policy.IsAllowed(name, false)) tools.Add(name);
            }
        }

        if (ExecutionEnabled && !InProcessExecution)
        {
            foreach (var (name, _) in ToolRegistrar.Describe(typeof(ExecutionTools), _ => false))
            {
                if (host.Policy.IsAllowed(name, false)) tools.Add(name);
            }

            foreach (var (name, _) in ToolRegistrar.Describe(typeof(WorkerHandleTools), _ => false))
            {
                if (host.Policy.IsAllowed(name, false)) tools.Add(name);
            }
        }

        if (host.MetricsEnabled)
        {
            foreach (var (name, readOnly) in ToolRegistrar.Describe(typeof(MetricsTools)))
            {
                if (host.Policy.IsAllowed(name, readOnly)) tools.Add(name);
            }
        }

        var orderedTools = tools
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            archive = ArchivePath,
            configFiles = ConfigFiles,
            projectConfig = DescribeProjectConfig(),
            configWarnings = ProjectConfig.Warnings,
            rootType = Scope.Tree.GetType().FullName,
            nodeCount = Scope.Tree.Nodes.Count,
            linkCount = Scope.Tree.Links.Count,
            executionEnabled = ExecutionEnabled,
            executionMode = ExecutionMode,
            inProcessExecution = InProcessExecution,
            singleArchive = SingleArchive,
            runtimeIdScope = SingleArchive ? "process" : "loaded-graph",
            maxToolResultChars = Scope.MaxToolResultChars,
            workspace = Workspace,
            assemblyCopy = Plugins.CopyAssemblies,
            assemblyStaging = Plugins.StagingDirectory,
            taskDirectory = TaskDirectory,
            runLogDirectory = RunLogDirectory,
            runCsv = RunCsvEnabled,
            serviceRoot = WorkflowServices.Root is not null,
            allowedCommands = _allowedCommands,
            pluginTrust = PluginTrust(),
            plugins = DescribePlugins(),
            pluginWarnings = AllPluginWarnings(),
            compatibility = new
            {
                status = Plugins.Compatibility.Status,
                mismatchCount = Plugins.Compatibility.Mismatches.Count,
            },
            toolCount = orderedTools.Length,
            toolPolicy = host.Policy.Describe(),
            tools = orderedTools,
        });
    }

    /// <summary>The state a client needs before it starts editing.</summary>
    public string Describe()        => JsonSerializer.Serialize(new
        {
            status = "ok",
            archive = ArchivePath,
            manifest = ManifestPath,
            configFiles = ConfigFiles,
            projectConfig = DescribeProjectConfig(),
            configWarnings = ProjectConfig.Warnings,
            rootType = Scope.Tree.GetType().FullName,
            singleArchive = SingleArchive,
            runtimeIdScope = SingleArchive ? "process" : "loaded-graph",
            idStability = SingleArchive
                ? "stable for the process lifetime"
                : "stable until LoadArchive replaces the graph; start a new process to keep IDs",
            nodeCount = Scope.Tree.Nodes.Count,
            linkCount = Scope.Tree.Links.Count,
            executionEnabled = ExecutionEnabled,
            executionMode = ExecutionMode,
            redirectOnError = Redirect.NodeIndex,
            checkpointFile = CheckpointFile,
            logFile = LogFile,
            workspace = Workspace,
            assemblies = Plugins.LoadedPaths,
            assemblyCopy = Plugins.CopyAssemblies,
            assemblyStaging = Plugins.StagingDirectory,
            taskDirectory = TaskDirectory,
            runLogDirectory = RunLogDirectory,
            runCsv = RunCsvEnabled,
            serviceRoot = WorkflowServices.Root is not null,
            allowedCommands = _allowedCommands,
            pluginTrust = PluginTrust(),
            plugins = DescribePlugins(),
            pluginWarnings = AllPluginWarnings(),
            compatibility = new
            {
                status = Plugins.Compatibility.Status,
                mismatches = Plugins.Compatibility.Mismatches.Select(mismatch => new
                {
                    assembly = mismatch.Assembly,
                    reference = mismatch.Reference,
                    wanted = mismatch.Wanted?.ToString(),
                    loaded = mismatch.Loaded?.ToString(),
                    majorMismatch = mismatch.MajorMismatch,
                }),
            },
            // Two separate assemblies: the host bundles both, and a plugin may drift from either. The old
            // single coreVersion read the Extension assembly, which made a Core-only mismatch look fine.
            coreVersion = typeof(VeloxDev.WorkflowSystem.ITreeComponent).Assembly.GetName().Version?.ToString(),
            extensionVersion = typeof(WorkflowAgentScope).Assembly.GetName().Version?.ToString(),
        });

    /// <summary>The instructions the server sends during initialization.</summary>
    public string BuildInstructions()
    {
        var execution = !ExecutionEnabled
            ? "Node execution is disabled for this process. Inspect and edit the graph; run it with a process started with --allow-execution."
            : InProcessExecution
                ? "Node execution is enabled in-process: RunCompiledWorkflow, StartCompiledWorkflow, pause/resume/status and the node-level execution tools are available."
                : "Node execution is enabled in an isolated worker: RunCompiledWorkflow and GetNodeResult run in a child process; StartCompiledWorkflow / PauseCompiledRun / ResumeCompiledRun / StopCompiledRun / GetCompiledRunStatus / ListCompiledRuns are proxied to that worker. Use SetRedirectOnError to install a host-level fallback for nodes that do not implement IRedirectable.";

        return $"""
            You are operating the VeloxDev workflow currently loaded in this server.
            The graph is live in this process; do not edit the JSON file directly while this server is running.

            Orient with GetWorkflowSummary and ListNodes. Use ListCreatableTypes before CreateNode, and GetNodeDetail
            before changing a node you did not just create. Every structural edit goes through a component command, so
            Undo and Redo work exactly as they do in the editor.

            Save with SaveArchive when the graph should survive this process. LoadArchive switches to another
            document; unsaved edits to the current graph are discarded. Runtime IDs belong to the loaded graph:
            they stay valid while it lives, and with --single-archive LoadArchive is refused so they last for the
            process. {execution}

            Dependencies are copied to tasks/<taskId>_<timestamp>/ beside this executable before they are loaded,
            so the source project's build output stays unlocked. ArchiveInfo.assemblyStaging names that directory;
            --no-assembly-copy disables the copy. Execution results are also written as
            tasks/<taskId>_<timestamp>/runs/<timestamp>.csv; the result's csvFile names the file, and --no-run-csv
            disables it. Read ArchiveInfo or GetCapabilities for taskDirectory / runLogDirectory / runCsv.
            """;
    }

    /// <summary>
    /// The concrete tree type to read the document into. When nothing names one, the framework base is the
    /// contract the serializer was written against; a derived tree must be named by the manifest or the CLI.
    /// </summary>
    private static Type ResolveRootType(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return typeof(TreeDefaultViewModel);

        // The registry's names are the ones the document itself carries ("Full.Type.Name, Assembly"), so a
        // plugin type loaded a moment ago is found here before any reflection fallback.
        var type = VeloxJsonRegistry.TypeOf(name);

        if (type is null)
        {
            try { type = Type.GetType(name, throwOnError: false); }
            catch { /* a malformed name is reported below with the actionable message */ }
        }

        type ??= AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly =>
            {
                try { return assembly.GetType(name, throwOnError: false); }
                catch { return null; }
            })
            .FirstOrDefault(candidate => candidate is not null);

        if (type is null)
            throw new InvalidDataException(
                $"Root type '{name}' was not found. If it lives in a dependency, load that assembly with --assembly " +
                "or list it in the archive manifest.");

        if (!typeof(ITreeComponent).IsAssignableFrom(type))
            throw new InvalidDataException($"Root type '{name}' does not implement ITreeComponent.");

        return type;
    }

    private HashSet<string> NamesOf(WorkflowToolCategory category)
        => [.. Toolkit.CreateTools(category).Select(t => t.Name)];

    // 只读策略用类别推导：Query / Graph / Analytics / State 只读；Mutation 与 Execution 除外。
    // Layout 混合预览与应用，整类不纳入只读，宁可少给工具也不放行编辑。
    private HashSet<string> BuildReadOnlyPolicyNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in new[]
                 {
                     WorkflowToolCategory.Query, WorkflowToolCategory.Graph,
                     WorkflowToolCategory.Analytics, WorkflowToolCategory.State,
                 })
        {
            names.UnionWith(NamesOf(category));
        }

        names.ExceptWith(NamesOf(WorkflowToolCategory.Mutation));
        names.ExceptWith(NamesOf(WorkflowToolCategory.Execution));
        return names;
    }

    public async ValueTask DisposeAsync()
    {
        await Scope.DisposeAsync().ConfigureAwait(false);
        // Scope 只关 Agent 侧的连接；树本身要在这里关。关树会卸载组件 helper，释放它们对进程 root 的
        // 订阅与 tick 注册 —— 这是热重载后旧归档真正可回收的前提。
        await DisposeTreeAsync(Scope.Tree).ConfigureAwait(false);
        _pluginHost?.Dispose();
        _ownedLogWriter?.Dispose();
    }

    // 树不保证实现 IDisposable；按能力优先走异步释放，插件树（netstandard）通常只有同步版本。
    private static async ValueTask DisposeTreeAsync(ITreeComponent tree)
    {
        switch (tree)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }
}

// SaveArchive 的结果；dryRun 时 BackupPath 为 null，ArchivePathAfterSave 仍是旧路径。
internal sealed record SaveArchiveResult(
    string Path,
    int Bytes,
    string Format,
    string? BackupPath,
    string ArchivePathAfterSave,
    int NodeCount,
    int LinkCount);
