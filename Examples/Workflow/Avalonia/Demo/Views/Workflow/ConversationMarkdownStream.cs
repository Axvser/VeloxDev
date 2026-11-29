using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AvalonMarkdown.Views;
using Avalonia.Threading;
using VeloxDev.AI.Pipelines;

namespace Demo;

// 把 Agent 转录逐段写进 MarkdownView：正文按尾块追加，推理与工具调用是可按 id 原地更新的步骤块。
// 面板之前绑整篇 ConversationMarkdown，每个片段都重建整篇文档，折叠状态、选区与高亮随之中断。
internal sealed class ConversationMarkdownStream
{
    // 与 AgentTranscript 的 chat 围栏默认一致：一条工具结果不该为面板背下整份载荷。
    private const int ToolDetailLimit = 4000;

    private readonly MarkdownView _view;
    private readonly Queue<Func<Task>> _operations = new();
    private readonly Dictionary<AgentTranscriptEntry, EntryTrack> _tracks = [];
    private readonly List<EntryTrack> _ordered = [];

    private AgentTranscript? _transcript;
    private bool _pumping;
    private bool _emittedAny;

    public ConversationMarkdownStream(MarkdownView view)
    {
        _view = view;
        // 流式调用在预览未就绪时会各自等待到上限；整队只在就绪后起泵，免得每条重放各等一次。
        view.OnReady += OnViewReady;

        // MarkdownView 把 WebView 的创建推迟到第一次 RenderMarkdownAsync；不先踩这一脚，OnReady 永远不来。
        if (!view.IsReady)
            _ = view.RenderMarkdownAsync(string.Empty);
    }

    private void OnViewReady(object? sender, EventArgs e) => Run(StartPump);

    // 接到一份转录上并从头重放：换树会换转录实例。
    public void Attach(AgentTranscript? transcript)
    {
        Run(() =>
        {
            DetachCore();
            _transcript = transcript;
            if (transcript is not null)
                transcript.Entries.CollectionChanged += OnEntriesChanged;

            Reset();
        });
    }

    public void Detach() => Run(DetachCore);

    // 在对话流末尾追加一个 choice 围栏并等待用户选择。与转录增量共用同一条队列，
    // 不会插到正文前面；等待期间泵保持空闲，后续的转录事件仍可继续入队。
    public async Task<MarkdownChoiceResult> AskChoiceAsync(
        string id,
        string title,
        IReadOnlyList<string> options,
        bool multiple,
        string? freeText = null,
        CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.Serialize(new
        {
            id,
            title,
            multiple,
            freeText = string.IsNullOrWhiteSpace(freeText) ? null : freeText,
            options,
        });

        // 四个反引号：标签里出现三个连续反引号也不会提前闭合围栏。
        await AppendMarkdownAsync($"\n\n````choice\n{payload}\n````\n\n");
        return await _view.WaitForChoiceAsync(id, cancellationToken);
    }

    private Task AppendMarkdownAsync(string markdown)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Run(() => EnqueueOperation(async () =>
        {
            try
            {
                await _view.AppendStreamAsync(markdown);
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        }));
        return completion.Task;
    }

    // 一轮结束：还开着的推理块收尾，尾块定稿 —— 图表与高亮在定稿时才走完整渲染路径。
    // 关闭回合不会改 Open，也不发通知，所以这个信号只能由发起运行的一方在等待结束后给出。
    public void Settle()
    {
        Run(() =>
        {
            CloseFinishedSteps(force: true);
            EnqueueOperation(() => _view.EndStreamAsync());
        });
    }

    private void DetachCore()
    {
        if (_transcript is not null)
            _transcript.Entries.CollectionChanged -= OnEntriesChanged;

        foreach (var track in _ordered)
            track.Entry.PropertyChanged -= OnEntryChanged;

        _tracks.Clear();
        _ordered.Clear();
        _transcript = null;
    }

    // 清空队列重放快照。排队中的旧增量作废，它们是这份快照的一部分。
    private void Reset()
    {
        foreach (var track in _ordered)
            track.Entry.PropertyChanged -= OnEntryChanged;

        _tracks.Clear();
        _ordered.Clear();
        _operations.Clear();
        _emittedAny = false;

        if (_transcript is null)
        {
            EnqueueOperation(() => _view.RenderMarkdownAsync(string.Empty));
            return;
        }

        EnqueueOperation(() => _view.BeginStreamAsync());
        foreach (var entry in _transcript.Entries)
            OnEntryAdded(entry);
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Run(() =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                foreach (AgentTranscriptEntry entry in e.NewItems)
                    OnEntryAdded(entry);
                return;
            }

            // 清空或删除：重放当前快照，不逐条追补。
            Reset();
        });
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AgentTranscriptEntry.Text) ||
            sender is not AgentTranscriptEntry entry)
            return;

        Run(() =>
        {
            if (!_tracks.TryGetValue(entry, out var track) ||
                entry.Text.Length <= track.Emitted)
                return;

            var delta = entry.Text.Substring(track.Emitted);
            track.Emitted = entry.Text.Length;

            var stepId = track.StepId;
            EnqueueOperation(() => stepId is null
                ? _view.AppendStreamAsync(delta)
                : _view.AppendStepAsync(stepId, delta));
        });
    }

    private void OnEntryAdded(AgentTranscriptEntry entry)
    {
        // 新条目意味着旧条目不再开着：转录的 Open 已经移走了。
        CloseFinishedSteps(force: false);

        entry.PropertyChanged += OnEntryChanged;

        var track = new EntryTrack(entry, "entry-" + _ordered.Count);
        _tracks[entry] = track;
        _ordered.Add(track);
        Emit(track);
    }

    // 推理块结束：标签从「思考中」换成「思考」，状态徽标停转。工具块创建即终结，不在名单里。
    private void CloseFinishedSteps(bool force)
    {
        foreach (var track in _ordered)
        {
            if (track.StepId is null || track.Closed)
                continue;
            if (!force && ReferenceEquals(track.Entry, _transcript?.Open))
                continue;

            track.Closed = true;
            var id = track.StepId;
            EnqueueOperation(() => _view.UpsertStepAsync(id, "思考", MarkdownStepState.Done));
        }
    }

    private void Emit(EntryTrack track)
    {
        switch (track.Entry.Role)
        {
            case AgentTranscriptRole.ToolCall:
                EmitTool(track);
                break;
            case AgentTranscriptRole.Reasoning:
                EmitReasoning(track);
                break;
            default:
                EmitMessage(track);
                break;
        }
    }

    private void EmitMessage(EntryTrack track)
    {
        var entry = track.Entry;
        var text = entry.Role switch
        {
            AgentTranscriptRole.User => UserMarkdown(entry),
            AgentTranscriptRole.Assistant => "**助手：**\n\n" + entry.Text,
            AgentTranscriptRole.Error => "**错误：** " + entry.Text,
            _ => entry.Text,
        };

        EmitSeparator();
        track.Emitted = entry.Text.Length;
        EnqueueOperation(() => _view.AppendStreamAsync(text));
    }

    private void EmitReasoning(EntryTrack track)
    {
        var live = ReferenceEquals(track.Entry, _transcript?.Open);
        var id = track.StepId = track.Id;

        EmitSeparator();
        // 思考过程默认折叠：卡片给出步骤与状态，正文由用户按需展开。
        EnqueueOperation(() => _view.UpsertStepAsync(
            id,
            live ? "思考中" : "思考",
            live ? MarkdownStepState.Thinking : MarkdownStepState.Done,
            expanded: false));

        track.Emitted = track.Entry.Text.Length;
        track.Closed = !live;
        if (track.Emitted > 0)
        {
            var text = track.Entry.Text;
            EnqueueOperation(() => _view.AppendStepAsync(id, text));
        }
    }

    private void EmitTool(EntryTrack track)
    {
        var entry = track.Entry;
        var id = track.StepId = track.Id;
        var label = entry.Outcome is null
            ? $"工具 {entry.ToolName}"
            : $"工具 {entry.ToolName} · {entry.Outcome}";
        var state = entry.Outcome switch
        {
            AgentToolOutcome.Succeeded => MarkdownStepState.Done,
            AgentToolOutcome.Failed or AgentToolOutcome.Refused => MarkdownStepState.Error,
            _ => MarkdownStepState.Chat,
        };

        // 工具调用连着上一条正文，不加分隔线 —— 它属于同一次回应，不是新的一轮。
        _emittedAny = true;
        track.Closed = true;
        EnqueueOperation(() => _view.UpsertStepAsync(id, label, state));

        var body = ToolBody(entry.Detail);
        if (body.Length > 0)
            EnqueueOperation(() => _view.AppendStepAsync(id, body));
    }

    private void EmitSeparator()
    {
        if (_emittedAny)
            EnqueueOperation(() => _view.AppendStreamAsync("\n\n---\n\n"));
        _emittedAny = true;
    }

    private static string UserMarkdown(AgentTranscriptEntry entry)
    {
        var sb = new StringBuilder("**你：** ").Append(entry.Text);
        if (entry.Attachments.Count == 0)
            return sb.ToString();

        sb.Append("\n\n");
        for (var i = 0; i < entry.Attachments.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append("> 附件：").Append(entry.Attachments[i].Describe());
        }
        return sb.ToString();
    }

    // 载荷按代码围栏放进步骤块：JSON 给高亮，其余当纯文本；超长时截断并写明原长度。
    // 这条规则与 AgentTranscript 的 chat 围栏一致，转录那边的正文仍是同一形状。
    private static string ToolBody(string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
            return string.Empty;

        var truncated = detail.Length > ToolDetailLimit;
        var body = truncated ? detail.Substring(0, ToolDetailLimit) : detail;
        var info = LooksLikeJson(body) ? "json" : string.Empty;
        var fence = new string('`', Math.Max(3, LongestBacktickRun(body) + 1));

        var sb = new StringBuilder();
        sb.Append(fence).Append(info).Append('\n').Append(body);
        if (body[body.Length - 1] != '\n') sb.Append('\n');
        sb.Append(fence);
        if (truncated)
            sb.Append("\n\n_结果已截断（共 ").Append(detail.Length).Append(" 字符）。_");
        return sb.ToString();
    }

    private static bool LooksLikeJson(string text)
    {
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            return c is '{' or '[';
        }
        return false;
    }

    private static int LongestBacktickRun(string text)
    {
        var longest = 0;
        var current = 0;
        foreach (var c in text)
        {
            if (c != '`')
            {
                current = 0;
                continue;
            }

            current++;
            if (current > longest) longest = current;
        }
        return longest;
    }

    // 转录通知与预览调用不在同一个节奏上：一次调用的脚本还在路上时，下一个片段已经到了。
    // 用一条队列串行，顺序就是转录里事件的顺序。
    private void EnqueueOperation(Func<Task> operation)
    {
        _operations.Enqueue(operation);
        if (!_view.IsReady) return;
        StartPump();
    }

    private void StartPump()
    {
        if (_pumping || _operations.Count == 0) return;

        _pumping = true;
        _ = PumpAsync();
    }

    private async Task PumpAsync()
    {
        while (_operations.Count > 0)
        {
            var operation = _operations.Dequeue();
            try
            {
                await operation().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                // 面板是增强项：一次脚本调用失败不该让后续增量停在队列里。
                Debug.WriteLine($"[Demo] Conversation stream failed: {ex}");
            }
        }

        _pumping = false;
    }

    private static void Run(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    private sealed class EntryTrack(AgentTranscriptEntry entry, string id)
    {
        public AgentTranscriptEntry Entry { get; } = entry;
        public string Id { get; } = id;
        public string? StepId { get; set; }
        public int Emitted { get; set; }
        public bool Closed { get; set; }
    }
}
