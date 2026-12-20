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
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Workflow;

/// <summary>Configures and runs an Agent over one workflow tree: tools, capabilities, prompts, skills, MCP servers and sub-agents.</summary>
public class WorkflowAgentScope(ITreeComponent tree) : IAgentToolCallNotifier, IAsyncDisposable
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
    private sealed class TokenCounter
    {
        private long _input;
        private long _output;
        private long _total;

        public long Input => Interlocked.Read(ref _input);
        public long Output => Interlocked.Read(ref _output);
        public long Total => Interlocked.Read(ref _total);

        public void Add(UsageDetails usage)
        {
            if (usage is null) return;
            Interlocked.Add(ref _input, usage.InputTokenCount ?? 0);
            Interlocked.Add(ref _output, usage.OutputTokenCount ?? 0);
            Interlocked.Add(ref _total, usage.TotalTokenCount
                ?? ((usage.InputTokenCount ?? 0) + (usage.OutputTokenCount ?? 0)));
        }

        public void Reset()
        {
            Interlocked.Exchange(ref _input, 0);
            Interlocked.Exchange(ref _output, 0);
            Interlocked.Exchange(ref _total, 0);
        }
    }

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
    /// One <see cref="WithTools"/> / <see cref="WithQueryTools"/> call: the tools it registered and the
    /// guidance text that came with them.
    /// <para>
    /// Kept beside <see cref="_customToolPrompt"/> rather than instead of it, because that string builder
    /// is also a watermark — the capability envelope renders only the characters appended after the static
    /// skeleton was built, and the offsets it compares are positions in exactly this text. These groups are
    /// what lets a spawned child be given a <i>subset</i>: with the guidance belonging to the tools it
    /// actually got, and without the guidance for the ones it did not.
    /// </para>
    /// </summary>
    private sealed class CustomToolGroup(string? prompt, AITool[] tools, bool queryOnly)
    {
        public string? Prompt { get; } = prompt;
        public AITool[] Tools { get; } = tools;
        public bool QueryOnly { get; } = queryOnly;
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

    // ── Capability gates (enforced in code, not just prompt) ───────────────

    /// <summary>
    /// Whether the node-execution tools (<c>ExecuteNode</c>, <c>ExecuteNodes</c>,
    /// <c>BroadcastNode</c>, <c>ReverseBroadcastNode</c>) are allowed.
    /// These tools run arbitrary node business code, so they are opt-in.
    /// Default: <c>false</c> (denied). Security is enforced here, not in prompt prose.
    /// </summary>
    public WorkflowAgentScope WithAllowNodeExecution(bool enabled = false)
    {
        AllowNodeExecution = enabled;
        BumpVersion();
        return this;
    }

    internal bool AllowNodeExecution { get; private set; }

    private readonly HashSet<string> _allowedGenericCommands = new(StringComparer.OrdinalIgnoreCase);

    // Locked for the same reason _disabledTools is: allowlisted from the host's UI thread, consulted from
    // the agent's invocation thread. The set is small and the lock is uncontended, so the cost is nil
    // next to the tool call it guards.
    private readonly object _genericCommandLock = new();

    /// <summary>
    /// Allowlists command names (e.g. <c>"ReceiveCommand"</c>) for the generic tools
    /// <c>ExecuteCommandOnNode</c> and <c>ExecuteCommandById</c>. The <c>"Command"</c> suffix is optional.
    /// When this is never called, generic command execution is disabled entirely (secure default).
    /// Calling it once restricts those tools to exactly the listed commands.
    /// </summary>
    public WorkflowAgentScope WithAllowedGenericCommands(params string[] commandNames)
    {
        lock (_genericCommandLock)
        {
            foreach (var c in commandNames ?? [])
            {
                var name = c.EndsWith("Command", StringComparison.OrdinalIgnoreCase) ? c : c + "Command";
                _allowedGenericCommands.Add(name);
            }
        }
        BumpVersion();
        return this;
    }

    internal bool IsGenericCommandAllowed(string commandName)
    {
        var name = commandName.EndsWith("Command", StringComparison.OrdinalIgnoreCase)
            ? commandName
            : commandName + "Command";
        lock (_genericCommandLock)
            return _allowedGenericCommands.Contains(name);
    }

    /// <summary>
    /// Whether any command was allowlisted at all. The generic command tools are registered either way, so
    /// a host UI needs this to tell "this tool is live" from "this tool will refuse whatever the model asks
    /// it" — which the tool's own description cannot say per call.
    /// </summary>
    internal bool HasAllowedGenericCommands
    {
        get { lock (_genericCommandLock) return _allowedGenericCommands.Count > 0; }
    }

    /// <summary>A snapshot of the allowlisted generic command names, in no particular order.</summary>
    internal IReadOnlyList<string> AllowedGenericCommands
    {
        get { lock (_genericCommandLock) return [.. _allowedGenericCommands]; }
    }

    // ── Per-tool switches ───────────────────────────────────────────────────

    /// <summary>
    /// Names switched off via <see cref="WithToolEnabled"/>/<see cref="SetToolEnabled"/>. Everything is on
    /// by default, so an empty set is the unchanged behaviour.
    /// </summary>
    private readonly HashSet<string> _disabledTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _toolSwitchLock = new();

    /// <summary>
    /// Switches one tool on or off by name — built-in or developer-registered. A disabled tool is not
    /// offered to the model at all from the next invocation on: the tool set is rendered per turn, so the
    /// change needs no agent rebuild.
    /// <para>
    /// This is a narrower instrument than <see cref="WithAllowNodeExecution"/> or
    /// <see cref="WithAllowedGenericCommands"/>, which gate a capability in code. Use it to trim the tool
    /// surface for token cost or tool-selection accuracy, or to take one tool out of play while a
    /// subsystem stays wired up.
    /// </para>
    /// </summary>
    /// <param name="toolName">Tool name as it reaches the model, e.g. <c>ListNodes</c>.</param>
    /// <param name="enabled">Whether the tool should be offered.</param>
    public WorkflowAgentScope WithToolEnabled(string toolName, bool enabled = true)
    {
        // Bump only on a real move, so Changed keeps meaning "something changed" — a dashboard following
        // this scope rebuilds on that event, and a no-op registration would be pure noise.
        if (ApplyToolEnabled(toolName, enabled)) BumpVersion();
        return this;
    }

    /// <summary>
    /// Switches one tool on or off after the scope was configured (the runtime counterpart of
    /// <see cref="WithToolEnabled"/>), and advances <see cref="Version"/> so a context provider re-renders
    /// its cached tool set. Returns whether the switch actually moved.
    /// </summary>
    /// <param name="toolName">Tool name as it reaches the model, e.g. <c>ListNodes</c>.</param>
    /// <param name="enabled">Whether the tool should be offered.</param>
    public bool SetToolEnabled(string toolName, bool enabled)
    {
        var changed = ApplyToolEnabled(toolName, enabled);
        if (changed) BumpVersion();
        return changed;
    }

    private bool ApplyToolEnabled(string toolName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;
        // Locked: switched from the host's UI thread, read from the agent's invocation thread via
        // BuildDynamicTools. Same treatment the sibling scopes give their own switch sets.
        lock (_toolSwitchLock)
            return enabled ? _disabledTools.Remove(toolName) : _disabledTools.Add(toolName);
    }

    /// <summary>Whether the named tool is currently offered to the model.</summary>
    public bool IsToolEnabled(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return true;
        lock (_toolSwitchLock)
            return !_disabledTools.Contains(toolName);
    }

    /// <summary>A snapshot of the switched-off tool names.</summary>
    public IReadOnlyList<string> DisabledToolNames
    {
        get { lock (_toolSwitchLock) return [.. _disabledTools]; }
    }

    /// <summary>
    /// Raised whenever something the Agent is shown changes — a <c>With*</c> call, a
    /// <see cref="SetToolEnabled"/> switch, an attached subsystem. Lets a bindable panel follow the scope
    /// instead of only its own edits.
    /// <para>
    /// <b>Raised on whichever thread made the change, with no marshalling.</b> A scope is normally
    /// configured on the UI thread, but nothing enforces that — a subscriber that touches bound state must
    /// post to its own <see cref="SynchronizationContext"/>.
    /// </para>
    /// </summary>
    public event EventHandler? Changed;

    // ── UI-thread marshalling ───────────────────────────────────────────────

    private SynchronizationContext? _uiContext;
    private bool _uiContextResolved;

    internal SynchronizationContext? UIContext
    {
        get
        {
            if (!_uiContextResolved)
            {
                _uiContextResolved = true;
                _uiContext = AgentServiceLookup.Get<IAgentSynchronizationContextProvider>(Tree)?.GetContext();
            }

            return _uiContext;
        }
        private set
        {
            _uiContext = value;
            _uiContextResolved = true;
        }
    }

    /// <summary>
    /// Registers the UI <see cref="SynchronizationContext"/> (e.g. the WPF/Avalonia dispatcher
    /// context) so every tool call is marshalled onto the UI thread. Workflow components are
    /// UI-bound (<c>ObservableCollection</c> + <c>INotifyPropertyChanged</c>), so mutations MUST
    /// happen on the thread that owns the binding. Call this during setup while on the UI thread:
    /// <c>.WithSynchronizationContext(SynchronizationContext.Current)</c>. When <c>null</c> (default),
    /// tools run on whatever thread the chat client invokes them on.
    /// </summary>
    public WorkflowAgentScope WithSynchronizationContext(SynchronizationContext? context)
    {
        UIContext = context;
        // Propagate to anything already attached: the order of WithSkills / WithMcps and this call is
        // the host's business, and a skill list left unbound would throw when a UI binds it.
        Skills?.WithSynchronizationContext(context);
        Mcp?.WithSynchronizationContext(context);
        SubAgents?.WithSynchronizationContext(context);
        return this;
    }

    // ── Compiled-run logging ────────────────────────────────────────────────

    /// <summary>
    /// Where a compiled run's log lines are diverted to, in addition to the session's own
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.IRuntimeContext.Logs"/>; <c>null</c> (the default) keeps
    /// them in memory only.
    /// </summary>
    /// <remarks>
    /// Carried on the scope because the session a chain run creates is a local inside the toolkit and never
    /// surfaces to the host — without this, only a host that drives <c>RuntimeEngine</c> itself could set a
    /// writer.
    /// </remarks>
    internal VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter? LogWriter { get; private set; }

    /// <summary>
    /// Sends the compiled run's log lines to <paramref name="writer"/> as well as to the in-memory session log.
    /// </summary>
    /// <param name="writer">
    /// The sink, or <c>null</c> to go back to keeping lines in memory only. See
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter"/> for the threading contract — writes happen
    /// on the thread driving the run.
    /// </param>
    /// <remarks>
    /// This is the file-backed story: pair it with
    /// <see cref="VeloxDev.Core.WorkflowSystem.CompilerEx.TextWriterLogWriter.For"/> so a long session stops
    /// trading memory for history. Lines arrive in the order they happened, interleaved branches included.
    /// </remarks>
    public WorkflowAgentScope WithLogWriter(VeloxDev.Core.WorkflowSystem.CompilerEx.ILogWriter? writer)
    {
        LogWriter = writer;
        return this;
    }

    /// <summary>
    /// The file <see cref="LogWriter"/> appends to, when it was opened from one — <c>null</c> when the lines are
    /// memory-only or the writer was wrapped around a stream the host already owned.
    /// </summary>
    /// <remarks>
    /// The Agent reports this path back with a run's result. That is the whole of the file-log story from the
    /// model's side: with a path it can open the file with whatever file tool the host gave it, and without one
    /// the run's own <c>logs</c> are the record.
    /// </remarks>
    internal string? LogFilePath => (LogWriter as VeloxDev.Core.WorkflowSystem.CompilerEx.TextWriterLogWriter)?.Path;

    /// <summary>
    /// Where compiled runs write their place down, so one can be carried on from instead of started over.
    /// </summary>
    /// <remarks>
    /// <c>null</c> (the default) means the scope keeps its own in-memory store: a run still leaves a place, and
    /// <c>ContinueCompiledWorkflow</c> still works, but it dies with the process. Pair it with
    /// <c>FileCheckpointStore</c> when the place must outlive the session.
    /// </remarks>
    public VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore? CheckpointStore { get; private set; }

    /// <summary>Sets where compiled runs write their place down.</summary>
    /// <param name="store">The store, or <c>null</c> to go back to this scope's own in-memory one.</param>
    public WorkflowAgentScope WithCheckpointStore(VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore? store)
    {
        CheckpointStore = store;
        return this;
    }

    /// <summary>The store compiled runs use — the host's, or this scope's own.</summary>
    internal VeloxDev.Core.WorkflowSystem.CompilerEx.IExecutionCheckpointStore EffectiveCheckpointStore
        => CheckpointStore ??= new VeloxDev.Core.WorkflowSystem.CompilerEx.InMemoryCheckpointStore();

    /// <summary>
    /// A hook that configures the session a compiled run is about to use — the retry policy, the observer, the
    /// error sink, the compensator, the pause gate, the checkpoint store, the log writer.
    /// </summary>
    /// <remarks>
    /// The Agent's own runs build their session inside the toolkit, so without this a host could only configure
    /// the capabilities by driving <c>RuntimeEngine</c> itself. It runs <b>after</b> the scope's own settings and
    /// <b>before</b> the ones the tools need to work: a capability the host set is left alone (the Agent's pause
    /// gate and checkpoint store only fill in what is still <c>null</c>), and the failure records the Agent
    /// reports are collected alongside whatever sink the host installed.
    /// </remarks>
    public WorkflowAgentScope WithSessionConfiguration(Action<VeloxDev.Core.WorkflowSystem.CompilerEx.RuntimeContext> configure)
    {
        SessionConfiguration = configure;
        return this;
    }

    /// <summary>What <see cref="WithSessionConfiguration"/> registered, if anything.</summary>
    internal Action<VeloxDev.Core.WorkflowSystem.CompilerEx.RuntimeContext>? SessionConfiguration { get; private set; }

    private Func<AgentToolCallEventArgs, Task>? _toolCallHandler;

    /// <summary>
    /// Registers an asynchronous handler invoked after every Agent tool call.
    /// The handler receives an <see cref="AgentToolCallEventArgs"/> with the tool name,
    /// result, and cumulative call count. Replaces any previously registered handler.
    /// </summary>
    public WorkflowAgentScope WithToolCallCallback(Func<AgentToolCallEventArgs, Task> handler)
    {
        _toolCallHandler = handler;
        return this;
    }

    // ── Interactive handlers ────────────────────────────────────────────────

    /// <summary>
    /// Carries the result of a user interaction involving selection and/or free text.
    /// Returned by the host UI layer and consumed by <c>WorkflowAgentToolkit.RequestSelection</c>.
    /// </summary>
    public sealed class SelectionResult
    {
        /// <summary>For single-select: the chosen option. <c>null</c> if cancelled.</summary>
        public string? SelectedOption { get; set; }

        /// <summary>For multi-select: the chosen options. Empty if none selected.</summary>
        public IReadOnlyList<string> SelectedOptions { get; set; } = [];

        /// <summary>Free-text response typed by the user. <c>null</c> or empty if not provided.</summary>
        public string? FreeTextResponse { get; set; }

        /// <summary>
        /// Creates a single-select result.
        /// </summary>
        public static SelectionResult Single(string? option) => new() { SelectedOption = option };

        /// <summary>
        /// Creates a multi-select result.
        /// </summary>
        public static SelectionResult Multi(IReadOnlyList<string> options, string? freeText = null)
            => new() { SelectedOptions = options ?? [], FreeTextResponse = freeText };

        /// <summary>
        /// Creates a free-text-only result (no predefined options selected).
        /// </summary>
        public static SelectionResult FreeText(string text) => new() { FreeTextResponse = text };
    }

    // Low-level Func delegates consumed by WorkflowAgentToolkit.
    // null means the tool is not available (tool won't be registered).
    // Args: prompt, options, freeTextPrompt, allowMultiSelect → result
    internal Func<string, string[], string, bool, Task<SelectionResult?>>? SelectionHandler { get; private set; }
    internal Func<string, string, Task<AgentConfirmationResult>>? ConfirmationHandler { get; private set; }

    /// <summary>
    /// Backing set for "always allow in this session" confirmations.
    /// Keyed by the <c>operationKey</c> the Agent supplies.
    /// </summary>
    private readonly HashSet<string> _sessionAllowedOperations = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sessionAllowedOperationsLock = new();

    /// <summary>
    /// The session's permission policy: one mode, the host's rules, and an optional judge for
    /// <see cref="AgentPermissionMode.Auto"/>.
    /// <para>
    /// Immutable, and swapped as a whole, so a call being evaluated reads one consistent policy and needs no
    /// lock. Read it per call rather than caching it: the mode and the rules are both runtime settings.
    /// </para>
    /// </summary>
    private volatile AgentPermissionPolicy _permission = AgentPermissionPolicy.For(AgentPermissionPolicy.DefaultMode);

    /// <summary>Custom prompt text per mode. Every mode can carry one — unlike the level-keyed dictionary this replaces.</summary>
    private readonly Dictionary<AgentPermissionMode, string> _modePromptOverrides = [];

    /// <summary>
    /// Advances whenever the policy changes in any way the prompt states — the mode, a rule, the judge, or a
    /// mode's text. The skeleton receipt records it so the envelope can tell that a frozen policy has moved on.
    /// </summary>
    internal long PermissionRevision => Interlocked.Read(ref _permissionRevision);

    private long _permissionRevision;

    /// <summary>The mode the Agent was in before it entered <see cref="AgentPermissionMode.Plan"/>.</summary>
    /// <remarks>
    /// Leaving Plan restores this rather than picking a mode: the Agent restricted itself to plan something,
    /// and when the user agrees to the plan the session should be where it was, not somewhere chosen for it.
    /// </remarks>
    private AgentPermissionMode? _modeBeforePlan;

    /// <summary>Moves the session to <see cref="AgentPermissionMode.Plan"/>, remembering where to come back to.</summary>
    /// <remarks>The Agent's own transition, and a narrowing one. The host is free to use it too.</remarks>
    internal void EnterPlan()
    {
        if (_permission.Mode == AgentPermissionMode.Plan) return;

        _modeBeforePlan = _permission.Mode;
        _permission = _permission.WithMode(AgentPermissionMode.Plan);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>Leaves <see cref="AgentPermissionMode.Plan"/>, restoring the mode the session was in before.</summary>
    internal void ExitPlan()
    {
        if (_permission.Mode != AgentPermissionMode.Plan) return;

        _permission = _permission.WithMode(_modeBeforePlan ?? AgentPermissionMode.Manual);
        _modeBeforePlan = null;
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>The policy in force. Never null.</summary>
    public AgentPermissionPolicy PermissionPolicy => EffectivePermission;

    /// <summary>The mode in force.</summary>
    public AgentPermissionMode PermissionMode => EffectivePermission.Mode;

    /// <summary>
    /// The policy with the graph scope's judge filled in when the host set none. An explicit
    /// <c>WithPermissionJudge</c> call — including one that removed the judge — wins.
    /// </summary>
    private AgentPermissionPolicy EffectivePermission
    {
        get
        {
            if (!permissionRulesExplicitlySet) ApplyScopedPermissionRules();

            var policy = _permission;
            if (policy.Judge is not null || permissionJudgeExplicitlySet) return policy;

            if (!scopedPermissionJudgeResolved)
            {
                scopedPermissionJudge = AgentServiceLookup.Get<IAgentPermissionJudge>(Tree);
                // 未绑定时留一个重试机会：宿主可能先建 scope 再绑树。
                scopedPermissionJudgeResolved = scopedPermissionJudge is not null;
            }

            return scopedPermissionJudge is null ? policy : policy.WithJudge(scopedPermissionJudge.Judge);
        }
    }

    // 宿主没显式配置模式/规则时，图作用域的 provider 只应用一次；未绑定时留重试机会。
    private void ApplyScopedPermissionRules()
    {
        if (scopedPermissionRulesResolved) return;

        var changed = false;
        if (AgentServiceLookup.Get<IAgentPermissionModeProvider>(Tree)?.GetMode() is { } mode
            && mode != _permission.Mode)
        {
            _permission = _permission.WithMode(mode);
            changed = true;
        }

        var rules = new List<AgentPermissionRule>();
        foreach (var provider in AgentServiceLookup.All<IAgentPermissionRuleProvider>(Tree))
            rules.AddRange(provider.GetRules());
        if (rules.Count > 0)
        {
            _permission = _permission.WithRules(rules);
            changed = true;
        }

        scopedPermissionRulesResolved = changed;
        if (!changed) return;

        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
    }

    /// <summary>Adds host rules for a mode, after the text the library ships for it.</summary>
    /// <param name="mode">The mode.</param>
    /// <param name="promptBody">The rules to append, or <see langword="null"/> to remove this mode's addition.</param>
    /// <returns>This scope.</returns>
    /// <remarks>
    /// The shipped text is not replaced. The prompt renders the shared corpus and the mode's own corpus first,
    /// then appends this text under a heading that tells the model it takes priority.
    /// </remarks>
    public WorkflowAgentScope WithModePrompt(AgentPermissionMode mode, string? promptBody)
    {
        if (string.IsNullOrWhiteSpace(promptBody)) _modePromptOverrides.Remove(mode);
        else _modePromptOverrides[mode] = promptBody!;

        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Moves the session to another mode. The coarse half of the permission system; see
    /// <see cref="WithPermissionRule"/> for the fine half.
    /// </summary>
    /// <param name="mode">The mode to move to.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionMode(AgentPermissionMode mode)
    {
        permissionRulesExplicitlySet = true;
        if (_permission.Mode == mode) return this;

        _permission = _permission.WithMode(mode);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>Moves the session to another mode, for a host driving it from a binding.</summary>
    /// <param name="mode">The mode to move to.</param>
    /// <returns>Whether the mode actually moved.</returns>
    public bool SetPermissionMode(AgentPermissionMode mode)
    {
        if (_permission.Mode == mode) return false;

        WithPermissionMode(mode);
        return true;
    }

    /// <summary>
    /// Adds a rule beneath the mode. A <see cref="PermissionDecision.Deny"/> rule holds in every mode,
    /// including <see cref="AgentPermissionMode.Bypass"/>.
    /// </summary>
    /// <param name="decision">What to do with a call the pattern matches.</param>
    /// <param name="patterns">Which calls it is about; see <see cref="AgentPermissionRule"/> for the shapes.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionRule(PermissionDecision decision, params string[] patterns)
    {
        permissionRulesExplicitlySet = true;
        if (patterns is null || patterns.Length == 0) return this;

        _permission = _permission.WithRules([.. patterns.Select(p => new AgentPermissionRule(decision, p))]);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>Removes every rule. The mode is untouched.</summary>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithoutPermissionRules()
    {
        permissionRulesExplicitlySet = true;
        _permission = _permission.WithoutRules();
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Supplies the judge that decides calls in <see cref="AgentPermissionMode.Auto"/> that no rule settled.
    /// Without one, the mode's own answer stands.
    /// </summary>
    /// <param name="judge">The judge, or <see langword="null"/> to remove it.</param>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithPermissionJudge(Func<ToolInvocation, PermissionDecision>? judge)
    {
        permissionJudgeExplicitlySet = true;
        _permission = _permission.WithJudge(judge);
        Interlocked.Increment(ref _permissionRevision);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Supplies the judge through its contract. An explicitly registered delegate — including
    /// <see cref="WithPermissionJudge(Func{ToolInvocation, PermissionDecision}?)"/> with <c>null</c> — wins
    /// over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="judge">The judge.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="judge"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithPermissionJudge(IAgentPermissionJudge judge)
        => WithPermissionJudge((judge ?? throw new ArgumentNullException(nameof(judge))).Judge);

    /// <summary>
    /// The refusal a call gets when the policy denies it. It names the mode and what to change, because a
    /// model that can only say "the host must change a setting" leaves the user with nothing to press.
    /// </summary>
    /// <param name="invocation">The call that was denied.</param>
    /// <returns>The message, in English.</returns>
    internal string DescribePermissionRefusal(ToolInvocation invocation)
    {
        var mode = _permission.Mode;
        var rule = _permission.Rules.FirstOrDefault(
            r => r.Decision == PermissionDecision.Deny && r.Matches(invocation));

        return rule is not null
            ? $"'{invocation.Name}' was refused by a host deny rule ('{rule.Pattern}'), which holds in every mode. "
              + "The call did not run. Tell the user which rule blocked it — the host can remove it."
            : $"'{invocation.Name}' was refused by permission mode '{mode}': {invocation.Category} actions are not "
              + "allowed in it. The call did not run. Do not retry it and do not look for another tool that makes "
              + "the same change. If the user wants this done, tell them to switch the session to Manual or "
              + $"AutoEdit — either permits {invocation.Category} actions.";
    }

    /// <summary>
    /// Whether a call of this category is put to the user before it runs, under the current mode.
    /// </summary>
    /// <param name="category">What the tool does.</param>
    /// <returns>Whether the mode asks about it.</returns>
    internal bool RequiresApproval(AgentActionCategory category)
        => AgentPermissionPolicy.ModeDefault(_permission.Mode, category) == PermissionDecision.Ask;

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestSelection</c> tool.
    /// The handler receives an <see cref="AgentSelectionEventArgs"/> describing the prompt and options,
    /// and must set <see cref="AgentSelectionEventArgs.SelectedOption"/> (single-select),
    /// <see cref="AgentSelectionEventArgs.SelectedOptions"/> (multi-select), and/or
    /// <see cref="AgentSelectionEventArgs.FreeTextResponse"/> before completing.
    /// When <c>null</c>, the <c>RequestSelection</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope WithSelectionHandler(Func<AgentSelectionEventArgs, Task> handler)
    {
        selectionHandlerExplicitlySet = true;
        SelectionHandler = handler is null ? null : async (prompt, options, freeTextPrompt, allowMultiSelect) =>
        {
            var args = new AgentSelectionEventArgs(prompt, options)
            {
                AllowMultiSelect = allowMultiSelect,
                FreeTextPrompt = freeTextPrompt,
            };
            await handler(args);
            return new SelectionResult
            {
                SelectedOption = args.SelectedOption,
                SelectedOptions = args.SelectedOptions ?? [],
                FreeTextResponse = args.FreeTextResponse,
            };
        };
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers a handler for the <c>RequestSelection</c> tool through its contract. An explicitly registered
    /// delegate wins over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="handler">The handler.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithSelectionHandler(IAgentSelectionHandler handler)
        => WithSelectionHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

    /// <summary>
    /// Registers an asynchronous handler for the <c>RequestConfirmation</c> tool.
    /// The handler receives an <see cref="AgentConfirmationEventArgs"/> describing the operation,
    /// and must set <see cref="AgentConfirmationEventArgs.Result"/> before completing.
    /// When <c>null</c>, the <c>RequestConfirmation</c> tool is not registered.
    /// </summary>
    public WorkflowAgentScope WithConfirmationHandler(Func<AgentConfirmationEventArgs, Task> handler)
    {
        confirmationHandlerExplicitlySet = true;
        ConfirmationHandler = handler is null ? null : async (key, desc) =>
        {
            var args = new AgentConfirmationEventArgs(key, desc);
            await handler(args);
            return args.Result;
        };
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers a handler for the <c>RequestConfirmation</c> tool through its contract. An explicitly
    /// registered delegate wins over this and over one resolved from the tree's graph scope.
    /// </summary>
    /// <param name="handler">The handler.</param>
    /// <returns>This scope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <see langword="null"/>.</exception>
    public WorkflowAgentScope WithConfirmationHandler(IAgentConfirmationHandler handler)
        => WithConfirmationHandler((handler ?? throw new ArgumentNullException(nameof(handler))).HandleAsync);

    /// <summary>The selection handler in force: the explicit one, then the graph scope's, or <c>null</c>.</summary>
    internal Func<string, string[], string, bool, Task<SelectionResult?>>? EffectiveSelectionHandler
    {
        get
        {
            if (SelectionHandler is not null || selectionHandlerExplicitlySet) return SelectionHandler;
            var handler = ResolveScopedInteraction().Selection;
            return handler is null ? null : (prompt, options, freeTextPrompt, allowMultiSelect)
                => SelectWith(handler, prompt, options, freeTextPrompt, allowMultiSelect);
        }
    }

    /// <summary>The confirmation handler in force: the explicit one, then the graph scope's, or <c>null</c>.</summary>
    internal Func<string, string, Task<AgentConfirmationResult>>? EffectiveConfirmationHandler
    {
        get
        {
            if (ConfirmationHandler is not null || confirmationHandlerExplicitlySet) return ConfirmationHandler;
            var handler = ResolveScopedInteraction().Confirmation;
            return handler is null ? null : (key, description) => ConfirmWith(handler, key, description);
        }
    }

    internal bool HasSelectionHandler => EffectiveSelectionHandler is not null;

    internal bool HasConfirmationHandler => EffectiveConfirmationHandler is not null;

    private static async Task<SelectionResult?> SelectWith(
        IAgentSelectionHandler handler,
        string prompt,
        string[] options,
        string freeTextPrompt,
        bool allowMultiSelect)
    {
        var args = new AgentSelectionEventArgs(prompt, options)
        {
            AllowMultiSelect = allowMultiSelect,
            FreeTextPrompt = freeTextPrompt,
        };
        await handler.HandleAsync(args);
        return new SelectionResult
        {
            SelectedOption = args.SelectedOption,
            SelectedOptions = args.SelectedOptions ?? [],
            FreeTextResponse = args.FreeTextResponse,
        };
    }

    private static async Task<AgentConfirmationResult> ConfirmWith(
        IAgentConfirmationHandler handler, string operationKey, string description)
    {
        var args = new AgentConfirmationEventArgs(operationKey, description);
        await handler.HandleAsync(args);
        return args.Result;
    }

    private (IAgentSelectionHandler? Selection, IAgentConfirmationHandler? Confirmation) ResolveScopedInteraction()
    {
        if (scopedInteractionResolved) return (scopedSelectionHandler, scopedConfirmationHandler);

        scopedInteractionResolved = true;
        scopedSelectionHandler = AgentServiceLookup.Get<IAgentSelectionHandler>(Tree);
        scopedConfirmationHandler = AgentServiceLookup.Get<IAgentConfirmationHandler>(Tree);
        return (scopedSelectionHandler, scopedConfirmationHandler);
    }

    // 权限闸门的确认缓存用 gate: 前缀隔离，模型在 RequestConfirmation 里选的 key 不能预批准任何闸门。
    internal Task<bool> ResolveConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync("gate:" + operationKey, operationKey, description);

    // RequestConfirmation 工具自己的会话级缓存；与权限闸门互不相通。
    internal Task<bool> ResolveRequestConfirmationAsync(string operationKey, string description)
        => ResolveConfirmationCoreAsync("request:" + operationKey, operationKey, description);

    private async Task<bool> ResolveConfirmationCoreAsync(
        string cacheKey, string operationKey, string description)
    {
        lock (_sessionAllowedOperationsLock)
        {
            if (_sessionAllowedOperations.Contains(cacheKey))
                return true;
        }

        var handler = EffectiveConfirmationHandler;
        if (handler is null)
            return false;

        var result = await handler(operationKey, description);
        if (result == AgentConfirmationResult.AllowAlways)
        {
            lock (_sessionAllowedOperationsLock)
                _sessionAllowedOperations.Add(cacheKey);
        }

        return result is AgentConfirmationResult.AllowOnce or AgentConfirmationResult.AllowAlways;
    }

    internal async Task RaiseToolCalledAsync(string toolName, string result, int callCount)
    {
        var args = new AgentToolCallEventArgs(toolName, result, callCount);
        ToolCalled?.Invoke(this, args);
        if (_toolCallHandler is not null)
            await _toolCallHandler(args);
    }

    // ── Interaction safety prompt ───────────────────────────────────────────

    private string BuildInteractionSafetyPrompt()
    {
        var mode = _permission.Mode;

        var sb = new StringBuilder();
        sb.AppendLine("## Permission Mode and Rules");
        sb.AppendLine();

        // ── 跨模式不变的那一半：宿主边界与选择器约束 ──
        var shared = AgentEmbeddedResources.ReadSafety(SystemName, "Shared");
        if (!string.IsNullOrWhiteSpace(shared))
            sb.AppendLine(shared!.TrimEnd());

        sb.AppendLine();

        // ── 这一模式的规则 ──
        var modeFile = AgentEmbeddedResources.ReadSafety(SystemName, mode.ToString());
        if (!string.IsNullOrWhiteSpace(modeFile))
            sb.AppendLine(modeFile!.TrimEnd());

        // ── 宿主自定义覆盖（优先级最高） ──
        if (_modePromptOverrides.TryGetValue(mode, out var custom) && !string.IsNullOrWhiteSpace(custom))
        {
            sb.AppendLine();
            sb.AppendLine("#### Host-Configured Additional Rules (take priority over all defaults above)");
            sb.AppendLine(custom.TrimEnd());
        }

        // ── 这一模式对每类动作的答案，以及宿主的确定性规则 ──
        sb.AppendLine();
        sb.AppendLine("| Action category | In this mode |");
        sb.AppendLine("| --- | --- |");
#if NET5_0_OR_GREATER
        foreach (var category in Enum.GetValues<AgentActionCategory>())
#else
        foreach (var category in (AgentActionCategory[])Enum.GetValues(typeof(AgentActionCategory)))
#endif
        {
            var decision = AgentPermissionPolicy.ModeDefault(mode, category);
            sb.AppendLine($"| {category} | {Word(decision)} |");
        }

        if (_permission.Rules.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("**Host rules (precedence: deny > ask > allow > the table above):**");
            foreach (var rule in _permission.Rules)
                sb.AppendLine($"- `{rule.Decision}` `{rule.Pattern}`");
        }

        sb.AppendLine();
        sb.AppendLine($"> Active permission mode: **{mode}** (set by the host via `WithPermissionMode(AgentPermissionMode.{mode})`). A refused call names the mode that refused it — do not retry it and do not look for another tool that makes the same change; hand the mode switch to the user instead.");
        return sb.ToString();
    }

    private static string Word(PermissionDecision decision) => decision switch
    {
        PermissionDecision.Allow => "runs",
        PermissionDecision.Ask => "asks first",
        _ => "refused",
    };

    /// <summary>
    /// A global, language-agnostic recovery protocol injected into both prompt modes.
    /// Gives the Agent a deterministic procedure when a tool returns error/rejected,
    /// and tells it that some tools may be disabled by host policy.
    /// </summary>
    private string BuildFailureHandlingProtocol()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Failure Handling Protocol (apply on every error/rejection)");
        sb.AppendLine();
        sb.AppendLine("When a tool returns `error` or `rejected`:");
        sb.AppendLine("1. Read `message`, `reasons`, `hint`, and `preferredAlternative` — they name the cause, and a hint or preferred alternative may name the next tool.");
        sb.AppendLine("2. Do NOT blindly retry the same call with the same arguments.");
        sb.AppendLine("3. Verify current state first (`ListNodes`, `GetNodeDetail`, `ListSlotProperties`) before any retry — indices and IDs shift after structural changes.");
        sb.AppendLine("4. If a `hint` or `preferredAlternative` names another tool, switch to it.");
        sb.AppendLine("5. If you still cannot make progress after two attempts, stop and ask the user via `RequestConfirmation` when that tool is offered, or report the blocker plainly in your reply. Do not loop silently.");
        sb.AppendLine();
        sb.AppendLine("### When a call limit is reached");
        sb.AppendLine();
        sb.AppendLine("A refusal that names a **limit** is a hard stop, not a retryable error. Every tool call is accepted or refused; once the budget is spent, none of the others work until it is reopened.");
        sb.AppendLine();
        sb.AppendLine("1. **Do not retry the refused tool**, and do not switch to another tool hoping it is exempt — they all go through the same budget.");
        sb.AppendLine("2. **Do not tell the user you will continue.** You cannot widen your own budget, and saying otherwise is a promise you cannot keep.");
        sb.AppendLine("3. Call **`ResetToolCallLimit`**. It puts the question to the user and waits for their answer; only their agreement reopens the budget.");
        sb.AppendLine("4. If they decline, stop and report: what you completed, what is still outstanding, and that the limit is why you stopped. Let them raise or reset it themselves.");
        sb.AppendLine();
        sb.AppendLine("> Some tools may be **disabled by host policy** (e.g. `ExecuteNode`, `ExecuteCommandOnNode`, `ExecuteCommandById`). If a tool returns a `disabled by host policy` error, do not work around it — report it and let the user enable it if needed.");
        return sb.ToString();
    }

    /// <summary>Registers enum types the Agent should know about.</summary>
    /// <param name="enums">The enum types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithEnums(Type[] enums, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerEnums.TryGetValue(lang, out var set))
        {
            foreach (var item in enums) set.Add(item);
        }
        else
        {
            CustomerEnums[lang] = [.. enums];
        }
        BumpVersion();
        return this;
    }

    /// <summary>Registers interface types the Agent should know about.</summary>
    /// <param name="interfaces">The interface types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithInterfaces(Type[] interfaces, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerInterfaces.TryGetValue(lang, out var set))
        {
            foreach (var item in interfaces) set.Add(item);
        }
        else
        {
            CustomerInterfaces[lang] = [.. interfaces];
        }
        BumpVersion();
        return this;
    }

    /// <summary>Registers component types the Agent should know about.</summary>
    /// <param name="components">The component types.</param>
    /// <param name="language">Override language for this call; if <c>null</c> the global default is used.</param>
    public WorkflowAgentScope WithComponents(Type[] components, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerComponents.TryGetValue(lang, out var set))
        {
            foreach (var item in components) set.Add(item);
        }
        else
        {
            CustomerComponents[lang] = [.. components];
        }
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers value-object / data types (e.g. custom Anchor-like structs, size records)
    /// so the Agent understands their structure as plain data, not as interactive components.
    /// </summary>
    public WorkflowAgentScope WithData(Type[] dataTypes, AgentLanguages? language = null)
    {
        var lang = Resolve(language);
        if (CustomerData.TryGetValue(lang, out var set))
        {
            foreach (var item in dataTypes) set.Add(item);
        }
        else
        {
            CustomerData[lang] = [.. dataTypes];
        }
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Registers every type the compiled agent context tree carries under the customer root: its components
    /// (filed by the four component interfaces), its enums, its interfaces and its data types.
    /// </summary>
    /// <param name="language">Override language for this call; if <c>null</c> the global default set by <see cref="WithPromptLanguage"/> is used.</param>
    /// <remarks>
    /// <para>
    /// Discovery used to mean scanning an assembly's types and then walking their members to infer the enums,
    /// interfaces and value objects they reference. The context tree is built by walking the compilation and
    /// already classifies types by the same four component interfaces, so this is a set of directory listings.
    /// </para>
    /// <para>
    /// What gets registered is what the generator admitted. A type nothing annotated, no component interface
    /// reaches and no member references is not in the tree, and it is not registered here either — there would be
    /// no context to render for it.
    /// </para>
    /// <para>
    /// Framework types are never registered as customer types: they live under <c>Framework/</c>, and only
    /// <c>Customer/</c> is read.
    /// </para>
    /// </remarks>
    public WorkflowAgentScope WithAutoDiscovery(AgentLanguages? language = null)
    {
        var lang = Resolve(language);

        RegisterDiscovered(lang, CustomerEnums, $"{AIContextTreeRegistry.CustomerRoot}/Enums");
        RegisterDiscovered(lang, CustomerInterfaces, $"{AIContextTreeRegistry.CustomerRoot}/Interfaces");
        RegisterDiscovered(lang, CustomerData, $"{AIContextTreeRegistry.CustomerRoot}/Data");

        // 组件按四个接口分成四个目录，逐个收。
        foreach (var kind in AIContextDirectory.Shared.List($"{AIContextTreeRegistry.CustomerRoot}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;
            RegisterDiscovered(lang, CustomerComponents, $"{AIContextTreeRegistry.CustomerRoot}/Components/{kind.Name}");
        }

        BumpVersion();
        return this;
    }

    /// <summary>Registers every type entry under one directory into one of the customer sets.</summary>
    private void RegisterDiscovered(AgentLanguages lang, Dictionary<AgentLanguages, HashSet<Type>> sets, string directoryPath)
    {
        foreach (var name in TreeTypeNames(directoryPath))
        {
            // 目录里的类型一定注册过访问器，所以这里拿到的是 typeof 字面量，不是反射查找的结果。
            if (AgentTypeResolver.ResolveType(name) is not { } type) continue;
            if (!_globallyDiscoveredTypes.Add(type)) continue; // 已经注册过（含换语言重复调用）

            if (sets.TryGetValue(lang, out var set)) set.Add(type);
            else sets[lang] = [type];
        }
    }

    /// <summary>
    /// Provides full context using the global default language set by <see cref="WithPromptLanguage"/>.
    /// </summary>
    public string ProvideAllContexts() => ProvideAllContexts(_defaultLanguage);

    /// <summary>Provides the full context in <paramref name="language"/>.</summary>
    public string ProvideAllContexts(AgentLanguages language)
    {
        var result = new StringBuilder();

        result.AppendLine("# Workflow Agent Context");
        result.AppendLine();
        result.AppendLine("> Agent can learn about the structure of the Workflow Framework and the data types its components use.");
        result.AppendLine("> Agent can read source code from https://github.com/Axvser/VeloxDev");
        result.AppendLine();

        // ── Built-in References ──
        result.AppendLine(AgentEmbeddedResources.ReadAllReferences(SystemName, language).TrimEnd());
        result.AppendLine();

        result.AppendLine("## Framework Context");
        result.AppendLine();
        result.AppendLine(ProvideFrameworkContext(language));
        result.AppendLine();
        result.AppendLine("## Framework Data Types");
        result.AppendLine();
        result.AppendLine(ProvideFrameworkDataContext(language));
        result.AppendLine();
        result.AppendLine("## Customer Context");
        result.AppendLine();
        result.AppendLine(ProvideCustomerContext());
        result.AppendLine();
        result.AppendLine("## Customer Data Types");
        result.AppendLine();
        result.AppendLine(ProvideCustomerDataContext());
        result.AppendLine();

        // ── Failure Handling Protocol ──
        result.AppendLine(BuildFailureHandlingProtocol());

        // ── Custom Tools ──
        AppendCustomToolsSection(result);

        // ── Interaction Safety Policy ──
        result.AppendLine(BuildInteractionSafetyPrompt());

        // ── Built-in Skills ──
        AppendEmbeddedSkills(result);
        AppendOutputLanguageDirective(result);
        CaptureSkeletonReceipt();
        return SessionRouter.TransformPrompt(result.ToString());
    }

    /// <summary>
    /// Provides a minimal system prompt for progressive context disclosure.
    /// Only includes a brief overview and instructs the Agent to use
    /// GetWorkflowSummary / GetComponentContext / ListComponentCommands
    /// to discover details on demand, reducing initial token overhead.
    /// </summary>
    /// <summary>Provides a progressive context prompt using the global default language set by <see cref="WithPromptLanguage"/>.</summary>
    public string ProvideProgressiveContextPrompt() => ProvideProgressiveContextPrompt(_defaultLanguage);

    /// <summary>
    /// Provides the progressive context prompt. The prompt text is English; <paramref name="language"/>
    /// is retained for source compatibility.
    /// </summary>
    public string ProvideProgressiveContextPrompt(AgentLanguages language)
    {
        // graph scope 的工具提供者必须在骨架渲染前物化，否则它们的说明文字进不了这一份快照。
        EnsureScopedTools();

        var result = new StringBuilder();

        result.AppendLine("# Workflow Agent Context (Progressive)");
        result.AppendLine();
        result.AppendLine("> You are an Agent that fully operates a visual workflow editor via tools.");
        result.AppendLine();

        // ── Global Behavioral Constraints ──
        result.AppendLine("## Critical Behavioral Constraints");
        result.AppendLine();
        result.AppendLine("These constraints apply to ALL operations.");
        result.AppendLine();
        result.AppendLine("### 0. How the framework reports results — read this first");
        result.AppendLine("Most tools return a JSON object with a `status` field; `ok`, `error` and `rejected` are the common values.");
        result.AppendLine("- `ok` — the operation succeeded.");
        result.AppendLine("- `error` — the operation failed; read `message` for the cause.");
        result.AppendLine("- `rejected` — a connection was refused; read `reasons`, `hint`, and `preferredAlternative`, which name the cause and any suggested alternative.");
        result.AppendLine("Treat `error`/`rejected` as **actionable feedback**, never as a dead end.");
        result.AppendLine();
        result.AppendLine("### 1. Mount-before-operate");
        result.AppendLine("Nodes MUST be added to the Tree (via `CreateNode`) before any operation on their internals.");
        result.AppendLine("Most operations on an unmounted node (`Parent == null`) result in **silent no-op** — the framework returns without error and the operation has no effect.");
        result.AppendLine("Always use a `nodeIndex` or `runtimeId` obtained from `ListNodes` / `CreateNode` to reference nodes.");
        result.AppendLine();
        result.AppendLine("### 2. Delete cascading (do NOT pre-clean)");
        result.AppendLine("Deleting a node (`DeleteNode`) removes its slots and their links atomically in one undoable action; deleting a slot (`DeleteSlot`) removes the links touching it.");
        result.AppendLine("You do NOT need to call `DisconnectSlots` or `DeleteSlot` before `DeleteNode`.");
        result.AppendLine();
        result.AppendLine("### 3. Connection auto-dedup");
        result.AppendLine("When connecting two nodes that already share a same-direction connection, the framework silently replaces the old connection.");
        result.AppendLine("You do NOT need to call `DisconnectSlots` before `ConnectSlots` for the same node pair.");
        result.AppendLine();
        result.AppendLine("### 4. Reference integrity");
        result.AppendLine("Node indices shift after `CreateNode`, `DeleteNode`, `DeleteSlot`. Always refresh after structural changes.");
        result.AppendLine("Runtime IDs are stable for the lifetime of a component, except SlotEnumerator slots which are rebuilt on selector change.");
        result.AppendLine();
        result.AppendLine("### 5. Property patching — pick the tool by intent");
        result.AppendLine("`PatchNodeProperties` / `PatchComponentById` are **rejecting** patchers: for every property they refuse they return a `rejected`/`skipped` entry with the exact `reason`. Use the table instead of guessing:");
        result.AppendLine();
        result.AppendLine("| Intent | Use this tool | If it rejects / errors |");
        result.AppendLine("|---|---|---|");
        result.AppendLine("| Position / anchor | `SetNodePosition` | call `GetNodeDetail` to read the current Layer, then retry |");
        result.AppendLine("| Size | `ResizeNode` | ensure width/height > 0; a zero size makes a node invisible |");
        result.AppendLine("| Slot channel | `SetSlotChannel` | read the slot's current channel via `GetNodeDetail` |");
        result.AppendLine("| SlotEnumerator selector | `SetEnumSlotCollection` | verify the type is in `allowedSelectorTypes`; never patch it directly |");
        result.AppendLine("| Add / remove collection slot | `AddSlotToCollection` / `RemoveSlotFromCollection` | — |");
        result.AppendLine("| Plain custom property | `PatchNodeProperties` | read the `reason`; if it says `command-backed`, use the dedicated tool it names |");
        result.AppendLine();
        result.AppendLine("The patcher **always rejects by code** (do not try to work around it): `Parent`, `Nodes`, `Links`, `LinksMap`, `Slots`, `Targets`, `Sources`, `State`, `VirtualLink`, `RuntimeId`, `Helper`, slot-typed properties, and `[SlotSelectors]`-marked properties.");
        result.AppendLine();
        result.AppendLine("### 6. Prefer mutate in-place; fall back to delete+recreate when needed");
        result.AppendLine("ALWAYS prefer in-place mutation over delete+recreate. Deleting a node destroys its identity, all slots, and all connections.");
        result.AppendLine("The following changes are all possible **without** deleting the node:");
        result.AppendLine("- Change properties → `PatchNodeProperties` / `PatchComponentById`");
        result.AppendLine("- Change SlotEnumerator selector type → `SetEnumSlotCollection` (on the existing node)");
        result.AppendLine("- Add/remove slots → `AddSlotToCollection` / `RemoveSlotFromCollection` / `CreateSlotOnNode`");
        result.AppendLine("- Resize → `ResizeNode`");
        result.AppendLine("- Reposition → `SetNodePosition` / `MoveNode`");
        result.AppendLine("- Reconnect → `ConnectByProperty` (or `ConnectSlots`); a same-direction connection on the same node pair is replaced automatically. Call `DisconnectSlots` first only when you need the old link removed explicitly");
        result.AppendLine("Only use `DeleteNode` when the user explicitly asks to remove a node, or when in-place mutation is genuinely impossible (e.g. the node type itself must change). If a patch is rejected, first try the suggested alternative tool; if that also fails, delete+recreate is acceptable as a last resort.");
        result.AppendLine();
        result.AppendLine(BuildFailureHandlingProtocol());
        result.AppendLine();

        // ── Built-in References ──
        result.AppendLine(AgentEmbeddedResources.ReadAllReferences(SystemName, language).TrimEnd());
        result.AppendLine();

        result.AppendLine("## Registered Component Types");
        result.AppendLine();
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Interfaces"))
            result.AppendLine($"- `{name}` (framework interface)");
        foreach (var kind in AIContextDirectory.Shared.List($"{AIContextTreeRegistry.FrameworkRoot}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;
            foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Components/{kind.Name}"))
                result.AppendLine($"- `{name}` (framework base class)");
        }
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Data"))
            result.AppendLine($"- `{name}` (framework data)");
        foreach (var kvp in CustomerEnums)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer enum)");
        }
        foreach (var kvp in CustomerInterfaces)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer interface)");
        }
        foreach (var kvp in CustomerComponents)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer component)");
        }
        foreach (var kvp in CustomerData)
        {
            foreach (var t in kvp.Value)
                result.AppendLine($"- `{t.FullName}` (customer data)");
        }

        result.AppendLine();
        result.AppendLine("## Registered Component Summaries (one line each)");
        result.AppendLine();
        result.AppendLine("One-line summaries only. The full property/command tables are intentionally NOT preloaded to keep the prompt small and accurate.");
        result.AppendLine();
        result.AppendLine("**MANDATE:** when a type's shape matters — you are about to set a property or invoke a command — and its full property/command table is not already in your context, call **GetComponentContext** with its full type name (e.g. `GetComponentContext(\"Demo.ViewModels.HttpNodeViewModel\")`) before writing. Never guess a type's shape from its name or from its one-line summary.");
        result.AppendLine();
        AppendPreloadedComponentSummaries(result);
        result.AppendLine();

        // ── Custom Tools ──
        AppendCustomToolsSection(result);

        // ── Interaction Safety Policy ──
        result.AppendLine(BuildInteractionSafetyPrompt());

        // ── Built-in Skills ──
        AppendEmbeddedSkills(result);
        AppendOutputLanguageDirective(result);
        CaptureSkeletonReceipt();
        return SessionRouter.TransformPrompt(result.ToString());
    }

    /// <summary>
    /// Injects the <see cref="WithTools"/> / <see cref="WithQueryTools"/> <c>promptContext</c> text
    /// (if any) as a "Custom Tools" section so the Agent knows when and how to use them.
    /// </summary>
    private void AppendCustomToolsSection(StringBuilder result)
    {
        if (_customToolPrompt.Length == 0) return;
        result.AppendLine("## Custom Tools");
        result.AppendLine();
        result.AppendLine(_customToolPrompt.ToString().TrimEnd());
        result.AppendLine();
    }

    private void AppendOutputLanguageDirective(StringBuilder result)
    {
        if (_outputLanguage is null) return;
        var displayName = _outputLanguage.Value.GetDisplayName();
        var langCode = _outputLanguage.Value.ToLanguageCode();
        result.AppendLine();
        result.AppendLine("## Output Language");
        result.AppendLine();
        result.AppendLine($"> **Always use {displayName} ({langCode}) for ALL output**, including:");
        result.AppendLine($"> - Every conversational reply to the user.");
        result.AppendLine($"> - The `prompt` argument of `RequestSelection` and the `description` argument of `RequestConfirmation`.");
        result.AppendLine($"> - Any human-readable text embedded inside tool call arguments.");
        result.AppendLine($"> This rule overrides any language implied by the source material or documentation.");
    }

    /// <summary>
    /// Renders the framework's own context blocks: its enums, its component interfaces and its components.
    /// </summary>
    /// <param name="language">The language to render descriptions in.</param>
    /// <returns>The Markdown blocks, concatenated.</returns>
    /// <remarks>
    /// The set of types is the tree's <c>Framework/</c> directories rather than a hand-kept list, so a framework
    /// type that gains an <c>[AgentContext]</c> shows up here without anyone remembering to add it.
    /// </remarks>
    public string ProvideFrameworkContext(AgentLanguages language = AgentLanguages.English)
    {
        var result = new StringBuilder();
        var root = AIContextTreeRegistry.FrameworkRoot;

        foreach (var name in TreeTypeNames($"{root}/Enums"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetEnumContext(t, language));
        }
        foreach (var name in TreeTypeNames($"{root}/Interfaces"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetInterfaceContext(t, language));
        }
        foreach (var kind in AIContextDirectory.Shared.List($"{root}/Components"))
        {
            if (kind.Kind != AIContextNodeKind.Directory) continue;

            foreach (var name in TreeTypeNames($"{root}/Components/{kind.Name}"))
            {
                if (AgentTypeResolver.ResolveType(name) is { } t)
                    result.AppendLine(AgentContextCollector.GetClassContext(t, language));
            }
        }

        return result.ToString();
    }

    /// <summary>Renders the developer-registered types' context, each in the language it was registered under.</summary>
    public string ProvideCustomerContext()
    {
        var result = new StringBuilder();

        foreach (var kvp in CustomerEnums)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetEnumContext(framework, kvp.Key));
            }
        }
        foreach (var kvp in CustomerInterfaces)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetInterfaceContext(framework, kvp.Key));
            }
        }
        foreach (var kvp in CustomerComponents)
        {
            foreach (var framework in kvp.Value)
            {
                result.AppendLine(AgentContextCollector.GetClassContext(framework, kvp.Key));
            }
        }

        return result.ToString();
    }

    private WorkflowAgentToolkit? _toolkit;

    /// <summary>
    /// The call ledger of the scope that spawned this one, or <c>null</c> when this scope owns the session's
    /// tool-call allowance. Set by the sub-agent subsystem while it assembles a child, before the child's
    /// toolkit is built.
    /// <para>
    /// Chaining rather than copying, because a copy taken at spawn time would freeze the parent's spend: a
    /// second child spawned a minute later would be measured against a stale number and the tree's total
    /// would exceed the allowance without any counter noticing.
    /// </para>
    /// </summary>
    internal ToolCallLedger? ParentLedger { get; set; }

    /// <summary>
    /// The scope's <see cref="WorkflowAgentToolkit"/>, providing MAF-compatible <see cref="AITool"/>
    /// instances for full operational control over the scoped tree.
    /// <para>
    /// There is exactly one toolkit per scope, created on first use. It owns mutable state — the call
    /// ledger the budgets are enforced against and the state tracker behind
    /// <c>GetChangesSinceSnapshot</c> — so handing out a fresh instance per call would silently give
    /// each caller its own budget and its own snapshot history.
    /// </para>
    /// </summary>
    public WorkflowAgentToolkit CreateToolkit()
    {
        EnsureScopedTools();
        return _toolkit ??= new WorkflowAgentToolkit(this, ParentLedger);
    }

    /// <summary>
    /// Materializes the <see cref="IAgentToolProvider"/> instances registered in the tree's graph scope into
    /// this scope's custom-tool groups.
    /// <para>
    /// Runs once, before the first toolkit or prompt is built, so the contributed tools follow the ordinary
    /// custom-tool path: tracked wrapping, budgets, sub-agent grants and prompt guidance all apply. A spawned
    /// child skips this — its parent's <c>GrantCustomToolsTo</c> already handed down the granted subset.
    /// </para>
    /// </summary>
    internal void EnsureScopedTools()
    {
        if (scopedToolsMaterialized || isSpawnedChild) return;

        var providers = AgentServiceLookup.All<IAgentToolProvider>(Tree);
        if (providers.Count == 0) return;

        foreach (var provider in providers)
        {
            var tools = provider.CreateTools();
            if (tools is null || tools.Count == 0) continue;

            if (provider.QueryOnly) WithQueryTools(provider.PromptContext, [.. tools]);
            else WithTools(provider.PromptContext, [.. tools]);
        }

        // 任一 provider 抛错时不置位：下一次调用还会重试，而不是把半份工具面当成完整结果。
        scopedToolsMaterialized = true;
    }

    /// <summary>
    /// Returns media limits with the transcoder registered in the tree's graph scope filled in when
    /// <paramref name="options"/> has none. An explicit <see cref="AgentMediaOptions.Transcoder"/> wins.
    /// </summary>
    /// <param name="options">The options to use, or <see langword="null"/> for the shipped defaults.</param>
    /// <returns>The options with a transcoder when one could be resolved; otherwise the input unchanged.</returns>
    public AgentMediaOptions CreateMediaOptions(AgentMediaOptions? options = null)
    {
        options ??= AgentMediaOptions.CreateDefault();
        if (options.Transcoder is null)
            options.Transcoder = AgentServiceLookup.Get<IAgentMediaTranscoder>(Tree);
        return options;
    }

    /// <summary>
    /// Asks the compiled run that owns <paramref name="context"/> to stop, when this scope started it through
    /// <c>StartCompiledWorkflow</c> or <c>ContinueCompiledWorkflow</c>.
    /// </summary>
    /// <param name="context">The run's session — the object the host's session configuration received.</param>
    /// <returns>
    /// <see langword="true"/> when a background run was found and its cancellation was requested;
    /// <see langword="false"/> for a run this scope does not hold, such as the synchronous
    /// <c>RunCompiledWorkflow</c> entry, whose lifetime belongs to the tool call waiting on it.
    /// </returns>
    /// <remarks>
    /// The handle-taking <c>StopCompiledRun</c> tool is the Agent's own way in. A host UI that never saw the
    /// handle — because the Agent started the run — has only the session it configured, so this is the seam that
    /// lets its run manager stop that task without inventing a handle.
    /// </remarks>
    public bool TryStopRun(IRuntimeContext context)
    {
        if (context is null) return false;
        return CreateToolkit().TryStopRun(context);
    }

    /// <summary>
    /// Convenience method: returns all tools ready for use with <c>ChatOptions.Tools</c> or
    /// <c>AsAIAgent(tools: ...)</c>.
    /// <para>
    /// Prefer <see cref="CreateContextProvider"/> when the tool set must follow the scope's state: this
    /// snapshot is computed once and does not pick up later registrations.
    /// </para>
    /// </summary>
    public IList<AITool> ProvideTools() => CreateToolkit().CreateTools();

    /// <summary>
    /// Convenience method: returns only the tools in the given
    /// <see cref="WorkflowToolCategory"/> flags. Use this to shrink the tool surface exposed to
    /// the LLM (lower token cost, better tool-selection accuracy). Custom tools registered via
    /// <see cref="WithTools"/> are always included.
    /// </summary>
    public IList<AITool> ProvideTools(WorkflowToolCategory categories) => CreateToolkit().CreateTools(categories);

    // ── Dynamic context (per-invocation prompt + tool surface) ──────────────

    private long _version;

    /// <summary>
    /// Monotonic version of everything this scope can be configured with. Every setter that changes what
    /// the Agent is shown advances it, so a context provider caching on it re-renders exactly when
    /// something actually changed.
    /// </summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>
    /// Attached skill scope, or <c>null</c> when skills are not under dynamic management. Set by
    /// <see cref="WithSkills(string)"/> or <see cref="WithSkills(SkillScope)"/>.
    /// <para>
    /// Whichever side is attached second owns the embedded corpus: a skeleton rendered before this call
    /// already carries it, so the subsystem contributes the difference instead of repeating it. The
    /// documented host order — configure everything, <i>then</i> build the skeleton — puts the corpus here.
    /// </para>
    /// </summary>
    public SkillScope? Skills { get; private set; }

    /// <summary>
    /// Attached MCP scope, or <c>null</c> when no MCP servers are wired. Set by
    /// <see cref="WithMcps"/>. Its loaded tools join the Agent's tool set on every turn, wrapped like
    /// the built-in tools so they take part in call accounting, UI-thread marshalling and dirty marking.
    /// </summary>
    public McpScope? Mcp { get; private set; }

    /// <summary>
    /// Attached sub-agent scope, or <c>null</c> when this Agent may not spawn sub-agents. Set by
    /// <see cref="WithSubAgents"/>. When attached, five tools that dispatch, wait for, inspect and cancel
    /// child agents join the Agent's tool set on every turn, wrapped like the built-in tools so each spawn
    /// they make is charged to this scope's ledger.
    /// </summary>
    public SubAgentScope? SubAgents { get; private set; }

    private readonly List<Func<WorkflowAgentScope, AIContextProvider>> _contextProviderFactories = [];

    /// <summary>
    /// Identifies this scope for the context provider's session-state key. Two providers of the same type
    /// attached to one agent must not share a key, and a scope's tree is what makes it distinct.
    /// </summary>
    internal string StateDiscriminator { get; } =
        tree is IRuntimeIdentifiable identifiable && !string.IsNullOrEmpty(identifiable.RuntimeId)
            ? identifiable.RuntimeId
            : Guid.NewGuid().ToString("N");

    /// <summary>
    /// Brings skills under dynamic management: they are discovered from <paramref name="rootPath"/> — a
    /// directory of Agent Skills folders, resolved against the application base directory when relative —
    /// and can be switched on or off at any point, by the host or by the Agent.
    /// <para>
    /// Calling this also moves the library's own embedded prompt documents into the same skill list, so
    /// they become individually switchable too. They stay injected in full while enabled: the switchable
    /// form does not thin them out.
    /// </para>
    /// </summary>
    /// <param name="rootPath">Root directory containing the skill folders.</param>
    public WorkflowAgentScope WithSkills(string rootPath)
    {
        var skills = Skills ??= new SkillScope().WithSource(new EmbeddedSkillSource(SystemName));
        ApplySkillScopeSettings(skills);
        // 显式根目录先入，graph scope 里的源后入：同名技能仍由宿主的显式来源拥有。
        skills.WithSkillRoot(rootPath);
        AttachScopedSkillSources(skills);
        skills.Refresh();
        return AttachSkillProvider();
    }

    /// <summary>
    /// Brings skills under dynamic management using only the <see cref="ISkillSource"/> instances registered
    /// in the tree's graph scope, plus the library's embedded prompt documents.
    /// </summary>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope WithSkills()
    {
        var skills = Skills ??= new SkillScope().WithSource(new EmbeddedSkillSource(SystemName));
        ApplySkillScopeSettings(skills);
        AttachScopedSkillSources(skills);
        skills.Refresh();
        return AttachSkillProvider();
    }

    /// <summary>
    /// Attaches an already-built <see cref="SkillScope"/>. Use it to share one skill data layer between
    /// scopes, or to supply custom <see cref="ISkillSource"/> instances only.
    /// </summary>
    public WorkflowAgentScope WithSkills(SkillScope skills)
    {
        Skills = skills ?? throw new ArgumentNullException(nameof(skills));
        ApplySkillScopeSettings(Skills);
        AttachScopedSkillSources(Skills);
        return AttachSkillProvider();
    }

    private void ApplySkillScopeSettings(SkillScope skills)
    {
        // Bind the skill list to the same thread the components are bound to, so a host can bind
        // Status.Skills directly.
        skills.WithSynchronizationContext(UIContext);
        // The skill subsystem renders in whatever language it is told, and the scope owns that choice.
        skills.WithPromptLanguage(_defaultLanguage);
    }

    private void AttachScopedSkillSources(SkillScope skills)
    {
        if (scopedSkillSourcesApplied) return;

        var sources = AgentServiceLookup.All<ISkillSource>(Tree);
        if (sources.Count == 0) return;

        scopedSkillSourcesApplied = true;
        foreach (var source in sources)
            skills.WithSource(source);
    }

    /// <summary>
    /// Builds the skill subsystem's provider and wires the corpus's ownership.
    /// <para>
    /// A host may have rendered the static skeleton before calling <c>WithSkills</c>, in which case that
    /// skeleton already carries the embedded corpus and the skill subsystem must not carry it again — the
    /// model would read all seven documents twice. The skeleton is a string the host has already taken, so
    /// there is nothing to re-render; the subsystem is told what the prompt already says and contributes
    /// the difference instead (which skills have since been switched off).
    /// </para>
    /// </summary>
    private WorkflowAgentScope AttachSkillProvider()
    {
        _skillProvider = Skills!.CreateContextProvider(SharedTools, Pipeline, _embeddedSkillsFrozenIntoPrompt);
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Whether any prompt this scope built has carried the embedded skill corpus. Sticky: the string was
    /// handed to a host, and re-rendering cannot un-say it.
    /// </summary>
    private bool _embeddedSkillsFrozenIntoPrompt;

    private AIContextProvider? _skillProvider;
    private AIContextProvider? _mcpProvider;
    private AIContextProvider? _subAgentProvider;

    /// <summary>
    /// The tool seam every source this scope composes is given, so a tool from MCP or a skill is gated,
    /// counted and reported exactly like a built-in one.
    /// <para>
    /// One shared instance, not a copy per source: separate seams would mean separate call counters, and
    /// the budgets would stop being budgets. It reads the scope live, so a <c>With*</c> call made after a
    /// subsystem was attached still governs that subsystem's tools.
    /// </para>
    /// </summary>
    private ToolPipeline SharedTools => CreateToolkit().Tools;

    // ── Event pipeline ──────────────────────────────────────────────────────

    private AgentPipeline? _pipeline;
    private int _treeBoundStageCount;
    private AgentTranscript? _transcript;
    private VeloxDev.AI.Sessions.AgentSessionRouter? _sessionRouter;

    /// <summary>The session seam: observers, interceptors, stores and audits resolved from the graph scope.</summary>
    internal VeloxDev.AI.Sessions.AgentSessionRouter SessionRouter
        => _sessionRouter ??= VeloxDev.AI.Sessions.AgentSessionRouter.Create(this);

    /// <summary>
    /// The conversation this scope reports into, once <see cref="WithTranscript"/> has attached one.
    /// A host binds this instead of writing its own run loop.
    /// </summary>
    public AgentTranscript? Transcript => _transcript;

    /// <summary>
    /// The scope's event chain: every tool call, every fragment of text, every piece of reasoning, and the
    /// turn boundaries. Composed on first use and shared, so a host subscribes once.
    /// <para>
    /// Attach the pipeline to the agent with <c>agent.AsBuilder().UseAgentPipeline(scope.Pipeline).Build()</c>
    /// — the framework's own middleware slot, which is what lets a host keep calling
    /// <c>RunAsync</c> / <c>RunStreamingAsync</c> unchanged.
    /// </para>
    /// </summary>
    public AgentPipeline Pipeline
    {
        get
        {
            if (_pipeline is not null) return _pipeline;

            var pipeline = new AgentPipeline { SessionRouter = SessionRouter };
            var treeBound = BuildTreeBoundStages();
            foreach (var stage in treeBound)
                pipeline.Use(stage);
            _treeBoundStageCount = treeBound.Count;

            _pipeline = pipeline;
            return _pipeline;
        }
    }

    // 这些阶段绑定当前树或当前 toolkit；换树时整段重建，宿主在 Pipeline 上追加的阶段留在尾部。
    private List<IAgentPipelineStage> BuildTreeBoundStages()
    {
        // The text stage is always present, even with no conversation attached yet: this getter is
        // reached by anything that composes a subsystem, so a host that attaches its transcript
        // afterwards would otherwise end up with a chain that can never feed it. The stage asks for the
        // transcript per event and no-ops while there is none.
        //
        // Text first, then tools — and the order is load-bearing rather than cosmetic. The text stage
        // holds the tail of the open entry between flushes, and a tool call closes that entry, so the
        // tail must be written before the tool stage reaches AddToolCall: otherwise it lands in the
        // entry the tool call opened, under the tool call rather than before it.
        var stages = new List<IAgentPipelineStage>
        {
            new TextPipeline(() => _transcript, () => UIContext),
            SharedTools,
            CreateToolkit().CreateAccountingStage(),
            new TokenUsageStage(this),
        };

        // 宿主阶段排在框架阶段之后：它们只观察经过内置处理的事件，无法改变计数、转写或门禁的行为。
        stages.AddRange(AgentServiceLookup.All<IAgentPipelineStage>(Tree));
        return stages;
    }

    /// <summary>
    /// Attaches a conversation for the scope to report into, and wires the stages that maintain it.
    /// <para>
    /// One call replaces the run loop a host would otherwise write: after this,
    /// <see cref="AgentTranscript.Entries"/> is the conversation, in order, with the model's reasoning kept
    /// beside its answers rather than folded into them.
    /// </para>
    /// </summary>
    public WorkflowAgentScope WithTranscript(AgentTranscript transcript)
    {
        if (transcript is null) throw new ArgumentNullException(nameof(transcript));
        if (ReferenceEquals(_transcript, transcript)) return this;

        if (_transcript is not null)
            throw new InvalidOperationException(
                "This scope already reports into a transcript. Attach one scope per conversation, or clear the existing transcript.");

        _transcript = transcript;
        return this;
    }

    /// <summary>
    /// The Agent-facing skill tools, bound to this scope's skill set and prompt language. The language
    /// is taken from <see cref="WithPromptLanguage"/> so a skill's text is read in the same language the
    /// rest of the prompt is written in.
    /// </summary>
    /// <exception cref="InvalidOperationException">No skill scope is attached — call <see cref="WithSkills(string)"/> first.</exception>
    public SkillAgentToolkit CreateSkillToolkit()
    {
        if (Skills is null)
            throw new InvalidOperationException($"{nameof(WithSkills)} must be called before {nameof(CreateSkillToolkit)}().");
        return new SkillAgentToolkit(Skills) { Language = _defaultLanguage };
    }

    /// <summary>The language the Agent's prompt is written in, set by <see cref="WithPromptLanguage"/>.</summary>
    public AgentLanguages PromptLanguage => _defaultLanguage;

    /// <summary>
    /// Attaches the MCP scope whose servers this Agent may use. Loaded server tools become part of the
    /// per-turn tool set, so loading or unloading a server takes effect on the next turn without
    /// rebuilding the agent.
    /// </summary>
    public WorkflowAgentScope WithMcps(McpScope mcp)
    {
        Mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));

        // MCP self-service gates itself against the same confirmation handler the workflow tools use, so
        // an approval is configured once. The delegate resolves lazily, which keeps registration order in
        // the fluent chain irrelevant. A handler set directly on the MCP scope is replaced by this.
        mcp.WithConfirmationHandler(ResolveConfirmationAsync);
        // And the same policy, for the one question a rule about a tool cannot answer: adding a server from a
        // local package installs software while an Http endpoint does not, and that difference lives in the
        // arguments rather than in the tool's name.
        mcp.PermissionCheck = invocation => EffectivePermission.Evaluate(invocation);
        // Same UI thread as the components: the MCP status list is meant to be bound by the host.
        mcp.WithSynchronizationContext(UIContext);

        // graph scope 的服务器提供者先并入，再建 provider：MCP 的 provider 在创建时冻结注册表。
        var extraServers = new List<McpServerConfiguration>();
        foreach (var provider in AgentServiceLookup.All<IMcpServerProvider>(Tree))
            extraServers.AddRange(provider.GetServers());
        if (extraServers.Count > 0) mcp.WithServers([.. extraServers]);

        // Composed with this scope's policy, so MCP-sourced tools join the same budgets and callbacks.
        // Without it the subsystem would fall back to marshalling only, and its calls would go uncounted.
        _mcpProvider = mcp.CreateContextProvider(SharedTools, Pipeline);

        BumpVersion();
        return this;
    }

    /// <summary>
    /// Attaches the sub-agent subsystem using the <see cref="ISubAgentAgentFactory"/> registered in the
    /// tree's graph scope.
    /// </summary>
    /// <returns>This scope.</returns>
    /// <exception cref="InvalidOperationException">No factory is registered.</exception>
    public WorkflowAgentScope WithSubAgents()
    {
        var factory = AgentServiceLookup.Get<ISubAgentAgentFactory>(Tree)
            ?? throw new InvalidOperationException(
                "No ISubAgentAgentFactory is registered in the tree's graph scope. " +
                "Register one, or call WithSubAgents(SubAgentScope).");

        return WithSubAgents(SubAgentScope.FromFactory(factory));
    }

    /// <summary>
    /// Attaches the sub-agent subsystem, which lets this Agent dispatch child agents of its own and hand
    /// each one the capabilities it needs.
    /// <para>
    /// The parent's capability is the ceiling by construction: every request a spawn carries is intersected
    /// with what this scope actually has, and whatever is dropped is reported back in the spawn's own
    /// result, so the child cannot come away believing it holds something it was refused. A spawn that asks
    /// for nothing gets everything this scope currently offers — the same tools, skills and MCP servers,
    /// including the ability to dispatch in turn.
    /// </para>
    /// <para>
    /// <paramref name="subAgents"/> must have been built with a factory that can produce an agent for a
    /// given child scope — see <see cref="SubAgentScope.ForClient"/>. The subsystem never touches a chat
    /// client of its own; the host owns that.
    /// </para>
    /// </summary>
    public WorkflowAgentScope WithSubAgents(SubAgentScope subAgents)
    {
        SubAgents = subAgents ?? throw new ArgumentNullException(nameof(subAgents));

        // Hand the subsystem this scope rather than the other way round: it reads the parent's real
        // capabilities to narrow against, and the parent's ledger to charge to, and neither exists until
        // the scope it belongs to does.
        subAgents.Attach(this);
        subAgents.WithSynchronizationContext(UIContext);

        // Composed with this scope's policy, so each spawn is counted, gated and reported exactly like a
        // built-in call. Without it the subsystem would be invisible to the budget it draws on.
        _subAgentProvider = subAgents.CreateContextProvider(SharedTools, Pipeline);

        BumpVersion();
        return this;
    }

    // ── 框架自带的能力 provider ─────────────────────────────────────────────
    // 这三个是 Agent Framework 自己提供的 AIContextProvider，本模块只是把它们接进组合里，
    // 不复制任何实现。挂上之后它们的工具直接进模型，不经 ToolPipeline。

    private AIContextProvider? _todoProvider;
    private AIContextProvider? _agentModeProvider;
    private AIContextProvider? _compactionProvider;

    /// <summary>
    /// The todo list the Agent keeps its own work in, once <see cref="WithTodoTracking"/> has attached it;
    /// <c>null</c> otherwise. Bind it to show the plan the model is working to.
    /// </summary>
    public TodoProvider? Todo { get; private set; }

    /// <summary>
    /// The operating mode the Agent is in, once <see cref="WithAgentModes"/> has attached it; <c>null</c>
    /// otherwise. A host reads and sets the mode through this to build a mode switch the user can drive.
    /// </summary>
    public AgentModeProvider? AgentMode { get; private set; }

    /// <summary>
    /// Puts the Agent Framework's todo list into play: the model gains its <c>todos_*</c> tools and is told
    /// on every turn what is still outstanding, so a task that outlives one context window keeps its plan.
    /// <para>
    /// Those tools come from the framework's own provider and are deliberately <b>not</b> wrapped the way
    /// the workflow tools are. They neither read nor write the tree, so there is nothing to marshal to the
    /// host thread, nothing to charge to a call budget and nothing to mark dirty — the same treatment
    /// <c>ResetToolCallLimit</c> gets, for the same reason.
    /// </para>
    /// </summary>
    /// <param name="options">Framework options for the todo provider; defaults are used when <c>null</c>.</param>
    /// <seealso cref="Todo"/>
    public WorkflowAgentScope WithTodoTracking(TodoProviderOptions? options = null)
    {
        Todo = new TodoProvider(options ?? new TodoProviderOptions());
        _todoProvider = Todo;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Puts the Agent Framework's operating modes into play: the model gains the <c>mode_set</c> and
    /// <c>mode_get</c> tools and is told how to behave in each mode. Which modes exist, and which one the
    /// Agent starts in, is the host's choice — see <see cref="AgentModeProviderOptions.Modes"/>.
    /// </summary>
    /// <param name="options">The modes and their instructions. Required: there is no useful default set.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <c>null</c>.</exception>
    /// <seealso cref="AgentMode"/>
    public WorkflowAgentScope WithAgentModes(AgentModeProviderOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));

        AgentMode = new AgentModeProvider(options);
        _agentModeProvider = AgentMode;
        BumpVersion();
        return this;
    }

    /// <summary>
    /// Bounds how much conversation the model carries. Once the history approaches the model's input budget
    /// the oldest tool results are summarised up, and past the next threshold the oldest turns are dropped —
    /// so a long editing session degrades instead of failing outright. Nothing happens while it fits.
    /// <para>
    /// The two numbers are facts about the host's model, not about this scope: the strategy divides the
    /// difference to decide when to act, so pass the real context window and output cap rather than a guess.
    /// </para>
    /// </summary>
    /// <param name="maxContextWindowTokens">The model's total context window, in tokens.</param>
    /// <param name="maxOutputTokens">The most the model may generate per response, in tokens.</param>
    public WorkflowAgentScope WithContextCompaction(int maxContextWindowTokens, int maxOutputTokens)
    {
        CreateCompactionProvider(maxContextWindowTokens, maxOutputTokens);
        BumpVersion();
        return this;
    }

    private bool compactionPolicyResolved;

    // 宿主没调 WithContextCompaction 时，图作用域的策略可以补上模型的两个预算。
    private void EnsureCompactionFromPolicy()
    {
        if (_compactionProvider is not null || compactionPolicyResolved) return;

        foreach (var policy in AgentServiceLookup.All<IAgentContextCompactionPolicy>(Tree))
        {
            if (!policy.TryGetLimits(out var maxContextWindowTokens, out var maxOutputTokens)) continue;

            compactionPolicyResolved = true;
            CreateCompactionProvider(maxContextWindowTokens, maxOutputTokens);
            return;
        }
    }

    private void CreateCompactionProvider(int maxContextWindowTokens, int maxOutputTokens)
    {
        // 整个 Microsoft.Agents.AI.Compaction 命名空间都标着 [Experimental]（MAAI001）。把引用圈在这一处是为了
        // 让诊断只落在本库内：宿主用上面两个整数配置，自己永远不必写出那个实验类型名。
#pragma warning disable MAAI001
        _compactionProvider = new CompactionProvider(
            new ContextWindowCompactionStrategy(
                maxContextWindowTokens,
                maxOutputTokens,
                ContextWindowCompactionStrategy.DefaultToolEvictionThreshold,
                ContextWindowCompactionStrategy.DefaultTruncationThreshold),
            $"{nameof(CompactionProvider)}:{StateDiscriminator}",
            null);
#pragma warning restore MAAI001
        compactionPolicyResolved = true;
    }

    /// <summary>
    /// Adds a factory for an additional context provider. Factories run once, from
    /// <see cref="CreateContextProviders"/>, in registration order; the framework chains the resulting
    /// providers so each sees the context built by the previous one.
    /// <para>
    /// Use this to contribute prompt text or tools of your own alongside the scope's. Do not contribute
    /// tool names the scope already provides — the framework unions tool lists without deduplicating.
    /// </para>
    /// </summary>
    /// <param name="factory">Receives this scope and returns a provider.</param>
    public WorkflowAgentScope WithContextProvider(Func<WorkflowAgentScope, AIContextProvider> factory)
    {
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        _contextProviderFactories.Add(factory);
        return this;
    }

    /// <summary>
    /// Creates the scope's context provider — the object that renders the current skills, prompt text and
    /// full tool set on every invocation. Attach it through
    /// <c>ChatClientAgentOptions.AIContextProviders</c>.
    /// </summary>
    public AIContextProvider CreateContextProvider() => new WorkflowAgentContextProvider(this);

    /// <summary>
    /// Creates every context provider to attach: compaction when the host asked for it, then this scope's
    /// own, then one per attached subsystem, then one per factory registered with
    /// <see cref="WithContextProvider"/>. Pass the result to
    /// <c>ChatClientAgentOptions.AIContextProviders</c>.
    /// <para>
    /// The order is fixed rather than the order the host attached things in, because the framework
    /// concatenates what providers contribute — so the sequence of <c>WithSkills</c> and
    /// <c>WithMcps</c> calls would otherwise decide how the prompt reads.
    /// </para>
    /// </summary>
    public IReadOnlyList<AIContextProvider> CreateContextProviders()
    {
        EnsureScopedTools();
        EnsureCompactionFromPolicy();
        var providers = new List<AIContextProvider>();

        // 压缩排最前：它重写的是消息历史，排在它之后的切片应该看到裁剪过的版本，而不是完整的。
        if (_compactionProvider is not null) providers.Add(_compactionProvider);

        providers.Add(CreateContextProvider());
        if (_skillProvider is not null) providers.Add(_skillProvider);
        if (_mcpProvider is not null) providers.Add(_mcpProvider);
        // 子代理名册排在自我描述之后、todo 之前：它是上下文（现在有谁在跑），不是行为指令。
        if (_subAgentProvider is not null) providers.Add(_subAgentProvider);
        // 框架自带的行为脚手架排在上下文来源之后，与宿主挂载的先后无关：提示读起来始终是「先上下文、后指令」。
        if (_todoProvider is not null) providers.Add(_todoProvider);
        if (_agentModeProvider is not null) providers.Add(_agentModeProvider);
        foreach (var factory in _contextProviderFactories) providers.Add(factory(this));

        // graph scope 注册的工厂排最后：它们看到的是前面所有 provider 叠加后的上下文。
        foreach (var factory in AgentServiceLookup.All<IAgentContextProviderFactory>(Tree))
            providers.Add(factory.Create(this));

        // 用户身份等每用户上下文排最后：它不改变指令结构，只补充事实。没有 provider 时不挂空 provider，
        // 否则宿主按数量断言 context provider 的既有行为会被改变。
        if (AgentServiceLookup.All<IAgentUserContextProvider>(Tree).Count > 0)
            providers.Add(new VeloxDev.AI.Sessions.UserContextAgentProvider(Tree, SessionRouter));

        return providers;
    }

    // ── 能力包络：骨架之后每轮补的那一块 ──────────────────────────────────────
    //
    // 骨架（ProvideProgressiveContextPrompt）是「调用那一刻的快照」，宿主把它冻进 ChatOptions.Instructions
    // 之后就不再变。而本 scope 的 Version 会在二十多处配置变更时自增，那些变更全都只喂给那个冻住的字符串。
    // 于是模型会拿着过期的自我描述工作：宿主在 agent 造好之后调 SetPermissionMode(...)，模型仍按旧挡位行事。
    //
    // 这一块补的就是那个差。它只讲「现在能做什么」，不讲框架是什么（骨架的事）、也不讲图长什么样
    // （ListNodes 渐进披露的事）。它必须由一个专用廉价渲染器产出 —— 骨架一次分配 870 KB，是框架每轮
    // 基线的十九倍，任何情况下都不能每轮跑。

    private readonly StringBuilder _envelopeScratch = new();
    private readonly object _envelopeGate = new();
    private long _envelopeKey = -1;
    private string? _envelope;

    /// <summary>
    /// What the skeleton was rendered from, or <c>null</c> until a skeleton is built. The envelope repairs
    /// only what has drifted since, which is what keeps a section from being said twice: the skeleton
    /// already carries the safety policy, the registered-type catalogue and the custom-tool guidance, and
    /// repeating any of them verbatim costs tokens and attention without adding a fact.
    /// </summary>
    private SkeletonReceipt? _skeletonReceipt;

    /// <summary>
    /// The state a built prompt captured. Every field records something that only ever grows or moves on a
    /// configuration change, so comparing a field against the live value answers "has this section gone
    /// stale?" without holding on to the 57 KB of text itself.
    /// </summary>
    private sealed class SkeletonReceipt
    {
        /// <summary>The permission mode whose policy the skeleton spelled out.</summary>
        public AgentPermissionMode PermissionMode;

        /// <summary>
        /// The policy revision the skeleton was written at. A mode is not the only thing that moves: the host
        /// can add a <c>Deny</c> rule after the skeleton was rendered, and a model still reading the old
        /// policy would be told a tool is fine that the host has since forbidden.
        /// </summary>
        public long PermissionRevision;

        /// <summary>Length of that mode's host override, or -1 when it had none.</summary>
        public int SafetyOverrideLength;

        /// <summary>The output language the skeleton directed, or -1 when none was set.</summary>
        public int OutputLanguage;

        /// <summary>How much custom-tool guidance the skeleton carried.</summary>
        public int CustomToolPromptLength;

        /// <summary>The registered-type full names the skeleton listed, per category.</summary>
        public HashSet<string> Enums = [];
        public HashSet<string> Interfaces = [];
        public HashSet<string> Components = [];
        public HashSet<string> Data = [];
    }

    /// <summary>
    /// Records what the prompt just built carried, so the envelope can tell what has drifted.
    /// <para>
    /// This assumes the string this call returned is the one the model is given — which is how both callers
    /// are documented to be used (<c>ChatOptions.Instructions</c>). Rendering a skeleton for any other
    /// purpose (a preview pane, a log, a different agent) makes the envelope treat it as already delivered
    /// and stay quiet about the sections it contained. Attach the skeleton to the agent you are describing,
    /// or accept the envelope will consider its content stated.
    /// </para>
    /// </summary>
    private void CaptureSkeletonReceipt()
    {
        _skeletonReceipt = new SkeletonReceipt
        {
            PermissionMode = _permission.Mode,
            PermissionRevision = PermissionRevision,
            SafetyOverrideLength = OverrideLengthFor(_permission.Mode),
            OutputLanguage = _outputLanguage.HasValue ? (int)_outputLanguage.Value : -1,
            CustomToolPromptLength = _customToolPrompt.Length,
            Enums = CollectTypeNames(CustomerEnums),
            Interfaces = CollectTypeNames(CustomerInterfaces),
            Components = CollectTypeNames(CustomerComponents),
            Data = CollectTypeNames(CustomerData),
        };
    }

    private static HashSet<string> CollectTypeNames(Dictionary<AgentLanguages, HashSet<Type>> source)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in source.Values)
            foreach (var t in set)
                names.Add(t.FullName ?? t.Name);
        return names;
    }

    private int OverrideLengthFor(AgentPermissionMode mode)
        => _modePromptOverrides.TryGetValue(mode, out var body) ? (body?.Length ?? 0) : -1;

    // 每轮渲染的缓存键：Version、预算档位与当前树的选中集 revision。
    // 档位与选中集都会在 Version 不变时移动 —— 选中集是宿主输入，不是 scope 配置。
    // revision 刻意不进 Version：那会连带让 BuildDynamicTools 重建全部工具包装。
    // 三段位不重叠（版本与 revision 各 24 位、档位 3 位），现实运行中不会碰撞。
    internal long ContextKey
    {
        get
        {
            var version = Version & 0xFFFFFFL;
            var revision = WorkflowAgentSelection.RevisionFor(Tree) & 0xFFFFFFL;
            var band = (long)(UsageBand() & 0x7);

            return unchecked((version << 32) | (revision << 8) | band);
        }
    }

    /// <summary>
    /// How close this run is to any of its call budgets, as 0–5: 0 while there is headroom, 4 once past 80%
    /// of a cap, 5 once a cap is spent. Bands rather than raw counts because a raw count changes on every
    /// tool call, which would make the rendered text differ every turn and put a string on the per-turn
    /// path for no new information — a warning is worth acting on, a counter ticking up is not.
    /// </summary>
    private int UsageBand()
    {
        var (toolCalls, readCalls, writeCalls) = CreateToolkit().CallUsage;
        return Math.Max(
            Math.Max(BandFor(toolCalls, MaxToolCalls),
                Math.Max(BandFor(readCalls, MaxReadToolCalls), BandFor(writeCalls, MaxWriteToolCalls))),
            BandFor(TotalTokens, MaxTokens));
    }

    /// <summary>0–5 for one budget: 0 with headroom, 4 past 80% of the cap, 5 once the cap is spent.</summary>
    private static int BandFor(int used, int? cap) => BandFor((long)used, cap);

    /// <summary>0–5 for a long-valued budget.</summary>
    private static int BandFor(long used, int? cap)
    {
        if (!cap.HasValue || cap.Value <= 0) return 0;
        var percent = (int)Math.Min(100L, used * 100 / cap.Value);
        return Math.Min(5, percent / 20);
    }

    /// <summary>
    /// The prompt text this scope contributes on every invocation — the capability envelope.
    /// <para>
    /// Not the skeleton: that belongs to the host, in <c>ChatOptions.Instructions</c>, built once. This is
    /// only the part of the model's self-description that can change while it is running.
    /// </para>
    /// </summary>
    internal string? BuildDynamicInstructions()
    {
        var key = ContextKey;
        if (_envelopeKey == key) return _envelope;

        lock (_envelopeGate)
        {
            if (_envelopeKey != key)
            {
                _envelope = RenderEnvelope();
                _envelopeKey = key;
            }
            return _envelope;
        }
    }

    private string RenderEnvelope()
    {
        var sb = _envelopeScratch;
        sb.Clear();

        sb.AppendLine("## Current Capability State (rendered live, every turn)");
        sb.AppendLine();
        sb.AppendLine("> The prompt above was a snapshot taken at startup. Below is how things stand **now**; where the two disagree, this section wins.");
        sb.AppendLine();

        AppendAgentSelection(sb);
        AppendGates(sb);
        AppendToolSwitches(sb);
        AppendBudgets(sb);

        var receipt = _skeletonReceipt;
        if (receipt is null)
        {
            // No skeleton was ever built, so nothing above has stated any of this and there is nothing to
            // supersede — every section is emitted plainly.
            AppendInteractionSafetyPolicy(sb, supersedes: false);
            AppendOutputLanguageDirective(sb, supersedes: false);
            AppendCustomToolGuidance(sb, fromLength: 0);
            AppendRegisteredTypeDelta(sb, new SkeletonReceipt());
        }
        else
        {
            if (receipt.PermissionMode != _permission.Mode
                || receipt.PermissionRevision != PermissionRevision
                || receipt.SafetyOverrideLength != OverrideLengthFor(_permission.Mode))
                AppendInteractionSafetyPolicy(sb, supersedes: true);

            var outputLanguage = _outputLanguage.HasValue ? (int)_outputLanguage.Value : -1;
            if (receipt.OutputLanguage != outputLanguage)
                AppendOutputLanguageDirective(sb, supersedes: receipt.OutputLanguage >= 0);

            if (receipt.CustomToolPromptLength != _customToolPrompt.Length)
                AppendCustomToolGuidance(sb, fromLength: receipt.CustomToolPromptLength);

            AppendRegisteredTypeDelta(sb, receipt);
        }

        var text = sb.ToString();
        sb.Clear(); // Hand the buffer back empty; this instance is reused on the next render.
        return text;
    }

    private void AppendAgentSelection(StringBuilder sb)
    {
        var rendered = WorkflowAgentSelection.Render(Tree);
        if (rendered.Length == 0) return;

        sb.Append(rendered);
    }

    private void AppendGates(StringBuilder sb)
    {
        sb.AppendLine("### Gates in force");
        sb.AppendLine();
        sb.AppendLine($"- Running node business code (`ExecuteNode` / `ExecuteNodes` / `BroadcastNode` / `ReverseBroadcastNode`): **{(AllowNodeExecution ? "ALLOWED" : "DENIED")}**");

        sb.AppendLine("- Automatic dirty marking: **ON (unconditional) — the framework marks the tree dirty after every tool call; `MarkDirty` is optional and never required**");

        var commands = AllowedGenericCommands;
        var generic = "- Generic commands (`ExecuteCommandOnNode` / `ExecuteCommandById`): ";
        sb.AppendLine(generic + (commands.Count > 0
            ? $"restricted to {string.Join(", ", commands.OrderBy(c => c, StringComparer.Ordinal))}"
            : "**disabled entirely** (nothing is allowlisted)"));
        sb.AppendLine();
    }

    private void AppendToolSwitches(StringBuilder sb)
    {
        var disabled = DisabledToolNames;

        sb.AppendLine("### Tools switched off by the host");
        sb.AppendLine();
        if (disabled.Count == 0)
        {
            sb.AppendLine("None — every registered tool is available.");
        }
        else
        {
            sb.AppendLine("These are **not offered** to you. Do not attempt to call them, and do not treat their absence as temporary:");
            foreach (var name in disabled.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine($"- `{name}`");
        }
        sb.AppendLine();
    }

    private void AppendBudgets(StringBuilder sb)
    {
        var (toolCalls, readCalls, writeCalls) = CreateToolkit().CallUsage;

        sb.AppendLine("### Call budgets");
        sb.AppendLine();

        // Bypass does not enforce the three call-count caps (WorkflowAgentToolkit.CheckInvocation), so
        // printing "cap 200" there would describe a wall the model cannot hit. The token line keeps its
        // normal rendering: it is the one budget Bypass still applies.
        if (_permission.Mode == AgentPermissionMode.Bypass)
        {
            sb.AppendLine("- Tool calls / read-only (query) calls / mutating calls: **not enforced in Bypass mode**");
        }
        else
        {
            AppendBudgetLine(sb, "Tool calls", toolCalls, MaxToolCalls);
            AppendBudgetLine(sb, "Read-only (query) calls", readCalls, MaxReadToolCalls);
            AppendBudgetLine(sb, "Mutating calls", writeCalls, MaxWriteToolCalls);
        }

        AppendBudgetLine(sb, "Tokens", TotalTokens, MaxTokens);
        sb.AppendLine();
    }

    /// <summary>
    /// One budget line. The usage figure appears only once the band is non-zero — below that the model has
    /// nothing to act on, and leaving it out is what keeps an idle turn from rendering different text.
    /// </summary>
    private static void AppendBudgetLine(StringBuilder sb, string label, long used, int? cap)
    {
        if (!cap.HasValue)
        {
            sb.AppendLine($"- {label}: no cap");
            return;
        }

        var percent = cap.Value > 0 ? (int)Math.Min(100L, used * 100 / cap.Value) : 0;
        if (percent < 80)
        {
            sb.AppendLine($"- {label}: cap {cap.Value}");
            return;
        }

        var state = percent >= 100
            ? "**spent — no further calls are accepted until it is reset**"
            : "**near the limit**";
        sb.AppendLine($"- {label}: {used}/{cap.Value}, {state}");
    }

    private void AppendInteractionSafetyPolicy(StringBuilder sb, bool supersedes)
    {
        // There is no "no policy" state under modes: every mode has text, Plan included. So the only thing
        // the envelope has to say here is that a frozen policy has moved on.
        if (supersedes)
        {
            sb.AppendLine("### Permission mode or rules changed (replaces the section above)");
            sb.AppendLine();
            sb.AppendLine("> The policy above no longer applies — **the following replaces it**.");
            sb.AppendLine();
        }

        sb.AppendLine(BuildInteractionSafetyPrompt());
    }

    private void AppendOutputLanguageDirective(StringBuilder sb, bool supersedes)
    {
        if (_outputLanguage is null) return;

        if (supersedes)
        {
            sb.AppendLine("### Output language changed (replaces the Output Language section above)");
            sb.AppendLine();
        }
        AppendOutputLanguageDirective(sb);
        sb.AppendLine();
    }

    private void AppendCustomToolGuidance(StringBuilder sb, int fromLength)
    {
        if (_customToolPrompt.Length <= fromLength) return;

        sb.AppendLine("### Guidance for tools registered since startup (the part after the Custom Tools section above)");
        sb.AppendLine();
        sb.AppendLine(_customToolPrompt.ToString(fromLength, _customToolPrompt.Length - fromLength).TrimEnd());
        sb.AppendLine();
    }

    /// <summary>
    /// Types registered after the skeleton was built. The catalogue in the skeleton names every type the
    /// model may meet, and a type registered later would otherwise be invisible until the agent stumbles on
    /// it — <c>GetComponentContext</c> answers 404 for a type it was never told about.
    /// </summary>
    private void AppendRegisteredTypeDelta(StringBuilder sb, SkeletonReceipt receipt)
    {
        var added = new List<string>();
        CollectAdded(added, CustomerEnums, receipt.Enums, "enum");
        CollectAdded(added, CustomerInterfaces, receipt.Interfaces, "interface");
        CollectAdded(added, CustomerComponents, receipt.Components, "component");
        CollectAdded(added, CustomerData, receipt.Data, "data");
        if (added.Count == 0) return;

        sb.AppendLine("### Types registered since startup");
        sb.AppendLine();
        sb.AppendLine("> The catalogue above was a startup snapshot. These were added afterwards and are available now.");
        sb.AppendLine();
        foreach (var line in added) sb.AppendLine(line);
        sb.AppendLine();
    }

    private static void CollectAdded(
        List<string> into, Dictionary<AgentLanguages, HashSet<Type>> source,
        HashSet<string> alreadyListed, string kind)
    {
        foreach (var set in source.Values)
            foreach (var t in set)
            {
                var name = t.FullName ?? t.Name;
                if (alreadyListed.Contains(name)) continue;
                into.Add($"- `{name}` (customer {kind})");
            }
    }

    /// <summary>
    /// The tools this scope offers on every invocation: the built-in workflow tools and the
    /// developer-registered ones, all wrapped so they obey the shared policy.
    /// <para>
    /// A subsystem's tools are <b>not</b> included. Each subsystem contributes its own, which is what
    /// keeps the subsystems usable on their own and keeps this list from having to know about them.
    /// </para>
    /// </summary>
    internal IReadOnlyList<AITool> BuildDynamicTools()
        => [.. CreateToolkit().CreateTools()];

    /// <summary>Advances <see cref="Version"/>, invalidating any provider render cached against it.</summary>
    private void BumpVersion()
    {
        Interlocked.Increment(ref _version);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Appends the library's embedded skill corpus to a statically built prompt — unless skills are under
    /// dynamic management, where the skill subsystem's own provider renders them per turn and appending
    /// them here as well would duplicate the whole corpus.
    /// <para>
    /// Which of the two happens is decided here, by whether a skill scope was attached <i>at this moment</i>
    /// — but the string this went into is one a host freezes into the agent's instructions, so the decision
    /// is not reversible by a later <c>WithSkills</c>. That case is recorded rather than ignored; see
    /// <see cref="AttachSkillProvider"/>.
    /// </para>
    /// </summary>
    private void AppendEmbeddedSkills(StringBuilder result)
    {
        if (Skills is not null) return;
        _embeddedSkillsFrozenIntoPrompt = true;
        result.AppendLine(AgentEmbeddedResources.ReadAllSkills(SystemName).TrimEnd());
        result.AppendLine();
    }

    private void AppendPreloadedComponentSummaries(StringBuilder result)
    {
        void AppendSummary(Type t, AgentLanguages lang)
        {
            var classContexts = AgentContextCollector.GetAgentContext(t, lang);
            var summary = classContexts.Length > 0 ? string.Join(" | ", classContexts) : "*no developer instructions*";
            result.AppendLine($"- `{t.FullName}` — {summary}");
        }

        foreach (var kvp in CustomerEnums)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerInterfaces)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerComponents)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
        foreach (var kvp in CustomerData)
            foreach (var t in kvp.Value) AppendSummary(t, kvp.Key);
    }

    /// <summary>
    /// All mode: full context for framework-built-in data types (Anchor, Offset, Size).
    /// </summary>
    public string ProvideFrameworkDataContext(AgentLanguages language = AgentLanguages.English)
    {
        var result = new StringBuilder();
        foreach (var name in TreeTypeNames($"{AIContextTreeRegistry.FrameworkRoot}/Data"))
        {
            if (AgentTypeResolver.ResolveType(name) is { } t)
                result.AppendLine(AgentContextCollector.GetDataContext(t, language));
        }
        return result.ToString();
    }

    /// <summary>
    /// All mode: full context for developer-registered data types, each in the language it was registered under.
    /// </summary>
    public string ProvideCustomerDataContext()
    {
        var result = new StringBuilder();
        foreach (var kvp in CustomerData)
            foreach (var t in kvp.Value)
                result.AppendLine(AgentContextCollector.GetDataContext(t, kvp.Key));
        return result.ToString();
    }

    /// <summary>
    /// Releases what this scope owns: running sub-agents are cancelled and awaited, and every MCP connection
    /// is torn down (for a locally launched server, its process ends). Safe to call more than once; the
    /// skill scope holds no external resource.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        // 运行作用域归 toolkit 持有；scope 结束时先取消、等后台运行收尾，再释放。
        if (_toolkit is not null)
            await _toolkit.DisposeAsync().ConfigureAwait(false);

        if (SubAgents is { } subAgents)
            await subAgents.DisposeAsync().ConfigureAwait(false);

        if (Mcp is { } mcp)
            await mcp.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Accumulates provider-reported token usage from the run's pipeline events.</summary>
    private sealed class TokenUsageStage(WorkflowAgentScope owner) : IAgentPipelineStage
    {
        public ValueTask OnEventAsync(
            AgentEvent agentEvent, Func<AgentEvent, ValueTask> next, CancellationToken cancellationToken)
        {
            switch (agentEvent)
            {
                case AgentTurnCompleted { Usage: { } usage }:
                    owner.AddUsage(usage);
                    break;
                case AgentUsageReported reported:
                    owner.AddUsage(reported.Usage);
                    break;
            }

            return next(agentEvent);
        }
    }
}
