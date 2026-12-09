using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

// 每 scope 一个的会话 seam：建当前 session 上下文、转发给 observer/sink/store、串行应用 interceptor。
// session 是传进来的值，不建 per-session DI scope。
internal sealed class AgentSessionRouter
{
    private readonly VeloxDev.AI.Workflow.WorkflowAgentScope _scope;
    private readonly ITreeComponent _tree;
    private readonly IReadOnlyList<IAgentSessionAccessor> _accessors;
    private readonly IReadOnlyList<IAgentSessionObserver> _observers;
    private readonly IReadOnlyList<IAgentSessionInterceptor> _interceptors;
    private readonly IReadOnlyList<IAgentMessageStore> _stores;
    private readonly IReadOnlyList<IAgentAuditSink> _audits;
    private readonly IReadOnlyList<IAgentToolInterceptor> _toolInterceptors;
    private readonly IReadOnlyList<IAgentToolResultTransformer> _resultTransformers;
    private readonly IReadOnlyList<IAgentChatInterceptor> _chatInterceptors;
    private readonly IReadOnlyList<IAgentModelSelector> _modelSelectors;
    private readonly IReadOnlyList<IAgentPromptInterceptor> _promptInterceptors;
    private readonly ConditionalWeakTable<object, string> _sessionIds = new();
    private readonly AsyncLocal<AgentSessionContext?> _current = new();

    private AgentSessionRouter(VeloxDev.AI.Workflow.WorkflowAgentScope scope)
    {
        _scope = scope;
        _tree = scope.Tree;
        _accessors = AgentServiceLookup.All<IAgentSessionAccessor>(_tree);
        _observers = AgentServiceLookup.All<IAgentSessionObserver>(_tree);
        _interceptors = AgentServiceLookup.All<IAgentSessionInterceptor>(_tree);
        _stores = AgentServiceLookup.All<IAgentMessageStore>(_tree);
        _audits = AgentServiceLookup.All<IAgentAuditSink>(_tree);
        _toolInterceptors = AgentServiceLookup.All<IAgentToolInterceptor>(_tree);
        _resultTransformers = AgentServiceLookup.All<IAgentToolResultTransformer>(_tree);
        _chatInterceptors = AgentServiceLookup.All<IAgentChatInterceptor>(_tree);
        _modelSelectors = AgentServiceLookup.All<IAgentModelSelector>(_tree);
        _promptInterceptors = AgentServiceLookup.All<IAgentPromptInterceptor>(_tree);
    }

    internal static AgentSessionRouter Create(VeloxDev.AI.Workflow.WorkflowAgentScope scope) => new(scope);

    internal AgentSessionContext? Current => _current.Value;

    // 建上下文并加载历史；由调用方 Push 到当前执行流。
    internal async ValueTask<AgentSessionContext> CreateContextAsync(
        object? nativeSession, CancellationToken cancellationToken)
    {
        var metadata = await ReadMetadataAsync(nativeSession, cancellationToken).ConfigureAwait(false);
        var sessionId = nativeSession is null ? null : _sessionIds.GetValue(nativeSession, _ => Guid.NewGuid().ToString("N"));
        var context = new AgentSessionContext(sessionId, nativeSession, _tree, metadata) { Scope = _scope };

        if (_stores.Count == 0) return context;

        var history = new List<AgentSessionMessage>();
        foreach (var store in _stores)
        {
            try
            {
                foreach (var message in await store.LoadAsync(context, cancellationToken).ConfigureAwait(false))
                    history.Add(message);
            }
            catch
            {
                // A store that cannot read must not prevent the run.
            }
        }

        return history.Count == 0 ? context : context with { History = history };
    }

    // 把上下文压进调用方的执行流，lease 释放时恢复。
    internal IDisposable Push(AgentSessionContext context)
    {
        var previous = _current.Value;
        _current.Value = context;
        return new SessionLease(this, previous);
    }

    // 把管线事件映射成会话消息；工具事件由 TrackedAIFunction 带完整数据单独上报，这里跳过。
    internal async ValueTask PublishEventAsync(AgentEvent agentEvent, CancellationToken cancellationToken)
    {
        // Tool events are reported with full invocation/result by TrackedAIFunction; forwarding the
        // pipeline's name-only events as well would duplicate every call.
        (AgentMessageKind Kind, AgentMessageDirection Direction)? mapped = agentEvent switch
        {
            AgentTurnStarted => (AgentMessageKind.TurnStarted, AgentMessageDirection.Internal),
            AgentTurnCompleted => (AgentMessageKind.TurnCompleted, AgentMessageDirection.Internal),
            AgentTurnFaulted => (AgentMessageKind.TurnFaulted, AgentMessageDirection.Internal),
            AgentTextDelta => (AgentMessageKind.AssistantText, AgentMessageDirection.Outbound),
            AgentReasoningDelta => (AgentMessageKind.Reasoning, AgentMessageDirection.Outbound),
            AgentMediaReceived => (AgentMessageKind.Media, AgentMessageDirection.Outbound),
            AgentUsageReported => (AgentMessageKind.Usage, AgentMessageDirection.Outbound),
            _ => null,
        };

        if (mapped is not { } value) return;

        await InterceptAndDispatchAsync(
            new AgentSessionMessage(value.Kind, value.Direction, Current?.SessionId, agentEvent),
            cancellationToken).ConfigureAwait(false);
    }

    // 入站消息先过拦截器，被丢弃的不会交给 inner agent。
    internal async ValueTask<IReadOnlyList<ChatMessage>> ProcessInboundAsync(
        IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var result = new List<ChatMessage>(messages.Count);
        foreach (var message in messages)
        {
            var kind = message.Role == ChatRole.System ? AgentMessageKind.SystemContext
                : message.Role == ChatRole.User ? AgentMessageKind.UserMessage
                : message.Role == ChatRole.Assistant ? AgentMessageKind.AssistantText
                : message.Role == ChatRole.Tool ? AgentMessageKind.ToolResult
                : AgentMessageKind.SystemContext;
            var forwarded = new AgentSessionMessage(kind, AgentMessageDirection.Inbound, Current?.SessionId, message);
            var intercepted = await InterceptAsync(forwarded, cancellationToken).ConfigureAwait(false);
            if (intercepted is null) continue;

            result.Add(intercepted.Content as ChatMessage ?? message);
            await DispatchAsync(intercepted, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    internal async ValueTask<ToolInvocation> BeforeToolAsync(ToolInvocation invocation, CancellationToken cancellationToken)
    {
        await InterceptAndDispatchAsync(
            new AgentSessionMessage(
                AgentMessageKind.ToolCall, AgentMessageDirection.Outbound,
                Current?.SessionId, invocation, invocation.Name),
            cancellationToken).ConfigureAwait(false);

        foreach (var interceptor in _toolInterceptors)
            invocation = await interceptor.BeforeAsync(Context, invocation, cancellationToken).ConfigureAwait(false);
        return invocation;
    }

    // 拒绝/失败路径只上报，不过成功路径的结果变换。
    internal ValueTask ReportToolResultAsync(
        ToolInvocation invocation,
        object? result,
        AgentToolOutcome outcome,
        TimeSpan elapsed,
        Exception? error,
        CancellationToken cancellationToken)
        => InterceptAndDispatchAsync(
            new AgentSessionMessage(
                AgentMessageKind.ToolResult, AgentMessageDirection.Outbound,
                Current?.SessionId,
                new AgentToolResult(invocation, result?.ToString() ?? string.Empty, outcome, elapsed, error),
                invocation.Name),
            cancellationToken);

    internal async ValueTask<object?> AfterToolAsync(
        ToolInvocation invocation,
        object? result,
        AgentToolOutcome outcome,
        TimeSpan elapsed,
        Exception? error,
        CancellationToken cancellationToken)
    {
        if (outcome == AgentToolOutcome.Succeeded)
        {
            foreach (var transformer in _resultTransformers)
                result = await transformer.TransformAsync(Context, invocation, result, cancellationToken).ConfigureAwait(false);

            var completed = new AgentToolResult(invocation, result?.ToString() ?? string.Empty, outcome, elapsed);
            foreach (var interceptor in _toolInterceptors)
                result = await interceptor.AfterAsync(Context, invocation, completed, cancellationToken).ConfigureAwait(false);

            await InterceptAndDispatchAsync(
                new AgentSessionMessage(
                    AgentMessageKind.ToolResult, AgentMessageDirection.Outbound,
                    Current?.SessionId,
                    new AgentToolResult(invocation, result?.ToString() ?? string.Empty, outcome, elapsed),
                    invocation.Name),
                cancellationToken).ConfigureAwait(false);
            return result;
        }

        var failed = new AgentToolResult(invocation, result?.ToString() ?? string.Empty, outcome, elapsed, error);
        foreach (var interceptor in _toolInterceptors)
            await interceptor.AfterAsync(Context, invocation, failed, cancellationToken).ConfigureAwait(false);

        await InterceptAndDispatchAsync(
            new AgentSessionMessage(
                AgentMessageKind.ToolResult, AgentMessageDirection.Outbound,
                Current?.SessionId, failed, invocation.Name),
            cancellationToken).ConfigureAwait(false);
        return result;
    }

    internal async ValueTask<AgentChatRequest> BeforeChatAsync(
        IReadOnlyList<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        var request = new AgentChatRequest(messages, options);

        // ChatOptions.Instructions is the final system context the provider will see; forward it as a
        // session message so observers see what the model was actually told.
        if (options?.Instructions is { Length: > 0 } instructions)
        {
            await InterceptAndDispatchAsync(
                new AgentSessionMessage(
                    AgentMessageKind.SystemContext, AgentMessageDirection.Inbound,
                    Current?.SessionId, instructions),
                cancellationToken).ConfigureAwait(false);
        }

        foreach (var selector in _modelSelectors)
        {
            if (selector.SelectModel(request, Current) is not { Length: > 0 } model) continue;
            request = request with { Options = (request.Options ?? new ChatOptions()).Clone() };
            request.Options!.ModelId = model;
            break;
        }

        foreach (var interceptor in _chatInterceptors)
        {
            try
            {
                request = await interceptor.BeforeAsync(request, Current, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // An interceptor that cannot answer must not stop the model call; keep the last good request.
            }
        }

        return request;
    }

    internal async ValueTask<ChatResponse> AfterChatAsync(
        AgentChatRequest request, ChatResponse response, CancellationToken cancellationToken)
    {
        foreach (var interceptor in _chatInterceptors)
        {
            try
            {
                response = await interceptor.AfterAsync(request, response, Current, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Fall back to the provider's response.
            }
        }

        return response;
    }

    internal async ValueTask ObserveStreamingAsync(
        AgentChatRequest request, ChatResponseUpdate update, CancellationToken cancellationToken)
    {
        foreach (var interceptor in _chatInterceptors)
        {
            try
            {
                await interceptor.OnStreamingAsync(request, update, Current, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Streaming observation is best-effort.
            }
        }
    }

    internal string TransformPrompt(string prompt)
    {
        foreach (var interceptor in _promptInterceptors)
        {
            try
            {
                prompt = interceptor.Transform(Current, prompt);
            }
            catch
            {
                // Keep the previous prompt.
            }
        }

        return prompt;
    }

    private AgentSessionContext Context => Current ?? new AgentSessionContext(null, null, _tree) { Scope = _scope };

    private async ValueTask<IReadOnlyDictionary<string, object?>?> ReadMetadataAsync(
        object? nativeSession, CancellationToken cancellationToken)
    {
        Dictionary<string, object?>? merged = null;
        foreach (var accessor in _accessors)
        {
            try
            {
                if (await accessor.GetMetadataAsync(nativeSession, _tree, cancellationToken).ConfigureAwait(false) is not { } metadata)
                    continue;

                merged ??= [];
                foreach (var pair in metadata) merged[pair.Key] = pair.Value;
            }
            catch
            {
                // Metadata is optional.
            }
        }

        return merged;
    }

    private async ValueTask<AgentSessionMessage?> InterceptAsync(
        AgentSessionMessage message, CancellationToken cancellationToken)
    {
        AgentSessionMessage? current = message;
        foreach (var interceptor in _interceptors)
        {
            if (current is null) return null;
            try
            {
                current = await interceptor.InterceptAsync(Context, current, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Fail open: keep the message as it was.
            }
        }

        return current;
    }

    private async ValueTask InterceptAndDispatchAsync(AgentSessionMessage message, CancellationToken cancellationToken)
    {
        var intercepted = await InterceptAsync(message, cancellationToken).ConfigureAwait(false);
        if (intercepted is not null)
            await DispatchAsync(intercepted, cancellationToken).ConfigureAwait(false);
    }

    // Observation, audit and persistence are best-effort: a broken sink must not break the run.
    private async ValueTask DispatchAsync(AgentSessionMessage message, CancellationToken cancellationToken)
    {
        var session = Context;
        var stamped = message with
        {
            SessionId = message.SessionId ?? session.SessionId,
            Timestamp = message.Timestamp ?? DateTimeOffset.Now,
        };

        foreach (var observer in _observers)
        {
            try { await observer.OnMessageAsync(session, stamped, cancellationToken).ConfigureAwait(false); }
            catch { /* observation only */ }
        }

        foreach (var audit in _audits)
        {
            try { await audit.WriteAsync(session, stamped, cancellationToken).ConfigureAwait(false); }
            catch { /* audit only */ }
        }

        foreach (var store in _stores)
        {
            try { await store.SaveAsync(session, stamped, cancellationToken).ConfigureAwait(false); }
            catch { /* persistence only */ }
        }
    }

    private sealed class SessionLease(AgentSessionRouter router, AgentSessionContext? previous) : IDisposable
    {
        private AgentSessionRouter? _router = router;

        public void Dispose()
        {
            var router = Interlocked.Exchange(ref _router, null);
            if (router is not null) router._current.Value = previous;
        }
    }
}
