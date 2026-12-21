using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.MCP;

[TestClass]
public class McpToolRefreshTests
{
    [TestMethod]
    public async Task FunctionLoop_SeesRefreshedMcpToolsWithoutStartingANewRun()
    {
        var connector = new FakeConnector
        {
            Tools = cfg => cfg.Arguments[0] == "C:/second" ? ["write_file"] : ["read_file"],
        };
        var mcp = new McpScope();
        mcp.ConnectOverride = connector.ConnectAsync;
        await mcp.AddAsync(Config("C:/first"));

        await using var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).SetMcps(mcp);
        var inner = new ScriptedChatClient();
        var loop = new FunctionInvokingChatClient(inner.SetAgentSession(scope))
        {
            MaximumIterationsPerRequest = 4,
        };
        var options = new ChatOptions { Instructions = "BASE" };

        var response = await loop.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "change args")], options, CancellationToken.None);

        Assert.AreEqual("done", response.Text);
        var expected = AgentToolNameEncoding.ForMcp("filesystem", "write_file");
        Assert.IsTrue(inner.SecondCallTools.Contains(expected),
            $"the next model request must see the new server tools: {string.Join(", ", inner.SecondCallTools)}");
    }

    private static McpServerConfiguration Config(string argument) => new()
    {
        Name = "filesystem",
        RunMode = McpServerRunMode.Npx,
        Package = "@modelcontextprotocol/server-filesystem",
        Arguments = [argument],
    };

    private sealed class ScriptedChatClient : IChatClient
    {
        private int _calls;

        public IReadOnlyList<string> SecondCallTools { get; private set; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            _calls++;
            if (_calls == 1)
            {
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [
                    new FunctionCallContent("c1", McpAgentToolkit.SetArgumentsName,
                        new Dictionary<string, object?>
                        {
                            ["name"] = "filesystem",
                            ["argumentsJson"] = "[\"C:/second\"]",
                        }),
                ])));
            }

            if (_calls == 2)
            {
                SecondCallTools = options?.Tools?.Select(static tool => tool.Name).ToArray() ?? [];
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
