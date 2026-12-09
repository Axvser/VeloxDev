using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.AI.Sessions;

/// <summary>What one session message carries.</summary>
public enum AgentMessageKind
{
    /// <summary>System instructions or context contributed to the model.</summary>
    SystemContext,

    /// <summary>A user message, including attachments.</summary>
    UserMessage,

    /// <summary>A fragment of the model's reasoning.</summary>
    Reasoning,

    /// <summary>A tool is about to run; the content is a <see cref="ToolInvocation"/>.</summary>
    ToolCall,

    /// <summary>A tool finished; the content is an <see cref="AgentToolResult"/>.</summary>
    ToolResult,

    /// <summary>A fragment of the model's visible answer.</summary>
    AssistantText,

    /// <summary>Media produced by the model.</summary>
    Media,

    /// <summary>Token usage reported by the provider.</summary>
    Usage,

    /// <summary>A turn started.</summary>
    TurnStarted,

    /// <summary>A turn completed.</summary>
    TurnCompleted,

    /// <summary>A turn failed or was cancelled.</summary>
    TurnFaulted,
}

/// <summary>Which side of the session a message travels on.</summary>
public enum AgentMessageDirection
{
    /// <summary>From the host or user into the model.</summary>
    Inbound,

    /// <summary>From the model or its tools out to the host.</summary>
    Outbound,

    /// <summary>Internal boundary or accounting.</summary>
    Internal,
}

/// <summary>
/// The session a message belongs to. Passed to every session seam; the registry never creates a DI scope per
/// session, so this object is the per-session carrier.
/// </summary>
/// <param name="SessionId">A stable id for the native session, or <c>null</c> for a stateless run.</param>
/// <param name="NativeSession">The framework's <c>AgentSession</c>, when the run supplied one.</param>
/// <param name="Tree">The workflow tree the scope is bound to.</param>
/// <param name="Metadata">Extra facts supplied by <see cref="IAgentSessionAccessor"/>.</param>
/// <param name="History">Messages loaded by <see cref="IAgentMessageStore"/> at session start.</param>
public sealed record AgentSessionContext(
    string? SessionId,
    object? NativeSession,
    ITreeComponent Tree,
    IReadOnlyDictionary<string, object?>? Metadata = null,
    IReadOnlyList<AgentSessionMessage>? History = null)
{
    /// <summary>The scope that raised the run; use <see cref="WorkflowAgentScope.IsSpawnedChild"/> to separate roots from sub-agents.</summary>
    public WorkflowAgentScope? Scope { get; init; }
}

/// <summary>One message observed, forwarded or intercepted between the host, the model and its tools.</summary>
/// <param name="Kind">What the message is.</param>
/// <param name="Direction">Which side it travels on.</param>
/// <param name="SessionId">The session's stable id, when one exists.</param>
/// <param name="Content">The payload; its type follows <paramref name="Kind"/>.</param>
/// <param name="CorrelationId">A turn or tool-call id that ties a start to its completion.</param>
/// <param name="Timestamp">When the message was observed.</param>
/// <param name="Metadata">Extra facts for this message.</param>
public sealed record AgentSessionMessage(
    AgentMessageKind Kind,
    AgentMessageDirection Direction,
    string? SessionId,
    object? Content,
    string? CorrelationId = null,
    DateTimeOffset? Timestamp = null,
    IReadOnlyDictionary<string, object?>? Metadata = null);

/// <summary>How one tool call ended, in the shape the session seams receive.</summary>
/// <param name="Invocation">The call that ran.</param>
/// <param name="Result">The result as the model would receive it.</param>
/// <param name="Outcome">Whether it succeeded, was refused, or threw.</param>
/// <param name="Elapsed">Wall-clock duration.</param>
/// <param name="Error">The exception, when <paramref name="Outcome"/> is <see cref="AgentToolOutcome.Failed"/>.</param>
public sealed record AgentToolResult(
    ToolInvocation Invocation,
    string Result,
    AgentToolOutcome Outcome,
    TimeSpan Elapsed,
    Exception? Error = null);

/// <summary>One request crossing the chat-client boundary.</summary>
/// <param name="Messages">The messages about to be sent.</param>
/// <param name="Options">The chat options, or <c>null</c>.</param>
public sealed record AgentChatRequest(
    IReadOnlyList<ChatMessage> Messages,
    ChatOptions? Options);

/// <summary>A sub-agent lifecycle observation.</summary>
/// <param name="Id">The sub-agent row id.</param>
/// <param name="ParentId">The parent row id, or <c>null</c> for a root scope.</param>
/// <param name="Task">The task text the sub-agent was given.</param>
/// <param name="State">Current state: spawned / completed / failed / cancelled.</param>
/// <param name="Depth">The child depth.</param>
public sealed record SubAgentObservation(
    string Id,
    string? ParentId,
    string Task,
    SubAgentObservationState State,
    int Depth);

/// <summary>The lifecycle point a <see cref="SubAgentObservation"/> reports.</summary>
public enum SubAgentObservationState
{
    /// <summary>The child was queued.</summary>
    Spawned,

    /// <summary>The child returned a result.</summary>
    Completed,

    /// <summary>The child failed.</summary>
    Failed,

    /// <summary>The child was cancelled.</summary>
    Cancelled,
}

/// <summary>Observes every session message; cannot change it.</summary>
public interface IAgentSessionObserver
{
    /// <summary>Receives one message in order.</summary>
    ValueTask OnMessageAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}

/// <summary>Intercepts every session message; may replace it or drop it by returning <c>null</c>.</summary>
/// <remarks>
/// Exceptions from an interceptor are not allowed to break a run: event and outbound paths fail open (the
/// original message is used), while the inbound path also keeps the original. Tool interception is the exception —
/// a tool interceptor that throws fails the call, because it ran at the point where the invocation is decided.
/// </remarks>
public interface IAgentSessionInterceptor
{
    /// <summary>Returns the message to use, or <c>null</c> to drop it.</summary>
    ValueTask<AgentSessionMessage?> InterceptAsync(
        AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}

/// <summary>Supplies session metadata (user id, tenant, locale) when a session context is created.</summary>
public interface IAgentSessionAccessor
{
    /// <summary>Returns metadata for the run, or <c>null</c> for none.</summary>
    ValueTask<IReadOnlyDictionary<string, object?>?> GetMetadataAsync(
        object? nativeSession, ITreeComponent tree, CancellationToken cancellationToken);
}

/// <summary>Persists forwarded session messages and reloads that log at the next session start.</summary>
/// <remarks>
/// This is a message log, not MAF's <c>AgentSessionStore</c>: the framework's store persists the agent's
/// own session state and is what <c>SerializeSessionAsync</c> / <c>ForkSessionAsync</c> operate on. Use both
/// when a host needs durable conversations and a durable audit/display log.
/// </remarks>
public interface IAgentMessageStore
{
    /// <summary>Saves one message.</summary>
    ValueTask SaveAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);

    /// <summary>Loads prior messages for the session; empty when there is no history.</summary>
    ValueTask<IReadOnlyList<AgentSessionMessage>> LoadAsync(AgentSessionContext session, CancellationToken cancellationToken);
}

/// <summary>Structured audit stream for sessions and tool calls.</summary>
public interface IAgentAuditSink
{
    /// <summary>Writes one audit record.</summary>
    ValueTask WriteAsync(AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken);
}

/// <summary>Transforms the invocation before a tool runs and/or the result after it returns.</summary>
public interface IAgentToolInterceptor
{
    /// <summary>Returns the invocation to run; the arguments may be changed, the name may not.</summary>
    ValueTask<ToolInvocation> BeforeAsync(
        AgentSessionContext session, ToolInvocation invocation, CancellationToken cancellationToken);

    /// <summary>Returns the result the model will see.</summary>
    ValueTask<object?> AfterAsync(
        AgentSessionContext session, ToolInvocation invocation, AgentToolResult result, CancellationToken cancellationToken);
}

/// <summary>Post-processes a successful tool result before it is capped and reported.</summary>
public interface IAgentToolResultTransformer
{
    /// <summary>Returns the transformed result.</summary>
    ValueTask<object?> TransformAsync(
        AgentSessionContext session, ToolInvocation invocation, object? result, CancellationToken cancellationToken);
}

/// <summary>Rewrites the rendered system prompt.</summary>
public interface IAgentPromptInterceptor
{
    /// <summary>Returns the prompt to use.</summary>
    string Transform(AgentSessionContext? session, string prompt);
}

/// <summary>Contributes user identity or other per-user context to the prompt.</summary>
public interface IAgentUserContextProvider
{
    /// <summary>Returns a prompt fragment, or <c>null</c> for none.</summary>
    ValueTask<string?> GetContextAsync(AgentSessionContext? session, CancellationToken cancellationToken);
}

/// <summary>Intercepts chat requests and responses at the <c>IChatClient</c> boundary.</summary>
public interface IAgentChatInterceptor
{
    /// <summary>Returns the request to send.</summary>
    ValueTask<AgentChatRequest> BeforeAsync(
        AgentChatRequest request, AgentSessionContext? session, CancellationToken cancellationToken);

    /// <summary>Returns the response the caller sees.</summary>
    ValueTask<ChatResponse> AfterAsync(
        AgentChatRequest request, ChatResponse response, AgentSessionContext? session, CancellationToken cancellationToken);

    /// <summary>Observes one streaming update; the update itself is not replaced.</summary>
    ValueTask OnStreamingAsync(
        AgentChatRequest request, ChatResponseUpdate update, AgentSessionContext? session, CancellationToken cancellationToken);
}

/// <summary>Selects the model per request.</summary>
public interface IAgentModelSelector
{
    /// <summary>Returns the model id to use, or <c>null</c> to leave the request unchanged.</summary>
    string? SelectModel(AgentChatRequest request, AgentSessionContext? session);
}

/// <summary>Supplies the context window / output limits used for automatic compaction.</summary>
public interface IAgentContextCompactionPolicy
{
    /// <summary>Returns the model's limits, or <c>false</c> when this policy does not apply.</summary>
    bool TryGetLimits(out int maxContextWindowTokens, out int maxOutputTokens);
}

/// <summary>Contributes MCP server configurations to a scope.</summary>
public interface IMcpServerProvider
{
    /// <summary>Returns the servers to register.</summary>
    IReadOnlyList<VeloxDev.AI.MCP.McpServerConfiguration> GetServers();
}

/// <summary>Contributes initial permission rules.</summary>
public interface IAgentPermissionRuleProvider
{
    /// <summary>Returns the rules to apply when the host configured none.</summary>
    IReadOnlyList<VeloxDev.AI.Safety.AgentPermissionRule> GetRules();
}

/// <summary>Contributes the initial permission mode.</summary>
public interface IAgentPermissionModeProvider
{
    /// <summary>Returns the mode to start in when the host configured none.</summary>
    VeloxDev.AI.Safety.AgentPermissionMode? GetMode();
}

/// <summary>Observes sub-agent lifecycle.</summary>
public interface ISubAgentObserver
{
    /// <summary>Receives one lifecycle observation.</summary>
    ValueTask OnEventAsync(SubAgentObservation observation, CancellationToken cancellationToken);
}

/// <summary>Supplies the synchronization context the scope should marshal onto.</summary>
public interface IAgentSynchronizationContextProvider
{
    /// <summary>Returns the context, or <c>null</c> for none.</summary>
    SynchronizationContext? GetContext();
}
