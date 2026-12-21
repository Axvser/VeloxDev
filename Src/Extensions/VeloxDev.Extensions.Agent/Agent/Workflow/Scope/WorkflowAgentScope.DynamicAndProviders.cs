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
    /// Attached skill scope, or <c>null</c> when no host skills are attached. Set by
    /// <see cref="SetSkills(string)"/> or <see cref="SetSkills(SkillScope)"/>.
    /// </summary>
    public SkillScope? Skills { get; private set; }

    /// <summary>
    /// Attached MCP scope, or <c>null</c> when no MCP servers are wired. Set by
    /// <see cref="SetMcps"/>. Its loaded tools join the Agent's tool set on every turn, wrapped like
    /// the built-in tools so they take part in call accounting, UI-thread marshalling and dirty marking.
    /// </summary>
    public McpScope? Mcp { get; private set; }

    /// <summary>
    /// Attached sub-agent scope, or <c>null</c> when this Agent may not spawn sub-agents. Set by
    /// <see cref="SetSubAgents"/>. When attached, five tools that dispatch, wait for, inspect and cancel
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
    /// Brings host skills under dynamic management: they are discovered from <paramref name="rootPath"/> — a
    /// directory of Agent Skills folders, resolved against the application base directory when relative —
    /// and can be switched on or off at any point, by the host or by the Agent.
    /// </summary>
    /// <param name="rootPath">Root directory containing the skill folders.</param>
    public WorkflowAgentScope SetSkills(string rootPath)
    {
        var skills = Skills ??= new SkillScope();
        ApplySkillScopeSettings(skills);
        // 显式根目录先入，graph scope 里的源后入：同名技能仍由宿主的显式来源拥有。
        skills.SetSkillRoot(rootPath);
        AttachScopedSkillSources(skills);
        skills.Refresh();
        return AttachSkillProvider();
    }

    /// <summary>
    /// Brings skills under dynamic management using only the <see cref="ISkillSource"/> instances registered
    /// in the tree's graph scope.
    /// </summary>
    /// <returns>This scope.</returns>
    public WorkflowAgentScope SetSkills()
    {
        var skills = Skills ??= new SkillScope();
        ApplySkillScopeSettings(skills);
        AttachScopedSkillSources(skills);
        skills.Refresh();
        return AttachSkillProvider();
    }

    /// <summary>
    /// Attaches an already-built <see cref="SkillScope"/>. Use it to share one skill data layer between
    /// scopes, or to supply custom <see cref="ISkillSource"/> instances only.
    /// </summary>
    public WorkflowAgentScope SetSkills(SkillScope skills)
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
        skills.SetSynchronizationContext(UIContext);
        // The skill subsystem renders in whatever language it is told, and the scope owns that choice.
        skills.SetPromptLanguage(Config.PromptLanguage);
    }

    private void AttachScopedSkillSources(SkillScope skills)
    {
        if (scopedSkillSourcesApplied) return;

        var sources = AgentServiceLookup.All<ISkillSource>(Tree);
        if (sources.Count == 0) return;

        scopedSkillSourcesApplied = true;
        foreach (var source in sources)
            skills.SetSource(source);
    }

    /// <summary>Builds the skill subsystem's provider.</summary>
    private WorkflowAgentScope AttachSkillProvider()
    {
        _skillProvider = Skills!.CreateContextProvider(SharedTools, Pipeline, contributeTools: false);
        BumpVersion();
        return this;
    }

    private AIContextProvider? _skillProvider;
    private AIContextProvider? _mcpProvider;
    private AIContextProvider? _subAgentProvider;

    /// <summary>
    /// The tool seam every source this scope composes is given, so a tool from MCP or a skill is gated,
    /// counted and reported exactly like a built-in one.
    /// <para>
    /// One shared instance, not a copy per source: separate seams would mean separate call counters, and
    /// the budgets would stop being budgets. It reads the scope live, so a <c>Set*</c> call made after a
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
    /// The conversation this scope reports into, once <see cref="SetTranscript"/> has attached one.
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

            var pipeline = new AgentPipeline
            {
                SessionRouter = SessionRouter,
                AsyncTasks = isSpawnedChild ? null : _asyncTasks,
            };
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
    public WorkflowAgentScope SetTranscript(AgentTranscript transcript)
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
    /// is taken from <c>Config.PromptLanguage</c> so a skill's text is read in the same language the
    /// rest of the prompt is written in.
    /// </summary>
    /// <exception cref="InvalidOperationException">No skill scope is attached — call <see cref="SetSkills(string)"/> first.</exception>
    public SkillAgentToolkit CreateSkillToolkit()
    {
        if (Skills is null)
            throw new InvalidOperationException($"{nameof(SetSkills)} must be called before {nameof(CreateSkillToolkit)}().");
        return new SkillAgentToolkit(Skills) { Language = Config.PromptLanguage };
    }

    /// <summary>The language the Agent's prompt is written in, from <c>Config.PromptLanguage</c>.</summary>
    public AgentLanguages PromptLanguage => Config.PromptLanguage;

    /// <summary>
    /// Attaches the MCP scope whose servers this Agent may use. Loaded server tools become part of the
    /// per-turn tool set, so loading or unloading a server takes effect on the next turn without
    /// rebuilding the agent.
    /// </summary>
    public WorkflowAgentScope SetMcps(McpScope mcp)
    {
        Mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));

        // MCP self-service gates itself against the same confirmation handler the workflow tools use, so
        // an approval is configured once. The delegate resolves lazily, which keeps registration order in
        // the fluent chain irrelevant. A handler set directly on the MCP scope is replaced by this.
        mcp.SetConfirmationHandler(ResolveConfirmationAsync);
        // And the same policy, for the one question a rule about a tool cannot answer: adding a server from a
        // local package installs software while an Http endpoint does not, and that difference lives in the
        // arguments rather than in the tool's name.
        mcp.PermissionCheck = invocation => EffectivePermission.Evaluate(invocation);
        // Same UI thread as the components: the MCP status list is meant to be bound by the host.
        mcp.SetSynchronizationContext(UIContext);

        // graph scope 的服务器提供者先并入，再建 provider：它们与宿主预注册的服务器一起参与每轮渲染。
        var extraServers = new List<McpServerConfiguration>();
        foreach (var provider in AgentServiceLookup.All<IMcpServerProvider>(Tree))
            extraServers.AddRange(provider.GetServers());
        if (extraServers.Count > 0) mcp.SetServers([.. extraServers]);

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
    public WorkflowAgentScope SetSubAgents()
    {
        var factory = AgentServiceLookup.Get<ISubAgentAgentFactory>(Tree)
            ?? throw new InvalidOperationException(
                "No ISubAgentAgentFactory is registered in the tree's graph scope. " +
                "Register one, or call SetSubAgents(SubAgentScope).");

        return SetSubAgents(SubAgentScope.FromFactory(factory));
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
    public WorkflowAgentScope SetSubAgents(SubAgentScope subAgents)
    {
        SubAgents = subAgents ?? throw new ArgumentNullException(nameof(subAgents));

        // Hand the subsystem this scope rather than the other way round: it reads the parent's real
        // capabilities to narrow against, and the parent's ledger to charge to, and neither exists until
        // the scope it belongs to does.
        subAgents.Attach(this);
        subAgents.SetSynchronizationContext(UIContext);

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
    /// The todo list the Agent keeps its own work in, once <see cref="SetTodoTracking"/> has attached it;
    /// <c>null</c> otherwise. Bind it to show the plan the model is working to.
    /// </summary>
    public TodoProvider? Todo { get; private set; }

    /// <summary>
    /// The operating mode the Agent is in, once <see cref="SetAgentModes"/> has attached it; <c>null</c>
    /// otherwise. A host reads and sets the mode through this to build a mode switch the user can drive.
    /// </summary>
    public AgentModeProvider? AgentMode { get; private set; }

    /// <summary>
    /// Puts the Agent Framework's todo list into play: the model gains its <c>todos_*</c> tools and is told
    /// on every turn what is still outstanding, so a task that outlives one context window keeps its plan.
    /// <para>
    /// Those tools come from the framework's own provider and are gated and marshalled onto the host's
    /// <see cref="SynchronizationContext"/> by <see cref="PermissionGatedAIFunction"/>, but they are
    /// deliberately not wrapped by <see cref="TrackedAIFunction"/>: they neither read nor write the tree, so
    /// there is nothing to charge to a call budget and nothing to mark dirty.
    /// </para>
    /// </summary>
    /// <param name="options">Framework options for the todo provider; defaults are used when <c>null</c>.</param>
    /// <seealso cref="Todo"/>
    public WorkflowAgentScope SetTodoTracking(TodoProviderOptions? options = null)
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
    public WorkflowAgentScope SetAgentModes(AgentModeProviderOptions options)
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
    public WorkflowAgentScope SetContextCompaction(int maxContextWindowTokens, int maxOutputTokens)
    {
        CreateCompactionProvider(maxContextWindowTokens, maxOutputTokens);
        BumpVersion();
        return this;
    }

    private bool compactionPolicyResolved;

    // 宿主没调 SetContextCompaction 时，图作用域的策略可以补上模型的两个预算。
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
    public WorkflowAgentScope SetContextProvider(Func<WorkflowAgentScope, AIContextProvider> factory)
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
    /// <see cref="SetContextProvider"/>. Pass the result to
    /// <c>ChatClientAgentOptions.AIContextProviders</c>.
    /// <para>
    /// The order is fixed rather than the order the host attached things in, because the framework
    /// concatenates what providers contribute — so the sequence of <c>SetSkills</c> and
    /// <c>SetMcps</c> calls would otherwise decide how the prompt reads.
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
        if (_todoProvider is not null) providers.Add(new PermissionGatedContextProvider(_todoProvider, this));
        if (_agentModeProvider is not null) providers.Add(new PermissionGatedContextProvider(_agentModeProvider, this));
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
