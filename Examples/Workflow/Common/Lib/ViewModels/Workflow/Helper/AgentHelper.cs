using Demo.DependencyInjection;
using Microsoft.Agents.AI;
using VeloxDev.AI.Pipelines;
using Microsoft.Extensions.AI;
using OpenAI;
using System;
using System.ClientModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels.Workflow.Helper;

public class AgentHelper() : TreeHelper<TreeViewModel>(200)
{
    private const string EnvironmentVariableName = "API_KEY_DEEPSEEK";
    private const string Endpoint = "https://api.deepseek.com";
    private const string Model = "deepseek-v4-flash";

    // AIAgent rather than ChatClientAgent: the pipeline attaches as agent middleware, and that wrapper is
    // what the host now calls. Nothing here reads a ChatClientAgent-only member.
    public AIAgent? Agent;
    public AgentSession? Session;

    /// <summary>
    /// The conversation the Agent reports into — every turn, its answer, the reasoning behind it, and the
    /// tools it used, in order.
    /// <para>
    /// Maintained by the pipeline rather than by this host: the view binds
    /// <see cref="AgentTranscript.ToMarkdown"/> for a rich panel, or <see cref="AgentTranscript.Entries"/>
    /// to render its own.
    /// </para>
    /// <para>
    /// The reasoning arrives already wrapped in a fenced code block — a Markdown control draws that as a
    /// block of its own, which a bold paragraph shaped like the answer never was. A host that wants another
    /// shape passes <see cref="AgentMarkdownOptions"/> to
    /// <see cref="AgentTranscript.ToMarkdown(AgentMarkdownOptions)"/>; the panel here takes the default.
    /// </para>
    /// </summary>
    public AgentTranscript Transcript { get; } = new();

    // 会话消息在 Agent 的线程上到达；转录只允许 UI 线程写，由 DemoSessionObserver 经这里投递。
    internal SynchronizationContext? UiContext { get; set; }

    internal void Post(Action action)
    {
        var ui = UiContext;
        if (ui is null || ReferenceEquals(ui, SynchronizationContext.Current)) { action(); return; }
        ui.Post(_ => action(), null);
    }

    /// <summary>
    /// Global MCP server loader and status (shared by the Agent and the UI): WorkflowView binds its Status panel,
    /// and the Agent manages servers through McpAgentToolkit (ListMcpServers / LoadMcpServers).
    /// </summary>
    public McpScope Mcp { get; } = new();

    /// <summary>
    /// Configures every run session the Agent starts — the demo points this at the same method the controller's
    /// own Run uses, so an Agent run gets the host's log writer, retry policy, pause gate, checkpoint store and
    /// observer instead of a plainer session.
    /// </summary>
    /// <remarks>
    /// Read at session-creation time rather than copied into the scope, so a session created after the tree was
    /// loaded still sees the configuration this host installed for that tree. A host that never sets it leaves
    /// Agent runs on the library's plain defaults.
    /// </remarks>
    public Action<RuntimeContext>? SessionConfigurator { get; set; }

    /// <summary>MCP server configurations pre-registered by the host (the Agent may only load these, never construct arbitrary ones).
    /// Security model: configuration is fixed once at load time and cannot change afterwards — the Agent can only load/unload/inspect, never reconfigure mid-session.</summary>
    public IReadOnlyList<McpServerConfiguration> McpServers { get; set; } = DemoMcpServers;

    /// <summary>
    /// The sub-agent subsystem: the Agent dispatches background children through it, and each child holds what
    /// this scope holds — handed down whole unless the dispatch named a smaller list — never more than it.
    /// <para>
    /// Created inside <see cref="ProvideAgent"/> rather than here, because it needs the agent scope and the
    /// host's chat client. The factory comes from the tree's graph scope when the host registered one (the
    /// full demo does); the inline client is the fallback. So this is <c>null</c> until <see cref="Install"/>
    /// has run, and again once <see cref="Uninstall"/> has.
    /// </para>
    /// <para>
    /// Read the roster through <see cref="SubAgentScope.Snapshot"/>, not <c>SubAgentScope.Children</c>, from
    /// anywhere but the UI thread.
    /// </para>
    /// </summary>
    public SubAgentScope? SubAgents { get; private set; }

    /// <summary>
    /// The operating modes the Agent may switch between, from the Agent Framework's own mode provider.
    /// <para>
    /// "plan" is the one that earns its keep here: an editing agent that can survey the graph and say what
    /// it would change, without changing it, is what makes a large edit reviewable before it happens.
    /// The mode tools are the framework's; a host switch only needs to call
    /// <see cref="Microsoft.Agents.AI.AgentModeProvider.SetModeAsync"/> on the scope's <c>AgentMode</c>.
    /// </para>
    /// </summary>
    public AgentModeProviderOptions AgentModes { get; } = new()
    {
        Modes =
        [
            new AgentModeProviderOptions.AgentMode("build",
                "You change the workflow: add, wire, configure and run nodes."),
            new AgentModeProviderOptions.AgentMode("plan",
                "You inspect only. Describe what you would change and why, and do not call any tool that modifies the graph."),
        ],
        DefaultMode = "build",
    };

    private static readonly McpServerConfiguration[] DemoMcpServers =
    [
        new()
        {
            Name = "Microsoft Learn",
            Description = "微软官方文档检索（远程 Streamable HTTP）",
            RunMode = McpServerRunMode.Http,
            Endpoint = "https://learn.microsoft.com/api/mcp",
            Options = Options(("connectionTimeout", 30)),   // seconds
        },
        new()
        {
            Name = "Remote 示例",
            // mcp.example.invalid 故意不可达：这个服务器用来展示连接失败在状态面板里的样子。
            Description = "远程 Streamable HTTP 示例（故意不可达）",
            RunMode = McpServerRunMode.Http,
            Endpoint = "https://mcp.example.invalid/mcp",
            Options = Options(
                ("connectionTimeout", 8),
                ("headers", Options(("Authorization", "Bearer demo-token")))),
        },
        new()
        {
            Name = "Filesystem (npx)",
            Description = "本地 npx 启动的文件系统服务器",
            RunMode = McpServerRunMode.Npx,
            Package = "@modelcontextprotocol/server-filesystem",
            Arguments = [AppContext.BaseDirectory],
            // npm 默认把缓存放在 AppData；这个 demo 可能在写不进那里的受限令牌下运行，所以指到应用目录。
            Options = Options(("env", Options(
                ("FILESYSTEM_ROOT", AppContext.BaseDirectory),
                ("npm_config_cache", EnsureNpmCache())))),
        },
    ];

    /// <summary>
    /// Builds a server's options bag. A map rather than an anonymous object: the archive format's world is
    /// closed, and an anonymous type is in neither.
    /// </summary>
    private static Dictionary<string, object?> Options(params (string Key, object? Value)[] members)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in members) map[key] = value;
        return map;
    }

    // The file-backed workflow tools need an existing sandbox; the app directory is writable for the demo.
    private static string EnsureWorkflowDirectory()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "workflows");
        Directory.CreateDirectory(directory);
        return directory;
    }

    // npx writes its cache under AppData by default, which a restricted token may not be able to create.
    private static string EnsureNpmCache()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "npm-cache");
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Loads all pre-registered MCP servers (status is driven live through <see cref="Mcp"/>).</summary>
    public async Task LoadMcpServersAsync() => await Mcp.LoadAsync(McpServers);

    // The tool set is no longer assembled here. The scope's context provider renders it on every
    // invocation, which is what lets a skill switched off, a custom tool registered late, or an MCP
    // server loaded mid-session reach the model on the very next turn without rebuilding the agent.

    public async override void Install(ITreeComponent tree)
    {
        base.Install(tree);

        // The agent is optional: a demo must still load without a model key. Leaving Agent/Session null lets
        // every non-model surface run; the live-model tests set the key and VELOXDEV_LIVE explicitly.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariableName)))
            return;

        Agent = await ProvideAgent(tree, this);
        Session = await Agent.CreateSessionAsync();
    }

    public override void Uninstall(ITreeComponent tree)
    {
        base.Uninstall(tree);

        // Children still running are cancelled and then waited for, not abandoned — their tool calls are
        // marshalled onto this host's dispatcher, so one that posted after the tree went away would land in
        // a pump that no longer exists. Uninstall is void by inheritance and so cannot await; what matters
        // is that the cancellation is issued before this host stops holding the subsystem, and it is.
        if (SubAgents is { } subAgents)
        {
            SubAgents = null;
            _ = subAgents.DisposeAsync();
        }

        Agent = null;
        Session = null;
    }

    /// <summary>
    /// Raised after each agent tool call. Subscribe from the View to trigger virtualization with a fresh viewport.
    /// </summary>
    public event Action? ToolCalled;

    /// <summary>
    /// Records a tool call in the tree's structured transcript so the chat panel can render it collapsed.
    /// The tool-call callback fires from inside the marshalled call, so this already runs on the UI thread
    /// — which is what makes it safe to append to a bound collection.
    /// </summary>
    internal void RecordToolCall(AgentToolCallEventArgs args)
    {
        Component?.AppendToolCall(args.ToolName, args.Result);

        // 编译工具不建运行会话，它的“任务”只能从结果里的编译计划读出来；运行工具由会话配置那一路接管。
        Component?.Runs.NoteAgentToolCall(args.ToolName, args.Result);
    }

    #pragma warning disable CS0067 // used by external subscribers
    /// <summary>
    /// Raised when the Agent calls the <c>RefreshVisualSlotAnchors</c> tool.
    /// Subscribe from the View layer to force all visible node views to re-sync slot anchor positions.
    /// </summary>
    public event Action? VisualRefreshRequested;
#pragma warning restore CS0067

    /// <summary>
    /// Set by the View layer to handle <c>RequestSelection</c> tool calls.
    /// Receives an <see cref="AgentSelectionEventArgs"/> with prompt and options;
    /// set <see cref="AgentSelectionEventArgs.SelectedOption"/> before completing.
    /// When <c>null</c>, the selection tool is not registered.
    /// </summary>
    public Func<AgentSelectionEventArgs, Task>? SelectionHandler { get; set; }

    /// <summary>
    /// Set by the View layer to handle <c>RequestConfirmation</c> tool calls.
    /// Receives an <see cref="AgentConfirmationEventArgs"/> with operation key and description;
    /// set <see cref="AgentConfirmationEventArgs.Result"/> before completing.
    /// When <c>null</c>, the confirmation tool is not registered.
    /// </summary>
    public Func<AgentConfirmationEventArgs, Task>? ConfirmationHandler { get; set; }

    /// <summary>
    /// How far the Agent may go before it has to ask. The mode is enforced at call time, not only described
    /// in the prompt, so the switch is the one to reach for when the Agent refuses something.
    /// <para>
    /// This demo sits at <see cref="AgentPermissionMode.AutoEdit"/> — edits run, everything with a side
    /// effect beyond the undo stack is put to the user — plus the <c>Ask</c> rules below, which is what its
    /// old strict-prompt setting was trying to say.
    /// </para>
    /// </summary>
    public AgentPermissionMode PermissionMode { get; set; } = AgentPermissionMode.AutoEdit;

    /// <summary>
    /// The scope the agent was built over, kept so the host can move the permission mode at any time.
    /// </summary>
    /// <remarks>
    /// The mode is a <b>runtime</b> setting, not a construction-time one: the gate reads the policy per call,
    /// so a switch here governs the very next tool call, and the prompt catches up on the next turn. Without
    /// this the only way to change it would be to rebuild the agent — which is the shape this replaced.
    /// Null until <see cref="ProvideAgent"/> has run.
    /// </remarks>
    public WorkflowAgentScope? Scope { get; private set; }

    /// <summary>
    /// Operations this demo puts to the user even in a mode that would otherwise run them. A rule holds
    /// beneath the mode; a <see cref="PermissionDecision.Deny"/> rule would hold in every mode.
    /// </summary>
    public (PermissionDecision Decision, string Pattern)[] PermissionRules { get; } =
    [
        (PermissionDecision.Ask, "DeleteNode"),
        (PermissionDecision.Ask, "DeleteSlot"),
        (PermissionDecision.Ask, "DisconnectSlots"),
        (PermissionDecision.Ask, "DisconnectSlotsById"),
        (PermissionDecision.Ask, "PatchNodeProperties"),
    ];

    /// <summary>Optional custom prompt body text per mode, replacing the text the library ships for it.</summary>
    public Dictionary<AgentPermissionMode, string> ModePrompts { get; } = [];

    public static async Task<AIAgent> ProvideAgent(ITreeComponent tree, AgentHelper helper)
    {
        // Create an isolated workspace
        var scope = tree.AsAgentScope()
            .WithPromptLanguage(AgentLanguages.English)   // default prompt language
            .WithOutputLanguage(AgentLanguages.Chinese)   // default output language
            // Auto-discover every component the compiled agent context tree carries
            .WithAutoDiscovery()
            .WithMaxToolCalls(200)                  // maximum tool call count
            .WithAllowNodeExecution(true)           // explicitly allow the Agent to run node business code (safely off by default; the demo needs it)
            // Sample of the generic-command gate: one standard command, nothing else. The dedicated ExecuteNode
            // tool covers the same operation; this is here so ExecuteCommandOnNode/ById can be exercised.
            .WithAllowedGenericCommands("ReceiveCommand")
            .WithSynchronizationContext(SynchronizationContext.Current) // marshal tool calls to the UI thread (components are UI-bound)
            .WithToolCallCallback(args =>           // tool-call callback
            {
                helper.ToolCalled?.Invoke();
                helper.RecordToolCall(args);
                return Task.CompletedTask;
            })
            .WithSelectionHandler(async args => // the Agent asks the user which action to perform
            {
                if (helper.SelectionHandler is not null)
                    await helper.SelectionHandler(args);
            })
            .WithConfirmationHandler(async args => // the Agent asks the user to confirm operation permissions
            {
                if (helper.ConfirmationHandler is not null)
                    await helper.ConfirmationHandler(args);
            })
            // Skills become individually switchable. The library's own prompt documents arrive with the
            // scope as embedded skills; "skills" is a disk root (resolved against the app base directory)
            // where an application drops its own Agent Skills folders — it is allowed not to exist yet.
            .WithSkills("skills")
            // A full SerializeWorkflow of this graph is larger than the tool result cap; the file tools let the
            // Agent write it down and read it back instead of losing the tail to truncation.
            .WithWorkflowDirectory(EnsureWorkflowDirectory())
            // LoadWorkflow must fill this very tree: replacing it would leave the canvas on the old graph and
            // put the Agent's selection where the host never looks.
            .WithWorkflowLoader(new DemoWorkflowLoader(tree))
            // MCP servers join the tool set per turn, so load/unload takes effect on the next turn.
            .WithMcps(helper.Mcp)
            // The Agent Framework's own task tracking and operating modes. Nothing about these is this
            // repo's: the scope attaches the framework's providers, so their tools and prompt text arrive
            // exactly the way the skill and MCP subsystems' do.
            //
            // Context compaction is deliberately NOT attached here. It needs the model's real context
            // window and output cap as integers, and those are facts about the deployment this host does
            // not hold — a guessed value would compact at the wrong moment. A host that knows its model
            // adds scope.WithContextCompaction(contextWindow, maxOutput).
            .WithTodoTracking()
            .WithAgentModes(helper.AgentModes);

        // The configurations the Agent may load by name. Registering them on the scope — rather than only
        // handing them to a toolkit — is what lets LoadMcpServers bring one back after it was unloaded.
        helper.Mcp.WithServers([.. helper.McpServers]);

        // The permission mode, then the rules that refine it.
        scope.WithPermissionMode(helper.PermissionMode);
        foreach (var (decision, pattern) in helper.PermissionRules)
            scope.WithPermissionRule(decision, pattern);
        // And any prompt text this host wants said in a mode's own words.
        foreach (var kvp in helper.ModePrompts)
            scope.WithModePrompt(kvp.Key, kvp.Value);

        // The MCP and skill management tools are no longer registered here. Each subsystem's context
        // provider contributes its own tools and its own prompt text on every turn, so a host attaches the
        // subsystem and is done. Registering them here as well would duplicate every one of them — the
        // framework unions tool lists without deduplicating by name.
        //
        // The MCP management tools are always registered. Adding or reconfiguring a server is a Curate
        // action, and this demo runs at AutoEdit — which asks about Curate — so the call reaches the host's
        // confirmation handler instead of being blocked by an absent tool.

        // The conversation is fed by the graph-scope IAgentSessionObserver (DemoSessionObserver), not by the
        // scope's transcript stages: the UI therefore consumes the same session messages a host would audit.
        // Do not call WithTranscript here — the built-in TextPipeline/ToolPipeline would write it a second time.
        helper.UiContext = SynchronizationContext.Current;

        var apiKey = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"Environment variable '{EnvironmentVariableName}' is not configured.");
        }

        var providerClient = new OpenAIClient(
            new ApiKeyCredential(apiKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(Endpoint)
            }).GetChatClient(string.IsNullOrWhiteSpace(Model) ? "deepseek-v4-flash" : Model)
              .AsIChatClient();

        // DeepSeek 偶尔把工具调用写成 DSML 正文；这一层是 demo 对这家 provider 的兜底，
        // 放在拦截器里面、FunctionInvokingChatClient 下面，修出来的调用才会被执行。
        var chatClient = new DsmlToolCallRepairChatClient(providerClient);

        // Sub-agents: the Agent can dispatch background children, each holding what this scope holds — the
        // whole of it unless the dispatch named a smaller list. Attached here — before CreateContextProviders()
        // below, which is the line that matters: the five dispatch tools reach the model as that provider's
        // contribution, so attaching afterwards would leave the model with none of them and the subsystem
        // unreachable however it was configured.
        //
        // The depth limit is not redundant with WithMaxToolCalls(200) above. The budget is what makes the
        // tree terminate; a root allowing 200 calls terminates a 199-deep chain, which is bounded and
        // useless. Three levels is what this demo wants: a child, its helper, and one level of oversight.
        //
        // The factory comes from the tree's graph scope when the host registered one (the full demo does,
        // through DemoWorkflowServices); the inline client is the fallback for hosts that did not.
        helper.SubAgents = CreateSubAgents(tree, chatClient).WithSubAgentDepth(3);
        scope.WithSubAgents(helper.SubAgents);

        // Progressive context: the static skeleton. Skills put the scope under dynamic management, so the
        // provider renders them per turn instead — the two must not both carry the corpus. Attaching skills
        // after this line still works (the subsystem then states only which skills have been switched off
        // since), but the skeleton keeps the copy it takes here, so attaching first is the order that leaves
        // the corpus under the subsystem's control.
        var contextPrompt = scope.ProvideProgressiveContextPrompt();

        // The static skeleton is the agent's own instructions; everything that changes — the live capability
        // envelope (the gates, the switched-off tools, the call budgets, and anything that has drifted since
        // this skeleton was rendered), the skills, the tool set, the connected MCP servers — is contributed
        // per invocation by the context providers and appended after these instructions. Tools are
        // deliberately NOT passed through ChatOptions: the framework unions that list with the providers'
        // without deduplicating, so the same tool offered through both channels reaches the model twice.
        // CreateAgent resolves the graph-scope IAgentFactory when present, otherwise builds through
        // AsAIAgent, wraps the client so chat interceptors / model selectors run, and attaches the pipeline.
        var agent = scope.CreateAgent(chatClient, new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = contextPrompt },
            AIContextProviders = scope.CreateContextProviders(),
        });

        // Every run the Agent starts is configured through the host's hook. The delegate reads the property at
        // run time: the demo session that installs it is built after the tree, and a loaded tree swaps it.
        scope.WithSessionConfiguration(context => helper.SessionConfigurator?.Invoke(context));

        // Handed back so the host can move the permission mode later without rebuilding any of this.
        helper.Scope = scope;

        // CreateAgent already attached the pipeline in the framework's middleware slot, so both RunAsync
        // and RunStreamingAsync are observed and every caller above keeps calling them unchanged.
        return agent;
    }

    private static SubAgentScope CreateSubAgents(ITreeComponent tree, IChatClient chatClient)
    {
        try
        {
            return SubAgentScope.FromServices(tree);
        }
        catch (InvalidOperationException)
        {
            // No factory in the graph scope: keep the host working with the client it already built.
            return SubAgentScope.ForClient(chatClient);
        }
    }

    public override ILinkComponent CreateLink(ISlotComponent sender, ISlotComponent receiver)
    {
        return new LinkViewModel() { Sender = sender, Receiver = receiver };
    }
}
