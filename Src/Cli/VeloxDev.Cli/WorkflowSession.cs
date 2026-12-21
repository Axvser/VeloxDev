using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;
using VeloxDev.AI;
using VeloxDev.Cli.Protocol;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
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
    /// <c>MarkDirty</c> and <c>Locate*</c> exist for a GUI host; the interaction and self-permission tools
    /// need a human dialog; and <c>ResetToolCallLimit</c> guards a budget the CLI never sets.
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
        "RestrictPermissions",
        "RestorePermissions",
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
        string? workspace,
        bool runCsv,
        TextWriterLogWriter? ownedLogWriter,
        CliPluginHost? pluginHost,
        IReadOnlyList<string> allowedCommands)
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
        Workspace = workspace;
        RunCsvEnabled = runCsv;
        _ownedLogWriter = ownedLogWriter;
        _pluginHost = pluginHost;
        _allowedCommands = allowedCommands;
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

    /// <summary>The optional path sandbox every read/write is checked against.</summary>
    public string? Workspace { get; }

    /// <summary>Whether every execution result also gets a CSV log under the task directory.</summary>
    public bool RunCsvEnabled { get; }

    /// <summary>Component commands the generic command tools may invoke.</summary>
    public IReadOnlyList<string> AllowedCommands => _allowedCommands;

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
            rootType = Scope.Tree.GetType().FullName,
            executionMode = ExecutionMode,
            serviceRoot = _pluginHost?.RootAttached ?? false,
            pluginRootAttached = _pluginHost?.RootAttached ?? false,
            pluginCapabilities = _pluginHost?.Capabilities.ToString(),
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
                version = plugin.Version,
                protocolVersion = plugin.ProtocolVersion,
                requires = plugin.Requires.ToString(),
                order = plugin.Order,
                dependsOn = plugin.DependsOn,
                initialized = plugin.Initialized,
                services = plugin.Services.Select(service => new
                {
                    scope = service.Scope,
                    lifetime = service.Lifetime,
                    serviceType = service.ServiceType,
                }),
                diagnostics = plugin.Diagnostics.Select(diagnostic => new
                {
                    code = diagnostic.Code,
                    severity = diagnostic.Severity.ToString(),
                    message = diagnostic.Message,
                    data = diagnostic.Data,
                }),
                warnings = plugin.Warnings,
            })];

    private List<string> AllPluginWarnings()
    {
        var warnings = new List<string>(Plugins.Warnings);
        if (_pluginHost is not null) warnings.AddRange(_pluginHost.Warnings);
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
        bool ownsLogWriter = false,
        ICliTaskContext? taskContext = null)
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

        var capabilities = CliHostCapabilities.None;
        if (taskContext is not null) capabilities |= CliHostCapabilities.TaskMode;
        if (execution) capabilities |= CliHostCapabilities.Execution;
        if (allowedCommands.Length > 0) capabilities |= CliHostCapabilities.Commands;
        if (options.ReadOnly) capabilities |= CliHostCapabilities.ReadOnly;

        // The plugin provider is built before deserialization; the tree binds right after it. Nodes created during
        // deserialization re-resolve their locator when the tree's graph scope appears.
        CliPluginHost? pluginHost = null;
        try
        {
            pluginHost = CliPluginHost.Create(
                plugins.LoadedAssemblies, archive.Path, workspace, execution, capabilities, taskContext);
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

        if (pluginHost.Services is { } services)
            tree.Services(services);

        try
        {
            var scope = new WorkflowAgentScope(tree);
            if (execution) scope.Config.AllowNodeExecution = true;
            if (allowedCommands.Length > 0) scope.Config.SetAllowedGenericCommands(allowedCommands);

            // Loaded assemblies register their [AgentContext] types in their module initializers; this copies them
            scope.SetAutoDiscovery(AgentLanguages.English);

            // Every compiled run gets the same host policy object; the agent can change its target between runs.
            var redirect = new RedirectPolicy(() => scope.Tree);
            scope.SetSessionConfiguration(context =>
            {
                context.HostRedirect = redirect.Resolve;
                // 不要用树的 graph scope 覆盖 context.Services：WorkflowRunContext.Create 已经建好以 graph
                // 为父的 run scope，覆盖它会让节点级 GetService 看不到 RuntimeServices，且 run 释放时会把
                // graph scope 一并销毁。运行期间需要 graph/application 服务时，沿 run scope 的父链即可取到。
            });
            if (redirectOnError is { } redirectIndex) redirect.Set(redirectIndex);

            if (logWriter is not null)
                scope.SetLogWriter(logWriter);

            string? checkpointFile = null;
            if (!string.IsNullOrWhiteSpace(options.CheckpointFile))
            {
                checkpointFile = System.IO.Path.GetFullPath(options.CheckpointFile);
                var directory = System.IO.Path.GetDirectoryName(checkpointFile);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                scope.SetCheckpointStore(new FileCheckpointStore(checkpointFile));
            }

            return new WorkflowSession(
                archive.Path, archive.ManifestPath, checkpointFile, logFile ?? logWriter?.Path, scope, plugins, redirect,
                execution, inProcess, workspace, !options.NoRunCsv, ownsLogWriter ? logWriter : null,
                pluginHost, allowedCommands);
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

    /// <summary>The tools this session exposes, annotated for the client's approval UI.</summary>
    public IReadOnlyList<McpServerTool> CreateMcpTools(WorkflowSessionHost host)
        => [.. CreateToolFunctions(host).Select(tool => McpServerTool.Create(
            new SessionBoundAIFunction(host, tool.Function, tool.PolicyReadOnly),
            new McpServerToolCreateOptions
            {
                ReadOnly = tool.ReadOnly,
                Destructive = tool.Destructive,
                OpenWorld = tool.OpenWorld,
            }))];

    /// <summary>The native tools this session exposes, before any MCP transport is involved.</summary>
    internal IReadOnlyList<ToolFunction> CreateToolFunctions(WorkflowSessionHost host)
    {
        var tools = new List<ToolFunction>();
        foreach (var (function, mutating, executable) in BuildExposedFunctions())
        {
            // The read-only profile uses the toolkit's categories, not a name list. Layout is excluded whole:
            // the category mixes preview (read) with apply (edit) and the CLI cannot see the per-tool category.
            var policyReadOnly = _readOnlyPolicyNames.Contains(function.Name);
            if (!host.Policy.IsAllowed(function.Name, policyReadOnly)) continue;

            tools.Add(new ToolFunction(
                function,
                ReadOnly: !mutating && !executable,
                Destructive: mutating || executable,
                OpenWorld: executable,
                PolicyReadOnly: policyReadOnly));
        }

        return tools;
    }

    /// <summary>Points the default save operation at the task's canonical archive instead of the runtime copy.</summary>
    internal void UseSaveTarget(string path) => ArchivePath = path;

    internal sealed record ToolFunction(
        AIFunction Function,
        bool ReadOnly,
        bool Destructive,
        bool OpenWorld,
        bool PolicyReadOnly);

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
            : Scope.Tree.Serialize(SerializationOptions.Create().WithIndented());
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

        // 归档级工具不在 CreateMcpTools 的会话工具面里；用同一份策略和反射目录补上。
        foreach (var (name, readOnly) in ToolRegistrar.Describe(typeof(ArchiveTools)))
        {
            if (host.Policy.IsAllowed(name, readOnly)) tools.Add(name);
        }

        if (ExecutionEnabled)
        {
            // RedirectTools 由 TaskToolCatalog 直接注册；漏掉它们会让 GetCapabilities 比客户端实际看到的少两个。
            foreach (var (name, _) in ToolRegistrar.Describe(typeof(RedirectTools), _ => false))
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
            rootType = Scope.Tree.GetType().FullName,
            nodeCount = Scope.Tree.Nodes.Count,
            linkCount = Scope.Tree.Links.Count,
            executionEnabled = ExecutionEnabled,
            executionMode = ExecutionMode,
            inProcessExecution = InProcessExecution,
            runtimeIdScope = "worker",
            maxToolResultChars = Scope.MaxToolResultChars,
            workspace = Workspace,
            assemblyCopy = Plugins.CopyAssemblies,
            assemblyStaging = Plugins.StagingDirectory,
            taskDirectory = TaskDirectory,
            runLogDirectory = RunLogDirectory,
            runCsv = RunCsvEnabled,
            serviceRoot = _pluginHost?.RootAttached ?? false,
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
            rootType = Scope.Tree.GetType().FullName,
            runtimeIdScope = "worker",
            idStability = "stable for the worker lifetime",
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
            serviceRoot = _pluginHost?.RootAttached ?? false,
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
