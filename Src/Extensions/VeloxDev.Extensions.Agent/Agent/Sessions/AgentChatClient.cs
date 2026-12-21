using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;

namespace VeloxDev.AI.Sessions;

/// <summary>Creates the agent a host should attach the scope's pipeline to.</summary>
public interface IAgentFactory
{
    /// <summary>Builds the agent; the framework attaches the scope pipeline to the returned instance.</summary>
    AIAgent Create(WorkflowAgentScope scope, IChatClient chatClient, ChatClientAgentOptions? options);
}

/// <summary>Extensions that compose the session seams with an <see cref="IChatClient"/> and an agent.</summary>
public static class AgentSessionExtensions
{
    /// <summary>Wraps <paramref name="client"/> so chat interceptors and the model selector run.</summary>
    /// <param name="client">The provider client.</param>
    /// <param name="scope">The scope whose graph-registered services are used.</param>
    /// <returns>The wrapping client.</returns>
    public static IChatClient SetAgentSession(this IChatClient client, WorkflowAgentScope scope)
    {
        if (client is null) throw new ArgumentNullException(nameof(client));
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        return new AgentInterceptingChatClient(client, scope.SessionRouter, scope);
    }

    /// <summary>
    /// Builds an agent through <see cref="IAgentFactory"/> when the graph scope supplies one, otherwise through
    /// the provider's normal <c>AsAIAgent</c>, and attaches the scope's pipeline.
    /// </summary>
    /// <param name="scope">The workflow scope.</param>
    /// <param name="chatClient">The provider client.</param>
    /// <param name="options">Agent options, or <c>null</c> for defaults.</param>
    /// <returns>The agent with the pipeline attached.</returns>
    public static AIAgent CreateAgent(
        this WorkflowAgentScope scope, IChatClient chatClient, ChatClientAgentOptions? options = null)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (chatClient is null) throw new ArgumentNullException(nameof(chatClient));

        // Loading an Agent resolves the durable configuration through the DI store first.
        _ = scope.Config;
        var factory = AgentServiceLookup.All<IAgentFactory>(scope.Tree);
        var sessionClient = chatClient.SetAgentSession(scope);

        AIAgent agent;
        if (factory.Count > 0)
        {
            agent = factory[0].Create(scope, chatClient, options);
        }
        else if (chatClient.GetService<FunctionInvokingChatClient>() is not null)
        {
            // The host already owns the loop; adding a second one would nest two invocation cycles.
            agent = sessionClient.AsAIAgent(options ?? new ChatClientAgentOptions());
        }
        else
        {
            var toolLoop = new FunctionInvokingChatClient(sessionClient)
            {
                MaximumIterationsPerRequest = scope.MaxToolIterationsPerRequest,
            };
            agent = toolLoop.AsAIAgent(options ?? new ChatClientAgentOptions());
        }

        return agent.SetPipeline(scope.Pipeline);
    }
}

// 每次调用都先过模型选择器与 chat 拦截器；流式更新只观察，不替换。
internal sealed class AgentInterceptingChatClient(
    IChatClient inner, AgentSessionRouter router, WorkflowAgentScope scope) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        options = scope.RefreshRunContext(options);
        var request = await router.BeforeChatAsync(
            messages as IReadOnlyList<ChatMessage> ?? [.. messages], options, cancellationToken).ConfigureAwait(false);
        var response = await base.GetResponseAsync(request.Messages, request.Options, cancellationToken).ConfigureAwait(false);
        return await router.AfterChatAsync(request, response, cancellationToken).ConfigureAwait(false);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        options = scope.RefreshRunContext(options);
        var request = await router.BeforeChatAsync(
            messages as IReadOnlyList<ChatMessage> ?? [.. messages], options, cancellationToken).ConfigureAwait(false);

        await foreach (var update in base
            .GetStreamingResponseAsync(request.Messages, request.Options, cancellationToken)
            .WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            await router.ObserveStreamingAsync(request, update, cancellationToken).ConfigureAwait(false);
            yield return update;
        }
    }
}
