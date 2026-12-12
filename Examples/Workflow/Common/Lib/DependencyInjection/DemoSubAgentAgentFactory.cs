using System;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using System.ClientModel;
using VeloxDev.AI;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;

namespace Demo.DependencyInjection;

/// <summary>
/// Builds a child agent from the demo's chat endpoint. The requested model name is passed through; an unknown
/// name is the host's error, not a silent downgrade.
/// </summary>
public sealed class DemoSubAgentAgentFactory : ISubAgentAgentFactory
{
    private const string EnvironmentVariableName = "API_KEY_DEEPSEEK";
    private const string Endpoint = "https://api.deepseek.com";
    private const string DefaultModel = "deepseek-v4-flash";

    private const string Instructions =
        "You are a sub-agent dispatched in the background by the workflow Agent. The task is the user message; "
        + "decide what is reasonable and proceed, then answer with a concise report. Use only the tools you were "
        + "given; do not try to obtain others.";

    /// <inheritdoc />
    public AIAgent Create(WorkflowAgentScope scope, string? model)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var apiKey = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                $"Environment variable '{EnvironmentVariableName}' is not configured; the demo cannot build a sub-agent.");
        }

        // 子代理走同一个 provider，也有同一段 DSML 降级；修复层与主代理一致。
        var chatClient = new DsmlToolCallRepairChatClient(
            new OpenAIClient(
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions { Endpoint = new Uri(Endpoint) })
                .GetChatClient(string.IsNullOrWhiteSpace(model) ? DefaultModel : model)
                .AsIChatClient());

        return scope.CreateAgent(chatClient, new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = Instructions },
            AIContextProviders = scope.CreateContextProviders(),
        });
    }
}
