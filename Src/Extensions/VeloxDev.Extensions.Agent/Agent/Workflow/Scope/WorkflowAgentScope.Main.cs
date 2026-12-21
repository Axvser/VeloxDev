using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Compaction;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

public partial class WorkflowAgentScope(ITreeComponent tree) : IAgentToolCallNotifier, IAsyncDisposable
{
    /// <summary>The workflow tree this scope operates on.</summary>
    public ITreeComponent Tree { get; private set; } = tree;

    /// <summary>
    /// The cap on a single tool result's text, in characters, from <see cref="Config"/>.
    /// </summary>
    public int MaxToolResultChars => Config.MaxToolResultChars;

    /// <summary>
    /// The directory the file-backed workflow tools operate under, or <see langword="null"/> when those tools
    /// are not registered. Set with <see cref="SetWorkflowDirectory"/>.
    /// </summary>
    public string? WorkflowDirectory { get; private set; }

    /// <summary>
    /// The host-owned artifact sink used by <c>SaveArtifact</c>, or <see langword="null"/> when artifact output
    /// is not configured. Set with <see cref="SetArtifactSink"/> or <see cref="SetArtifactDirectory"/>.
    /// </summary>
    public IAgentArtifactSink? ArtifactSink { get; private set; }

    /// <summary>The explicit artifact sink or the graph-scope DI service.</summary>
    internal IAgentArtifactSink? EffectiveArtifactSink
        => ArtifactSink ?? AgentServiceLookup.Get<IAgentArtifactSink>(Tree);

    /// <summary>
    /// The cap, in bytes, on a workflow file <c>LoadWorkflowFromFile</c> will read. Defaults to 64 MiB;
    /// <c>0</c> disables the cap. A larger file is refused without being read. Set with
    /// <see cref="SetWorkflowFileMaxBytes"/>.
    /// </summary>
    public int WorkflowFileMaxBytes { get; private set; } = 64 * 1024 * 1024;

    /// <summary>The session's token cap, or <see langword="null"/> for no cap, from <see cref="Config"/>.</summary>
    public int? MaxTokens => Config.MaxTokens;

    private TokenCounter _tokens = new();

    // 子代理与父 scope 共用同一口径：预算是一棵树一口锅，不是每层各自记一份。

    /// <summary>Input tokens reported by the model provider for this scope's runs, including descendants.</summary>
    public long InputTokens => _tokens.Input;

    /// <summary>Output tokens reported by the model provider for this scope's runs, including descendants.</summary>
    public long OutputTokens => _tokens.Output;

    /// <summary>Total tokens reported by the model provider for this scope's runs, including descendants.</summary>
    public long TotalTokens => _tokens.Total;

    // 子 scope 沿这条链找父/根上设置的 token 上限；计数本身由共享 TokenCounter 汇总。
    internal WorkflowAgentScope? TokenBudgetParent { get; private set; }

    internal void ShareTokenUsageWith(WorkflowAgentScope parent)
    {
        _tokens = parent._tokens;
        TokenBudgetParent = parent;
    }

    /// <summary>The cap on total tool calls, or <see langword="null"/> for no cap, from <see cref="Config"/>.</summary>
    public int? MaxToolCalls => Config.MaxToolCalls;

    internal int? MaxReadToolCalls => Config.MaxReadToolCalls;

    internal int? MaxWriteToolCalls => Config.MaxWriteToolCalls;

    /// <summary>
    /// The maximum model-to-tool round trips inside one model request. Defaults to 128.
    /// </summary>
    /// <remarks>
    /// This is the loop budget, not the tool-call budget: one round trip may carry several calls. A long
    /// self-verification run that keeps calling tools in one turn can reach the cap and end without a final
    /// answer; keep this at least as high as <see cref="MaxToolCalls"/> so the call budget is the wall.
    /// The framework's own default is 40; this scope deliberately runs higher.
    /// </remarks>
    public int MaxToolIterationsPerRequest => Config.MaxToolIterationsPerRequest;

    /// <summary>
    /// Whether the framework marks the tree dirty after a tool call. Always <see langword="true"/>: the toolkit
    /// marks after every successful call and after a failure, whatever the category. Retained so existing code and
    /// prompt text that reads it stay valid.
    /// </summary>
    public bool AutoMarkDirty => true;

    /// <summary>
    /// Raised after a successful Agent tool call. Refused and failed calls are published on
    /// <see cref="Pipeline"/> as <c>AgentToolCallCompleted</c>, which carries the outcome.
    /// </summary>
    public event EventHandler<AgentToolCallEventArgs>? ToolCalled;

    /// <summary>
    /// Whether a type is one of the framework's own enums.
    /// </summary>
    /// <remarks>
    /// The framework's types used to be listed here by hand, one <c>Type[]</c> per kind. The context tree already
    /// files them under <c>Framework/</c> by kind, so this asks the tree instead of an array that could drift
    /// from it.
    /// </remarks>
    internal static bool IsFrameworkEnum(Type t) => IsUnder(t, "Enums");

    private static bool IsUnder(Type type, string directory)
    {
        var path = AIContextDirectory.Shared.PathFor(type.FullName ?? type.Name);
        return path is not null
            && path.StartsWith($"{AIContextTreeRegistry.FrameworkRoot}/{directory}/", StringComparison.Ordinal);
    }

    /// <summary>The full names of the type entries directly under one directory.</summary>
    internal static IEnumerable<string> TreeTypeNames(string directoryPath)
    {
        foreach (var node in AIContextDirectory.Shared.List(directoryPath))
        {
            if (node.Kind == AIContextNodeKind.Directory) continue;
            if (node.TypeName is { Length: > 0 } name) yield return name;
        }
    }

    private readonly Dictionary<AgentLanguages, HashSet<Type>> CustomerEnums = [];
    private readonly Dictionary<AgentLanguages, HashSet<Type>> CustomerInterfaces = [];
    private readonly Dictionary<AgentLanguages, HashSet<Type>> CustomerComponents = [];

    private readonly Dictionary<AgentLanguages, HashSet<Type>> CustomerData = [];

    /// <summary>
    /// Tracks types already discovered by <see cref="SetAutoDiscovery"/> across all languages.
    /// Prevents the same type from being registered in multiple language slots.
    /// </summary>
    private readonly HashSet<Type> _globallyDiscoveredTypes = [];

    private readonly List<AITool> _customTools = [];
    private readonly List<AITool> _queryOnlyCustomTools = [];
    private readonly HashSet<string> _queryOnlyCustomToolNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _customToolPrompt = new();
    private readonly List<CustomToolGroup> _customToolGroups = [];

    // Root scope owns the total async task queue; child scopes share it through ShareAsyncTasksWith.
    private AgentAsyncTaskQueue _asyncTasks = new();
    private bool scopedToolsMaterialized;
    private bool scopedToolsMaterializing;
    private bool isSpawnedChild;

    /// <summary>Whether this scope was created for a dispatched sub-agent rather than by the host.</summary>
    public bool IsSpawnedChild => isSpawnedChild;

    /// <summary>
    /// The asynchronous task queue owned by the root scope: running child agents and human interactions
    /// forwarded from any scope in the tree.
    /// </summary>
    public AgentAsyncTaskQueue AsyncTasks => _asyncTasks;

    internal void ShareAsyncTasksWith(WorkflowAgentScope child)
    {
        if (child is null) throw new ArgumentNullException(nameof(child));
        child._asyncTasks = _asyncTasks;
    }

    // 必须在子 scope 的任何 SharedTools/CreateToolkit 访问之前标记：SetSkills / SetMcps 会触发
    // EnsureScopedTools，若等到 GrantCustomToolsTo 才置位，graph provider 的工具会再物化一份并与父下发重复。
    internal void MarkSpawnedChild() => isSpawnedChild = true;

    private bool scopedSkillSourcesApplied;
    private bool scopedInteractionResolved;
    private IAgentSelectionHandler? scopedSelectionHandler;
    private IAgentConfirmationHandler? scopedConfirmationHandler;
    private bool confirmationHandlerExplicitlySet;
    private bool selectionHandlerExplicitlySet;

    /// <summary>
    /// Mutation-capable tools registered by the developer via <see cref="SetTools"/>.
    /// </summary>
    internal IReadOnlyList<AITool> CustomTools => _customTools;

    /// <summary>
    /// Read-only tools registered by the developer via <see cref="SetQueryTools"/>.
    /// They are never counted as writes; dirty marking is unconditional and applies to them too.
    /// </summary>
    internal IReadOnlyList<AITool> QueryOnlyCustomTools => _queryOnlyCustomTools;

    /// <summary>Whether a tool name was registered as read-only via <see cref="SetQueryTools"/>.</summary>
    internal bool IsQueryOnlyCustomTool(string toolName)
        => _queryOnlyCustomToolNames.Contains(toolName);

    private AgentLanguages Resolve(AgentLanguages? language) => language ?? Config.PromptLanguage;

    /// <summary>Clears the reported token counters, so a later switch can spend the budget again.</summary>
    public void ResetTokenUsage() => _tokens.Reset();

    internal void AddUsage(UsageDetails usage) => _tokens.Add(usage);

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ITreeComponent, ToolGate> TreeGates = new();

    /// <summary>
    /// The tree's tool gate, shared by every scope over that tree (and by every subsystem the scope composes):
    /// reads and interactions run shared, edits and executions exclusive. One instance per tree is what makes
    /// "no read overlaps a write" a property of the tree rather than of a scope.
    /// </summary>
    internal ToolGate TreeGate => TreeGates.GetValue(Tree, static _ => new ToolGate());

    private IWorkflowLoader? _workflowLoader;

    /// <summary>Raised after <see cref="LoadWorkflow"/> replaces the scope's tree.</summary>
    public event EventHandler? TreeChanged;

    /// <summary>
    /// Supplies the loader <see cref="LoadWorkflow"/> uses. The host should also rebind its surface when
    /// <see cref="TreeChanged"/> fires; the scope's tools follow the new tree immediately.
    /// </summary>
    public WorkflowAgentScope SetWorkflowLoader(Func<string, ITreeComponent> loader)
        => SetWorkflowLoader(new DelegateWorkflowLoader(loader));

    /// <summary>
    /// Supplies the loader <see cref="LoadWorkflow"/> uses. An explicit loader wins over one registered in
    /// the tree's graph scope.
    /// </summary>
    /// <param name="loader">The loader.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="loader"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope SetWorkflowLoader(IWorkflowLoader loader)
    {
        _workflowLoader = loader ?? throw new ArgumentNullException(nameof(loader));
        return this;
    }

    /// <summary>
    /// Enables the file-backed workflow tools under <paramref name="directory"/>, or disables them when it is
    /// <see langword="null"/> or empty.
    /// </summary>
    /// <param name="directory">An existing directory. Tool paths are relative to it.</param>
    /// <returns>This scope.</returns>
    /// <remarks>
    /// The directory is the sandbox: <c>SaveWorkflowToFile</c> and <c>LoadWorkflowFromFile</c> reject absolute
    /// paths and paths that resolve outside it. On <c>net8.0</c> existing symlinked components are resolved
    /// before the comparison; on <c>netstandard2.0</c> any reparse point on an existing component makes
    /// resolution fail, which closes the same escape. Reads are capped by <see cref="WorkflowFileMaxBytes"/>.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is a non-empty invalid path.</exception>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public WorkflowAgentScope SetWorkflowDirectory(string? directory)
    {
        WorkflowDirectory = directory is null || string.IsNullOrWhiteSpace(directory)
            ? null
            : WorkflowFileSandbox.NormalizeRoot(directory);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Caps the size of a workflow file <c>LoadWorkflowFromFile</c> will read. A larger file is refused
    /// without being read; <c>0</c> removes the cap.
    /// </summary>
    /// <param name="maxBytes">The cap in bytes.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope SetWorkflowFileMaxBytes(int maxBytes)
    {
        WorkflowFileMaxBytes = Math.Max(0, maxBytes);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Sets the host-owned sink that handles <c>SaveArtifact</c>, or disables it when <paramref name="sink"/>
    /// is <see langword="null"/>.
    /// </summary>
    /// <param name="sink">The artifact sink, or <see langword="null"/>.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope SetArtifactSink(IAgentArtifactSink? sink)
    {
        ArtifactSink = sink;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Enables <c>SaveArtifact</c> under an existing host directory, or disables it when
    /// <paramref name="directory"/> is <see langword="null"/> or empty.
    /// </summary>
    /// <param name="directory">An existing directory. Artifact paths are relative to it.</param>
    /// <returns>This scope.</returns>
    /// <remarks>
    /// Relative paths are resolved through the same sandbox as workflow files: absolute paths and escapes are
    /// refused. The default refuses overwriting an existing artifact unless the tool call asks for it.
    /// </remarks>
    public WorkflowAgentScope SetArtifactDirectory(string? directory)
        => SetArtifactSink(directory is null || string.IsNullOrWhiteSpace(directory)
            ? null
            : new DirectoryAgentArtifactSink(directory));

    /// <summary>
    /// Replaces this scope's tree with a graph deserialized from <paramref name="json"/>. The loader is the
    /// host's (see <see cref="SetWorkflowLoader"/>), falling back to <see cref="TreeDefaultViewModel"/>.
    /// The old tree is left untouched; the host owns closing it.
    /// </summary>
    public ITreeComponent LoadWorkflow(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("A graph document is required.", nameof(json));

        var loader = _workflowLoader ?? AgentServiceLookup.Get<IWorkflowLoader>(Tree);
        var restored = loader is not null
            ? loader.Load(json)
            : VeloxDev.Serialization.ViewModelSerializer.Deserialize<TreeDefaultViewModel>(json);
        if (restored is null) throw new InvalidOperationException("The workflow loader returned null.");

        Tree = restored;
        OnTreeReplaced();
        BumpVersion();
        TreeChanged?.Invoke(this, EventArgs.Empty);
        return restored;
    }

    // 换树后把绑定旧树的缓存逐项作废：tracker、会话路由、管线中来自旧图 scope 的阶段都跟随新树。
    private void OnTreeReplaced()
    {
        _sessionRouter = null;
        var router = SessionRouter;
        _toolkit?.OnTreeChanged(router);

        if (_pipeline is not null)
        {
            _pipeline.SessionRouter = router;
            var rebuilt = BuildTreeBoundStages();
            _pipeline.ReplaceStages(_treeBoundStageCount, rebuilt);
            _treeBoundStageCount = rebuilt.Count;
        }

        scopedInteractionResolved = false;
        scopedSelectionHandler = null;
        scopedConfirmationHandler = null;
        ResetConfiguration();
    }

    /// <summary>
    /// Registers mutation-capable custom <see cref="AITool"/> instances merged into the tool list
    /// returned by <see cref="ProvideTools"/>. Each tool is wrapped with the same tracked wrapper as the
    /// built-in tools, so it receives UI-thread marshalling (<see cref="SetSynchronizationContext"/>),
    /// <c>Config.MaxToolCalls</c> accounting, the <see cref="SetToolCallCallback"/> notification, the
    /// tree's tool gate, and automatic dirty marking. A tool that is not an
    /// <c>AIFunction</c> is added as-is and gets none of that — wrap it with the SDK's
    /// <c>ToAIFunction()</c>/<c>AsAIFunction()</c> to opt in. MCP client tools are <c>AIFunction</c>s and
    /// are therefore wrapped by default; attaching an <see cref="McpScope"/> via
    /// <see cref="SetMcps"/> is what brings them in without registering each one by hand.
    /// Use <paramref name="promptContext"/> to inject instructions into the system prompt describing
    /// when and how to use these tools; pass <c>null</c> if the tool metadata is self-explanatory.
    /// </summary>
    /// <param name="promptContext">Optional prompt text describing the custom tools.</param>
    /// <param name="tools">One or more <see cref="AITool"/> instances.</param>
    public WorkflowAgentScope SetTools(string? promptContext, params AITool[] tools)
    {
        _customTools.AddRange(tools);
        AppendCustomToolPrompt(promptContext, tools ?? [], queryOnly: false);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers read-only custom <see cref="AITool"/> instances. They behave exactly like
    /// <see cref="SetTools"/> tools, except they are charged to the read budget and never to the
    /// mutation budget. Dirty marking is unconditional for every tool call. Use for custom query /
    /// introspection tools.
    /// </summary>
    /// <param name="promptContext">Optional prompt text describing the custom tools.</param>
    /// <param name="tools">One or more <see cref="AITool"/> instances.</param>
    public WorkflowAgentScope SetQueryTools(string? promptContext, params AITool[] tools)
    {
        foreach (var tool in tools ?? [])
        {
            _queryOnlyCustomTools.Add(tool);
            if (!string.IsNullOrEmpty(tool.Name))
                _queryOnlyCustomToolNames.Add(tool.Name);
        }
        AppendCustomToolPrompt(promptContext, tools ?? [], queryOnly: true);
        BumpVersion();
        return this;
    }

    private void AppendCustomToolPrompt(string? promptContext, IReadOnlyList<AITool> tools, bool queryOnly)
    {
        if (!string.IsNullOrWhiteSpace(promptContext))
            _customToolPrompt.AppendLine(promptContext);

        if (tools.Count > 0)
            _customToolGroups.Add(new CustomToolGroup(promptContext, [.. tools], queryOnly));
    }


    /// <summary>
    /// Copies onto a spawned child the registered custom tools that this spawn granted — and only those —
    /// together with the guidance text their own registration came with.
    /// <para>
    /// A child needs its own registration rather than a share of this scope's: both the tool list and the
    /// read-only classification live on the scope, and what the child gets is the intersection with the grant.
    /// That intersection is the whole of this scope's set when the dispatch named no tools, and a smaller set
    /// whenever it did. A group whose tools were all left out contributes nothing, guidance included — text
    /// describing a tool the child does not hold is the same lie as a grant list naming one.
    /// </para>
    /// </summary>
    internal void GrantCustomToolsTo(WorkflowAgentScope child, IReadOnlyCollection<string> granted)
    {
        // 子 scope 不再自行解析工具提供者：父 scope 已经把物化后的组按下发名单过滤好了。
        child.MarkSpawnedChild();

        foreach (var group in _customToolGroups)
        {
            var tools = group.Tools
                .Where(t => granted.Contains(t.Name, StringComparer.OrdinalIgnoreCase))
                .ToArray();

            if (tools.Length == 0) continue;

            if (group.QueryOnly) child.SetQueryTools(group.Prompt, tools);
            else child.SetTools(group.Prompt, tools);
        }
    }

    /// <summary>
    /// Copies this scope's interaction configuration onto a spawned child: the permission policy and both
    /// handlers.
    /// <para>
    /// <b>Why the level has to travel with the tools.</b> <c>RequestSelection</c> and
    /// <c>RequestConfirmation</c> are offered only when the level is above zero <i>and</i> a handler is
    /// registered on that very scope — see <c>WorkflowAgentToolkit.CreateAllTools</c>. A child scope is a
    /// fresh one over the same tree, so a grant list that named those two without this would name tools the
    /// child does not have and can never call. A permission the model can see and never use is worse than no
    /// permission: it plans around it and then fails. The same is true of <c>ResetToolCallLimit</c>, which at
    /// level zero refuses to ask on purpose — level zero plus that tool is a tool that only fails.
    /// </para>
    /// <para>
    /// A host that registered no handler hands down nothing, and then neither tool reaches the child either.
    /// The two move together, which is what keeps the grant list honest in both directions.
    /// </para>
    /// </summary>
    internal void GrantInteractionTo(WorkflowAgentScope child)
    {
        if (child is null) throw new ArgumentNullException(nameof(child));

        // The total async queue belongs to the root scope; child interactions and descendants share it.
        child._asyncTasks = _asyncTasks;

        // The policy snapshot travels whole; the child gets a cloned config VM it may narrow independently.
        if (child._config is null) child.InheritConfigurationFrom(this);
        child._permission = _permission;
        child._grantedPermissions = _grantedPermissions;
        child._restrictedPermissions = _restrictedPermissions;

        // Assigned rather than routed through the public `With…` overloads, which take the host-facing event
        // args: these are the delegates the toolkit actually calls, and re-wrapping them would put a second
        // conversion layer between the child's call and the host's dialog for no gain.
        child.SelectionHandler = SelectionHandler;
        child.ConfirmationHandler = ConfirmationHandler;
        child.selectionHandlerExplicitlySet = selectionHandlerExplicitlySet;
        child.confirmationHandlerExplicitlySet = confirmationHandlerExplicitlySet;
        // A child over the same tree resolves the graph scope's handlers itself; copying them here would
        // pin the parent's resolution even when the host later rebinds.
    }

}
