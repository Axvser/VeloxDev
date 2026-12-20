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
    /// The cap on a single tool result's text, in characters. A result over it is replaced by a short
    /// truncation envelope. Defaults to 64 KiB; <c>0</c> disables the cap. Set with
    /// <see cref="WithMaxToolResultChars"/>.
    /// </summary>
    public int MaxToolResultChars { get; private set; } = 64 * 1024;

    /// <summary>
    /// The directory the file-backed workflow tools operate under, or <see langword="null"/> when those tools
    /// are not registered. Set with <see cref="WithWorkflowDirectory"/>.
    /// </summary>
    public string? WorkflowDirectory { get; private set; }

    /// <summary>
    /// The cap, in bytes, on a workflow file <c>LoadWorkflowFromFile</c> will read. Defaults to 64 MiB;
    /// <c>0</c> disables the cap. A larger file is refused without being read. Set with
    /// <see cref="WithWorkflowFileMaxBytes"/>.
    /// </summary>
    public int WorkflowFileMaxBytes { get; private set; } = 64 * 1024 * 1024;

    /// <summary>
    /// The session's token cap, or <c>null</c> for no cap. Once the reported spend reaches it, tool calls
    /// are refused (the model can still answer). Set with <see cref="WithMaxTokens"/>. Unlike the call-count
    /// caps, this one is still enforced in <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    public int? MaxTokens { get; private set; }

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

    /// <summary>
    /// The cap on total tool calls, or <c>null</c> for no cap. Set by <see cref="WithMaxToolCalls"/>.
    /// Neither enforced nor counted while the session is in <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    public int? MaxToolCalls { get; private set; }

    /// <summary>
    /// The maximum model-to-tool round trips inside one model request. Defaults to 128.
    /// </summary>
    /// <remarks>
    /// This is the loop budget, not the tool-call budget: one round trip may carry several calls. A long
    /// self-verification run that keeps calling tools in one turn can reach the cap and end without a final
    /// answer; keep this at least as high as <see cref="MaxToolCalls"/> so the call budget is the wall.
    /// The framework's own default is 40; this scope deliberately runs higher.
    /// </remarks>
    public int MaxToolIterationsPerRequest { get; private set; } = 128;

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

    private const string SystemName = "Workflow";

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
    /// Tracks types already discovered by <see cref="WithAutoDiscovery"/> across all languages.
    /// Prevents the same type from being registered in multiple language slots.
    /// </summary>
    private readonly HashSet<Type> _globallyDiscoveredTypes = [];

    private readonly List<AITool> _customTools = [];
    private readonly List<AITool> _queryOnlyCustomTools = [];
    private readonly HashSet<string> _queryOnlyCustomToolNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _customToolPrompt = new();
    private readonly List<CustomToolGroup> _customToolGroups = [];

    // graph scope 贡献的 tool provider 只物化一次；子代理 scope 由父 scope 的 GrantCustomToolsTo 过滤后下发。
    private bool scopedToolsMaterialized;
    private bool isSpawnedChild;

    /// <summary>Whether this scope was created for a dispatched sub-agent rather than by the host.</summary>
    public bool IsSpawnedChild => isSpawnedChild;

    private bool scopedSkillSourcesApplied;
    private bool scopedInteractionResolved;
    private IAgentSelectionHandler? scopedSelectionHandler;
    private IAgentConfirmationHandler? scopedConfirmationHandler;
    private bool permissionJudgeExplicitlySet;
    private bool permissionRulesExplicitlySet;
    private bool scopedPermissionRulesResolved;
    private bool confirmationHandlerExplicitlySet;
    private bool selectionHandlerExplicitlySet;
    private bool scopedPermissionJudgeResolved;
    private IAgentPermissionJudge? scopedPermissionJudge;

    private AgentLanguages _defaultLanguage = AgentLanguages.English;
    private AgentLanguages? _outputLanguage;

    /// <summary>
    /// Mutation-capable tools registered by the developer via <see cref="WithTools"/>.
    /// </summary>
    internal IReadOnlyList<AITool> CustomTools => _customTools;

    /// <summary>
    /// Read-only tools registered by the developer via <see cref="WithQueryTools"/>.
    /// They are never counted as writes; dirty marking is unconditional and applies to them too.
    /// </summary>
    internal IReadOnlyList<AITool> QueryOnlyCustomTools => _queryOnlyCustomTools;

    /// <summary>
    /// Whether a tool name was registered as read-only via <see cref="WithQueryTools"/>.
    /// </summary>
    internal bool IsQueryOnlyCustomTool(string toolName)
        => _queryOnlyCustomToolNames.Contains(toolName);

    /// <summary>
    /// Sets the global default language used when a per-call <c>language</c> argument is <c>null</c>, and
    /// the language customer type descriptions are rendered in. The framework's own prompt text ships in
    /// English only, so this does not change it.
    /// Call this once at the start of the fluent chain before any <c>With*</c> registration.
    /// </summary>
    public WorkflowAgentScope WithPromptLanguage(AgentLanguages language)
    {
        _defaultLanguage = language;
        // Propagate to anything already attached: the skill scope records the language for its providers,
        // and the order of WithSkills and this call is the host's business.
        Skills?.WithPromptLanguage(language);
        BumpVersion();
        return this;
    }

    private AgentLanguages Resolve(AgentLanguages? language) => language ?? _defaultLanguage;

    /// <summary>
    /// Sets the language the LLM should use when generating its responses.
    /// This is independent of the prompt/documentation language set by <see cref="WithPromptLanguage"/>.
    /// When not configured the LLM will respond in whatever language it deems appropriate.
    /// </summary>
    public WorkflowAgentScope WithOutputLanguage(AgentLanguages language)
    {
        _outputLanguage = language;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Caps the total number of tool calls the scope may make, counted across its lifetime until
    /// <c>ResetToolCallLimit</c> clears the ledger.
    /// </summary>
    /// <param name="maxCalls">The cap.</param>
    /// <remarks>
    /// Not enforced while the session is in <see cref="AgentPermissionMode.Bypass"/>: that mode's promise is
    /// that nothing is put to the user, and a count the model could only get past by asking is exactly that.
    /// The counter does not move either — the ledger is the budget, and there is none in that mode — so a
    /// sub-agent's allowance is bounded by its granted number rather than by the tree's shared spend.
    /// </remarks>
    public WorkflowAgentScope WithMaxToolCalls(int maxCalls)
    {
        MaxToolCalls = maxCalls;
        BumpVersion();
        return this;
    }

    /// <summary>Raises the per-request model-to-tool round-trip cap above the default 128.</summary>
    /// <param name="maxIterations">The cap; must be at least 1.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxIterations"/> is less than 1.</exception>
    public WorkflowAgentScope WithMaxToolIterationsPerRequest(int maxIterations)
    {
        if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations));
        MaxToolIterationsPerRequest = maxIterations;
        BumpVersion();
        return this;
    }

    internal int? MaxReadToolCalls { get; private set; }
    internal int? MaxWriteToolCalls { get; private set; }

    /// <summary>
    /// Sets a separate cap on read-only (query) tool calls. Independent of <see cref="WithMaxToolCalls"/>
    /// and <see cref="WithMaxWriteToolCalls"/>. Use to stop token-heavy queries (ListNodes, GetFullTopology, …)
    /// from consuming the mutation budget. Not enforced in <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    public WorkflowAgentScope WithMaxReadToolCalls(int maxCalls)
    {
        MaxReadToolCalls = maxCalls;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Sets a separate cap on mutation (non-query) tool calls. Independent of <see cref="WithMaxToolCalls"/>
    /// and <see cref="WithMaxReadToolCalls"/>. Use to bound how many graph edits an Agent may make in a turn.
    /// Not enforced in <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    public WorkflowAgentScope WithMaxWriteToolCalls(int maxCalls)
    {
        MaxWriteToolCalls = maxCalls;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Caps the text of any single tool result. A result over the cap is replaced by a short truncation
    /// envelope rather than sent to the model whole; <c>0</c> disables the cap.
    /// </summary>
    public WorkflowAgentScope WithMaxToolResultChars(int maxChars)
    {
        MaxToolResultChars = Math.Max(0, maxChars);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Caps the total tokens this scope's runs may spend. Once the provider-reported total reaches it, tool
    /// calls are refused until <see cref="ResetTokenUsage"/> (or a new scope) resets the ledger; the model can
    /// still produce a final answer without tools.
    /// </summary>
    public WorkflowAgentScope WithMaxTokens(int maxTokens)
    {
        MaxTokens = Math.Max(1, maxTokens);
        BumpVersion();
        return this;
    }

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
    public WorkflowAgentScope WithWorkflowLoader(Func<string, ITreeComponent> loader)
        => WithWorkflowLoader(new DelegateWorkflowLoader(loader));

    /// <summary>
    /// Supplies the loader <see cref="LoadWorkflow"/> uses. An explicit loader wins over one registered in
    /// the tree's graph scope.
    /// </summary>
    /// <param name="loader">The loader.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="loader"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithWorkflowLoader(IWorkflowLoader loader)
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
    public WorkflowAgentScope WithWorkflowDirectory(string? directory)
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
    public WorkflowAgentScope WithWorkflowFileMaxBytes(int maxBytes)
    {
        WorkflowFileMaxBytes = Math.Max(0, maxBytes);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Replaces this scope's tree with a graph deserialized from <paramref name="json"/>. The loader is the
    /// host's (see <see cref="WithWorkflowLoader"/>), falling back to <see cref="TreeDefaultViewModel"/>.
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
        scopedPermissionRulesResolved = false;
        scopedPermissionJudgeResolved = false;
        scopedPermissionJudge = null;
    }

    /// <summary>
    /// Registers mutation-capable custom <see cref="AITool"/> instances merged into the tool list
    /// returned by <see cref="ProvideTools"/>. Each tool is wrapped with the same tracked wrapper as the
    /// built-in tools, so it receives UI-thread marshalling (<see cref="WithSynchronizationContext"/>),
    /// <see cref="WithMaxToolCalls"/> accounting, the <see cref="WithToolCallCallback"/> notification, the
    /// tree's tool gate, and automatic dirty marking. A tool that is not an
    /// <c>AIFunction</c> is added as-is and gets none of that — wrap it with the SDK's
    /// <c>ToAIFunction()</c>/<c>AsAIFunction()</c> to opt in. MCP client tools are <c>AIFunction</c>s and
    /// are therefore wrapped by default; attaching an <see cref="McpScope"/> via
    /// <see cref="WithMcps"/> is what brings them in without registering each one by hand.
    /// Use <paramref name="promptContext"/> to inject instructions into the system prompt describing
    /// when and how to use these tools; pass <c>null</c> if the tool metadata is self-explanatory.
    /// </summary>
    /// <param name="promptContext">Optional prompt text describing the custom tools.</param>
    /// <param name="tools">One or more <see cref="AITool"/> instances.</param>
    public WorkflowAgentScope WithTools(string? promptContext, params AITool[] tools)
    {
        _customTools.AddRange(tools);
        AppendCustomToolPrompt(promptContext, tools ?? [], queryOnly: false);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers read-only custom <see cref="AITool"/> instances. They behave exactly like
    /// <see cref="WithTools"/> tools, except they are charged to the read budget and never to the
    /// mutation budget. Dirty marking is unconditional for every tool call. Use for custom query /
    /// introspection tools.
    /// </summary>
    /// <param name="promptContext">Optional prompt text describing the custom tools.</param>
    /// <param name="tools">One or more <see cref="AITool"/> instances.</param>
    public WorkflowAgentScope WithQueryTools(string? promptContext, params AITool[] tools)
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
        child.isSpawnedChild = true;

        foreach (var group in _customToolGroups)
        {
            var tools = group.Tools
                .Where(t => granted.Contains(t.Name, StringComparer.OrdinalIgnoreCase))
                .ToArray();

            if (tools.Length == 0) continue;

            if (group.QueryOnly) child.WithQueryTools(group.Prompt, tools);
            else child.WithTools(group.Prompt, tools);
        }
    }

    /// <summary>
    /// Copies this scope's interaction configuration onto a spawned child: the safety level, its per-level
    /// prompt overrides, and both handlers.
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

        // The policy travels whole — mode, every rule, the judge and the per-mode text. A missed rule is a
        // security hole rather than a cosmetic slip: a child that inherited the parent's Bypass without its
        // Deny rules would allow what the parent forbids.
        child._permission = _permission;
        // 子 scope 继承的是完整策略快照，不是「让树上的 provider 再算一遍」：否则宿主在派生后
        // 用 SetPermissionMode 收窄父 scope 时，子代理首次调用会被旧 provider 放宽回去。
        child.permissionRulesExplicitlySet = true;
        child.permissionJudgeExplicitlySet = true;
        foreach (var kvp in _modePromptOverrides)
            child._modePromptOverrides[kvp.Key] = kvp.Value;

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

    /// <summary>
    /// Retained for source compatibility. Dirty marking is unconditional now: the framework marks the tree dirty
    /// after every successful tool call (and after a failure, which may have mutated the graph halfway), so there is
    /// nothing left for a host to switch. The parameter is ignored.
    /// </summary>
    /// <param name="enabled">Ignored.</param>
    public WorkflowAgentScope WithAutoMarkDirty(bool enabled = true)
    {
        // 参数刻意忽略：标脏已改为无条件，保留这个方法只为不让既有宿主代码编译失败。
        _ = enabled;
        BumpVersion();
        return this;
    }
}
