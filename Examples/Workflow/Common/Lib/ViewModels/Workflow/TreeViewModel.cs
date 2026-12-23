using Demo;
using Demo.ViewModels.Workflow.Helper;
using VeloxDev.AI.Pipelines;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Workflow;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace Demo.ViewModels;

// 直接指定带虚拟化的 AgentHelper：默认 ContainerTreeHelper 是无参构造（虚拟化关闭），要等 locator
// 在绑定解析后才替换；而宿主在窗口初始布局就会推 Viewport，替换前后的可见集都会出现空窗。
[WorkflowBuilder.Tree<AgentHelper>]
public partial class TreeViewModel
{
    public TreeViewModel()
    {
        // 按属性取集合而不是把字段交出去：反序列化可能替换 ExecutionLog 实例。
        Runs = new WorkflowRunCatalog(() => ExecutionLog) { Tree = this };
        Runs.Changed += OnRunsChanged;

        // graph scope 必须先绑定：InitializeWorkflow 会安装 AgentHelper，它的 Install 会建 Agent，
        // 并在此刻组装 AgentPipeline 的 SessionRouter。绑定晚于这一步，observer/interceptor 表就永远为空。
        DemoWorkflowServices.Bind(this);
        InitializeWorkflow();
        Toolbox = new NodeToolboxViewModel(this);
        NodeSelection = new NodeSelectionViewModel(this);
        SubscribeTranscript();
        _agentMessages.Changed += () => OnPropertyChanged(nameof(PendingAgentMessages));

        // 侧栏的两行计数（七家同一口径）跟着这三处变化走：总数挂在 Nodes/Links，可见数挂在虚拟化集合。
        Nodes.CollectionChanged += OnCountSourceChanged;
        Links.CollectionChanged += OnCountSourceChanged;
        if (Helper is { } helper)
        {
            helper.VisibleItems.CollectionChanged += OnVisibleItemsChanged;
        }
    }

    // …… freely extend your workflow tree view-model

    [VeloxProperty] private ObservableCollection<string> executionLog = [];
    [VeloxProperty] private ObservableCollection<string> agentLog = [];
    // 消息 VM 没有无参构造；归档用构造参数的默认值构造它，再回填可写成员（Text / IsExpanded）。
    [VeloxProperty] private ObservableCollection<AgentMessageViewModel> agentMessages = [];
    [VeloxProperty] private string conversationMarkdown = "";
    [VeloxProperty] private bool isWorkflowRunning = false;

    // 资源管理器写它、右侧检查器读它；列表重建时由 WorkflowElementCatalog 换到新行或清空。
    // 它不是工作流的一部分：持久化它会把元素引用（以及它们背后的整棵树）写进文件。
    [JsonIgnore]
    [VeloxProperty] private WorkflowElementEntry? selectedElement;

    /// <summary>
    /// Every compile and run task the demo knows about, manual and Agent alike. The run manager binds it; the
    /// selected row's lines are mirrored into <see cref="ExecutionLog"/>, which every output pane already binds.
    /// </summary>
    public WorkflowRunCatalog Runs { get; }

    /// <summary>The node tool tree and its drag-to-create session over this tree.</summary>
    public NodeToolboxViewModel Toolbox { get; }

    /// <summary>The host-side node multi-selection and its marquee/group-frame gesture over this tree.</summary>
    public NodeSelectionViewModel NodeSelection { get; }

    /// <summary>Whether the inspector has an element to describe.</summary>
    public bool HasSelectedElement => selectedElement is not null;

    partial void OnSelectedElementChanged(WorkflowElementEntry? oldValue, WorkflowElementEntry? newValue)
        => OnPropertyChanged(nameof(HasSelectedElement));

    /// <summary>Raised when an element's details changed — a compile identity, a run status — not on every property.</summary>
    internal event Action<INodeComponent?>? ElementDetailsInvalidated;

    /// <summary>Asks every inspector to re-read one node's details, or all of them when <paramref name="node"/> is null.</summary>
    internal void RefreshElementDetails(INodeComponent? node = null)
        => ElementDetailsInvalidated?.Invoke(node);

    [VeloxProperty] private bool useStreamingAgentResponse = true;

    // 同一会话一次只能跑一轮：执行中收到的消息在这里排队，当前轮结束后按顺序取出。
    private readonly AgentMessageQueue _agentMessages = new();

    /// <summary>Messages waiting for the running Agent turn to finish.</summary>
    public int PendingAgentMessages => _agentMessages.PendingCount;

    /// <summary>Sends a user message to the Agent. The pipeline reports the run, so this host records nothing.</summary>
    [VeloxCommand]
    public async Task AskAsync(object? parameter, CancellationToken ct)
    {
        if (parameter is not string message ||
            Helper is not AgentHelper helper ||
            helper.Agent is null ||
            helper.Session is null)
            return;

        try
        {
            // The queue runs the first message now and buffers the rest; each turn resolves the helper's
            // current agent/session, so a fork taken between turns applies to the next message.
            await _agentMessages.EnqueueAsync(
                message,
                (text, token) => RunAgentAsync(helper, text, UseStreamingAgentResponse, token),
                ct);
            OnPropertyChanged(nameof(PendingAgentMessages));
        }
        catch (OperationCanceledException)
        {
            // The pipeline reports cancellation as its own outcome; a cancelled run is not an error to
            // render, and it is not this host's job to decide that any more.
        }
        catch (Exception)
        {
            // Likewise: the wrapper turns a fault into AgentTurnFaulted, which the pipeline renders.
        }
    }

    /// <summary>
    /// Forks the current Agent session into an independent one at the current position. The fork is queued
    /// with the messages, so it can never land in the middle of a turn.
    /// </summary>
    [VeloxCommand]
    public async Task ForkAgentSessionAsync(object? parameter, CancellationToken ct)
    {
        if (Helper is not AgentHelper helper || helper.Agent is null || helper.Session is null) return;

        await _agentMessages.EnqueueOperationAsync(async token =>
        {
            if (helper.Agent is null || helper.Session is null) return;
            helper.Session = await helper.Agent
                .ForkSessionAsync(helper.Session, cancellationToken: token)
                .ConfigureAwait(false);
        }, ct);

        OnPropertyChanged(nameof(PendingAgentMessages));
    }

    private static async Task RunAgentAsync(
        AgentHelper helper, string message, bool streaming, CancellationToken ct)
    {
        if (helper.Agent is null || helper.Session is null) return;

        if (!streaming)
        {
            // No run options: the agent's context providers supply the tool set on every invocation.
            await helper.Agent.RunAsync(message, helper.Session, cancellationToken: ct);
            return;
        }

        await foreach (var _ in helper.Agent.RunStreamingAsync(
            message, helper.Session, cancellationToken: ct))
        {
        }
    }

    /// <summary>Marks the workflow running and clears the execution log; the UI calls this when a run starts.</summary>
    /// <remarks>
    /// The task row is already selected by the time the controller calls this — its session was configured first —
    /// so clearing both the row and the mirrored log leaves the page empty for the run that is about to start.
    /// </remarks>
    public void BeginWorkflowRun()
    {
        Runs.Selected?.ClearLines();
        ExecutionLog.Clear();
        SetWorkflowRunning(true);
    }

    /// <summary>Recomputes the running flag from the controllers' active state and the task catalog.</summary>
    public void RefreshWorkflowRunningState()
    {
        var isRunning = Nodes.OfType<ControllerViewModel>().Any(c => c.IsActive) || Runs.AnyRunning;
        SetWorkflowRunning(isRunning);
    }

    /// <summary>Clears the execution log and recomputes the running flag.</summary>
    public void ResetExecutionLog()
    {
        Runs.Selected?.ClearLines();
        ExecutionLog.Clear();
        SetWorkflowRunning(Runs.AnyRunning || Nodes.OfType<ControllerViewModel>().Any(c => c.IsActive));
    }

    /// <summary>Pushes a controller's fresh compile into the run manager, reusing that controller's row.</summary>
    /// <param name="controller">The controller whose <see cref="ControllerViewModel.Compiler"/> just produced a graph.</param>
    internal void NoteManualCompile(ControllerViewModel controller)
    {
        IReadOnlyList<CompiledOutlineRow> outline =
            controller.Compiler.Graphs.FirstOrDefault() is { } graph
                ? CompiledOutline.Of(graph)
                : Array.Empty<CompiledOutlineRow>();

        Runs.NoteManualCompile(
            "manual:" + RuntimeHelpers.GetHashCode(controller),
            WorkflowElementCatalog.Describe(controller),
            outline,
            () => controller.RunCommand.Execute(null));
    }

    private void OnRunsChanged(object? sender, EventArgs e)
    {
        var isRunning = Runs.AnyRunning || Nodes.OfType<ControllerViewModel>().Any(c => c.IsActive);
        if (IsWorkflowRunning != isRunning) IsWorkflowRunning = isRunning;
    }

    /// <summary>
    /// Adds one parsed message to <see cref="AgentMessages"/>, the structured companion list.
    /// </summary>
    /// <remarks>
    /// It deliberately does not touch <see cref="AgentLog"/>: that log is a projection of the transcript
    /// (see <see cref="RebuildConversationMarkdown"/>), and a line written here directly would be erased by
    /// the next render — the transcript does not know about it. Anything that belongs in the conversation
    /// goes through the transcript; <see cref="AppendAgentError"/> is that path for a failure.
    /// </remarks>
    public void AppendAgentLog(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry))
        {
            return;
        }
        AgentMessages.Add(AgentMessageViewModel.FromLogLine(entry));
    }

    /// <summary>
    /// Records a failure in the conversation, the way a turn's own failures arrive.
    /// </summary>
    /// <remarks>
    /// Through the transcript rather than into <see cref="AgentLog"/>, so it reaches every host — the
    /// markdown panel included — and survives: each renderer writes its own prefix (<c>[Error] …</c> for a
    /// line, <c>**错误：**</c> for markdown), so pass the message bare.
    /// </remarks>
    public void AppendAgentError(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        (Helper as AgentHelper)?.Transcript.AddError(message);
    }

    /// <summary>
    /// Records a tool call as its own message rather than a log line. The panels render these collapsed —
    /// a tool result is a JSON payload, and printing one inline buries the conversation it interrupted.
    /// </summary>
    public void AppendToolCall(string toolName, string result)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return;
        AgentMessages.Add(AgentMessageViewModel.ToolCall(toolName, result));
    }

    // ── Session Markdown transcript (a derived scalar for persistence and plain-Markdown hosts) ──

    // ConversationMarkdown 由转录整篇渲染而来，供持久化与纯 Markdown 宿主读取；Avalonia 面板读 Entries，
    // 按条目增量写 MarkdownView。ChatFences 只决定这个标量的形状。
    private static readonly AgentMarkdownOptions ConversationMarkdownOptions = new() { ChatFences = true };

    // 与 AgentLog 一一对应的条目表：流式条目长高时只换它那一行，不重算整篇。
    private readonly List<AgentTranscriptEntry> _logEntries = [];
    private readonly Dictionary<AgentTranscriptEntry, int> _logIndex = [];

    /// <summary>
    /// Renders the conversation from the pipeline's transcript, which owns the message boundaries and the
    /// tool-call grouping. This host used to derive both from its own message list, which is where the
    /// answer-after-a-tool-call was lost and where a tool call became a separator with no text.
    /// </summary>
    private void RebuildConversationMarkdown()
    {
        if (_subscribedTranscript is null)
        {
            ConversationMarkdown = string.Empty;
            RebuildAgentLog();
            return;
        }

        RenderConversationMarkdown();
        RebuildAgentLog();
    }

    private void RenderConversationMarkdown()
        => ConversationMarkdown = _subscribedTranscript?.ToMarkdown(ConversationMarkdownOptions) ?? string.Empty;

    // 文档加载替换了宿主自己的集合后，用活转录重新投影一次。
    internal void RebuildConversationFromTranscript() => RebuildConversationMarkdown();

    // 从转录整篇重建行表。只在初始订阅、重置和结构变化时走这里。
    private void RebuildAgentLog()
    {
        _logEntries.Clear();
        _logIndex.Clear();
        AgentLog.Clear();

        if (_subscribedTranscript is null) return;

        foreach (var entry in _subscribedTranscript.Entries)
            AppendAgentLogLine(entry);
    }

    // 新条目追加一行。转录只往尾部加，所以新行就是下一行。
    private void AppendAgentLogLine(AgentTranscriptEntry entry)
    {
        if (entry is null || _logIndex.ContainsKey(entry)) return;

        _logIndex[entry] = _logEntries.Count;
        _logEntries.Add(entry);
        AgentLog.Add(AgentTranscript.ToPlainTextLine(entry));
    }

    // 流式条目每落地一段只换自己那一行；找不到（订阅前就存在）才退回整篇重建。
    private void UpdateAgentLogLine(AgentTranscriptEntry entry)
    {
        if (!_logIndex.TryGetValue(entry, out var index) ||
            index >= AgentLog.Count || index >= _logEntries.Count)
        {
            RebuildAgentLog();
            return;
        }

        var line = AgentTranscript.ToPlainTextLine(entry);
        if (!string.Equals(AgentLog[index], line, StringComparison.Ordinal))
            AgentLog[index] = line;
    }

    private readonly SynchronizationContext? _renderContext = SynchronizationContext.Current;
    private AgentTranscript? _subscribedTranscript;

    /// <summary>
    /// Follows the helper's transcript, rebuilding the panel whenever an entry is added or grows. Called
    /// whenever the tree is (re)subscribed, since loading a workflow replaces the helper.
    /// </summary>
    private void SubscribeTranscript()
    {
        var transcript = (Helper as AgentHelper)?.Transcript;
        if (ReferenceEquals(transcript, _subscribedTranscript))
        {
            RebuildConversationMarkdown();
            return;
        }

        if (_subscribedTranscript is not null)
        {
            _subscribedTranscript.Entries.CollectionChanged -= OnTranscriptEntriesChanged;
            foreach (var entry in _subscribedTranscript.Entries)
                entry.PropertyChanged -= OnTranscriptEntryChanged;
        }

        _subscribedTranscript = transcript;

        if (_subscribedTranscript is not null)
        {
            _subscribedTranscript.Entries.CollectionChanged += OnTranscriptEntriesChanged;
            foreach (var entry in _subscribedTranscript.Entries)
                entry.PropertyChanged += OnTranscriptEntryChanged;
        }

        RebuildConversationMarkdown();
    }

    private void OnTranscriptEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (AgentTranscriptEntry entry in e.OldItems) entry.PropertyChanged -= OnTranscriptEntryChanged;
        if (e.NewItems is not null)
            foreach (AgentTranscriptEntry entry in e.NewItems) entry.PropertyChanged += OnTranscriptEntryChanged;

        // A streamed entry grows in place, so its text change is what moves the panel — the collection
        // itself only changes when a new entry opens, and that renders at once: a new bubble appearing a
        // throttle late reads as a stall. What the throttle bounds is the growth above.
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == _logEntries.Count)
        {
            foreach (AgentTranscriptEntry entry in e.NewItems!)
                AppendAgentLogLine(entry);
        }
        else
        {
            RebuildAgentLog();
        }

        RenderConversationMarkdown();
    }

    private void OnTranscriptEntryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AgentTranscriptEntry.Text) ||
            sender is not AgentTranscriptEntry entry)
            return;

        UpdateAgentLogLine(entry);
        QueueConversationRender();
    }

    private readonly object _renderGate = new();
    private Timer? _renderTimer;
    private bool _renderDirty;

    /// <summary>
    /// How long the whole-transcript Markdown may lag behind the stream. The plain-text lines are updated
    /// per entry; this scalar is the one that still has to walk the whole conversation, so it runs on a
    /// slower clock and no host binds it during a turn.
    /// </summary>
    private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(1000);

    /// <summary>
    /// Throttles the render to <see cref="RenderInterval"/>.
    /// <para>
    /// A flag alone does not work here, which is worth writing down because it looks like it should: every
    /// fragment is published through a post to the UI thread and awaited, so each one gets its own
    /// dispatcher turn. A flag set and cleared within a turn coalesces nothing — the fragments are already
    /// serialized by the dispatcher, and each still costs a full rebuild of the document.
    /// </para>
    /// <para>
    /// What actually bounds the cost is a clock: fragments accumulate, and at most one render runs per
    /// interval no matter how fast they arrive. The panel only ever shows the latest text, so the
    /// intermediate ones are work nobody asked for.
    /// </para>
    /// </summary>
    private void QueueConversationRender()
    {
        lock (_renderGate)
        {
            _renderDirty = true;
            if (_renderTimer is not null) return;

            _renderTimer = new Timer(_ =>
            {
                lock (_renderGate)
                {
                    if (!_renderDirty)
                    {
                        _renderTimer?.Dispose();
                        _renderTimer = null;
                        return;
                    }
                    _renderDirty = false;
                }

                var ui = _renderContext;
                if (ui is null || ReferenceEquals(ui, SynchronizationContext.Current)) RenderConversation();
                else ui.Post(_ => RenderConversation(), null);
            }, null, RenderInterval, RenderInterval);
        }
    }

    /// <summary>Renders the Markdown now, wherever the caller is. The line list is already current.</summary>
    private void RenderConversation() => RenderConversationMarkdown();

    [VeloxCommand]
    private async Task Save(object? parameter)
    {
        if (parameter is not string path) return;
        await Helper.CloseAsync();
        var json = this.Serialize();
        using var writer = new StreamWriter(path, append: false);
        await writer.WriteAsync(json).ConfigureAwait(false);
    }

    // 只读树上的标志。控制器自己的 IsActive 由 DriveAsync 写；这里再写一遍会让 Agent 的运行把控制器点亮。
    private void SetWorkflowRunning(bool isRunning)
    {
        if (IsWorkflowRunning != isRunning)
        {
            IsWorkflowRunning = isRunning;
        }
    }

    // ── 编译结构（侧栏列表）──────────────────────────────────────────────────

    /// <summary>
    /// The compiled structure of the tree's controller, flattened for a list view — one row per segment, indented by
    /// <see cref="CompiledOutlineRow.Depth"/>. Empty until something compiles.
    /// </summary>
    /// <remarks>
    /// Owned by the tree rather than read through <c>Nodes[...]</c> so a side panel can bind it with a plain path.
    /// The controller pushes into it (see <see cref="RefreshCompiledStructure"/>) the same way it already pushes
    /// <c>BeginWorkflowRun</c>/<c>RefreshWorkflowRunningState</c> — this view model has no subscription to a
    /// controller's property changes, and adding one just for this would be a second mechanism for the same news.
    /// </remarks>
    public ObservableCollection<CompiledOutlineRow> CompiledStructure { get; } = [];

    /// <summary>Rebuilds <see cref="CompiledStructure"/> from <paramref name="controller"/>'s compiled graphs.</summary>
    /// <param name="controller">The controller that just compiled.</param>
    internal void RefreshCompiledStructure(ControllerViewModel controller)
    {
        CompiledStructure.Clear();
        if (controller.Compiler.Graphs.FirstOrDefault() is not { } graph) return;

        foreach (var row in CompiledOutline.Of(graph)) CompiledStructure.Add(row);
    }

    // ── 侧栏计数（七家 GUI 同一口径）──────────────────────────────────────────
    // 「元素」只算节点与连线：插槽不进 VisibleItems，算进来两个数就永远对不上。虚拟连线也不是元素。

    /// <summary>Every node and link on the canvas (slots excluded — they are never in the visible set).</summary>
    public int TotalElementCount => Nodes.Count + Links.Count;

    /// <summary>How many of <see cref="TotalElementCount"/> are currently realized.</summary>
    public int VisibleElementCount => VisibleNodeCount + VisibleLinkCount;

    /// <summary>Realized nodes in the virtualization set.</summary>
    public int VisibleNodeCount
    {
        get
        {
            if (Helper?.VisibleItems is not { } items) return 0;
            var count = 0;
            foreach (var item in items)
                if (item is INodeComponent) count++;
            return count;
        }
    }

    /// <summary>Realized links in the virtualization set (the rubber-band virtual link is not one of them).</summary>
    public int VisibleLinkCount
    {
        get
        {
            if (Helper?.VisibleItems is not { } items) return 0;
            var count = 0;
            foreach (var item in items)
                if (item is ILinkComponent link && !ReferenceEquals(link, VirtualLink)) count++;
            return count;
        }
    }

    /// <summary>Sidebar line: total elements with the node/link breakdown.</summary>
    public string TotalElementText => $"{TotalElementCount}（节点 {Nodes.Count} · 连线 {Links.Count}）";

    /// <summary>Sidebar line: realized elements with the node/link breakdown.</summary>
    public string VisibleElementText => $"{VisibleElementCount}（节点 {VisibleNodeCount} · 连线 {VisibleLinkCount}）";

    private void OnCountSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(TotalElementCount));
        OnPropertyChanged(nameof(TotalElementText));
        OnPropertyChanged(nameof(VisibleElementCount));
        OnPropertyChanged(nameof(VisibleElementText));
    }

    private void OnVisibleItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(VisibleNodeCount));
        OnPropertyChanged(nameof(VisibleLinkCount));
        OnPropertyChanged(nameof(VisibleElementCount));
        OnPropertyChanged(nameof(VisibleElementText));
    }
}
