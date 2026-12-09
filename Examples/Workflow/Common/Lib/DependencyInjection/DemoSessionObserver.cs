using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels.Workflow.Helper;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Sessions;
using VeloxDev.WorkflowSystem;

namespace Demo.DependencyInjection;

/// <summary>
/// The demo's session consumer: every turn, answer, reasoning and tool result is forwarded into the
/// <see cref="AgentTranscript"/> the platform panels already bind. This is the UI's path — the conversation is
/// built from the same <see cref="AgentSessionMessage"/> stream a host would audit, not from the pipeline stages.
/// </summary>
public sealed class DemoSessionObserver : IAgentSessionObserver
{
    private const int FlushThreshold = 1024;

    private static int count;

    private readonly StringBuilder _pending = new();
    private readonly object _gate = new();

    private AgentHelper? _helper;
    private bool _pendingIsReasoning;
    private bool _hasPending;

    /// <summary>How many messages this process has forwarded, for a quick smoke check from the demo.</summary>
    public static int Count => Volatile.Read(ref count);

    /// <inheritdoc />
    public ValueTask OnMessageAsync(
        AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
    {
        // 子代理与父代理共用同一棵树和同一个 graph scope；它们各有自己的对话，不能写进宿主这一份转录。
        if (session.Scope is { IsSpawnedChild: true }) return default;
        if (session.Tree.GetHelper() is not AgentHelper helper) return default;

        lock (_gate)
        {
            if (!ReferenceEquals(helper, _helper))
            {
                // A loaded tree swaps the helper and its transcript; the old tail no longer belongs anywhere.
                _pending.Clear();
                _hasPending = false;
                _helper = helper;
            }
        }

        Interlocked.Increment(ref count);

        switch (message.Kind)
        {
            case AgentMessageKind.AssistantText when message.Content is AgentTextDelta text:
                Buffer(helper, text.Text, reasoning: false);
                break;

            case AgentMessageKind.Reasoning when message.Content is AgentReasoningDelta reasoning:
                Buffer(helper, reasoning.Text, reasoning: true);
                break;

            case AgentMessageKind.ToolCall:
                Flush(helper);
                break;

            case AgentMessageKind.ToolResult when message.Content is AgentToolResult result:
                Flush(helper);
                helper.Post(() => helper.Transcript.AddToolCall(
                    result.Invocation.Name, result.Result, result.Outcome));
                break;

            case AgentMessageKind.TurnStarted when message.Content is AgentTurnStarted started:
                Flush(helper);
                if (!string.IsNullOrEmpty(started.Prompt) || started.Attachments.Count > 0)
                {
                    helper.Post(() => helper.Transcript.AddUser(
                        started.Prompt ?? string.Empty, started.Attachments));
                }
                break;

            case AgentMessageKind.TurnCompleted:
            case AgentMessageKind.TurnFaulted:
                Flush(helper);
                helper.Post(helper.Transcript.CloseOpen);
                if (message.Content is AgentTurnFaulted { Cancelled: false, Error: { } error })
                    helper.Post(() => helper.Transcript.AddError(error.Message));
                break;
        }

        var preview = message.Content?.ToString();
        if (preview is { Length: > 120 }) preview = preview[..120] + "…";
        Debug.WriteLine($"[demo-session] {message.Direction} {message.Kind}: {preview}");
        return default;
    }

    private void Buffer(AgentHelper helper, string fragment, bool reasoning)
    {
        if (string.IsNullOrEmpty(fragment)) return;

        string? firstText = null;
        var firstReasoning = false;
        string? secondText = null;
        var secondReasoning = false;

        lock (_gate)
        {
            if (_hasPending && _pendingIsReasoning != reasoning)
            {
                firstText = _pending.ToString();
                firstReasoning = _pendingIsReasoning;
                _pending.Clear();
                _hasPending = false;
            }

            _pendingIsReasoning = reasoning;
            _hasPending = true;
            _pending.Append(fragment);
            if (_pending.Length >= FlushThreshold)
            {
                secondText = _pending.ToString();
                secondReasoning = _pendingIsReasoning;
                _pending.Clear();
                _hasPending = false;
            }
        }

        if (firstText is not null) Write(helper, firstText, firstReasoning);
        if (secondText is not null) Write(helper, secondText, secondReasoning);
    }

    private void Flush(AgentHelper helper)
    {
        string? text = null;
        bool reasoning = false;
        lock (_gate)
        {
            if (!_hasPending) return;
            text = _pending.ToString();
            reasoning = _pendingIsReasoning;
            _pending.Clear();
            _hasPending = false;
        }

        Write(helper, text, reasoning);
    }

    private static void Write(AgentHelper helper, string text, bool reasoning)
    {
        if (string.IsNullOrEmpty(text)) return;
        helper.Post(() =>
        {
            if (reasoning) helper.Transcript.AppendReasoning(text);
            else helper.Transcript.AppendAnswer(text);
        });
    }
}
