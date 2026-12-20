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

public partial class WorkflowAgentScope
{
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
        _skillProvider = Skills!.CreateContextProvider(SharedTools, Pipeline, _embeddedSkillsFrozenIntoPrompt, contributeTools: false);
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
        _mcpProvider = mcp.CreateContextProvider(SharedTools, Pipeline, contributeTools: false);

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
        _subAgentProvider = subAgents.CreateContextProvider(SharedTools, Pipeline, contributeTools: false);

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
}
