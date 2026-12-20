using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;


namespace VeloxDev.Extensions.Test.Agent.SubAgents;

internal sealed class ToolCallingChatClient(
    string toolName, int repeat = 1, string answer = "done", IDictionary<string, object?>? arguments = null) : IChatClient
{
    /// <summary>How many times the child asked for the tool, so a test can tell a loop from a one-shot.</summary>
    public int ToolRequests { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (ToolRequests >= repeat)
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

        ToolRequests++;
        var call = new FunctionCallContent(
            $"call-{ToolRequests}", toolName,
            arguments is null ? null : new Dictionary<string, object?>(arguments));
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [call])));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}