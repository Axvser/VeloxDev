using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.Test.Agent.MCP;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow;

/// <summary>
/// The tool surface a model receives through the real <see cref="WorkflowAgentScope.CreateAgent"/> path,
/// which crosses <see cref="AgentInterceptingChatClient"/> and <see cref="WorkflowAgentScope.RefreshRunContext"/>.
/// </summary>
[TestClass]
public class AgentRunToolSurfaceTests
{
    private const string Server = "filesystem";
    private static readonly string[] TodoTools =
        ["todos_add", "todos_complete", "todos_remove", "todos_get_remaining", "todos_get_all"];
    private static readonly string[] ModeTools = ["mode_get", "mode_set"];
    private static readonly string[] HostTools = ["host_keep", "host_switch"];

    [TestMethod]
    public async Task CreateAgent_PreservesProviderTools_AndRefreshesScopeToolsAcrossRequestsAndRuns()
    {
        var connector = new FakeConnector
        {
            Tools = cfg => cfg.Arguments[0] == "C:/second" ? ["write_file"] : ["read_file"],
        };
        var mcp = new McpScope { ConnectOverride = connector.ConnectAsync };
        await mcp.AddAsync(Config("C:/first"));

        await using var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .SetMcps(mcp)
            .SetTodoTracking()
            .SetAgentModes(new AgentModeProviderOptions
            {
                Modes = [new AgentModeProviderOptions.AgentMode("build", "You edit the graph.")],
                DefaultMode = "build",
            })
            .SetContextProvider(s => new HostProvider(s));

        var scripted = new ScriptedChatClient();
        var agent = scope.CreateAgent(scripted, new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "BASE" },
            AIContextProviders = scope.CreateContextProviders(),
        });

        await agent.RunAsync("change the server and switch a tool off");

        Assert.HasCount(3, scripted.Calls, "two tool calls then a final answer");

        AssertHasForeignTools(scripted.Calls[0].Tools);
        CollectionAssert.Contains(scripted.Calls[0].Tools, "ListNodes");
        CollectionAssert.Contains(scripted.Calls[0].Tools, McpAgentToolkit.SetArgumentsName);
        CollectionAssert.Contains(scripted.Calls[0].Tools, AgentToolNameEncoding.ForMcp(Server, "read_file"));

        AssertHasForeignTools(scripted.Calls[1].Tools);
        CollectionAssert.Contains(scripted.Calls[1].Tools, AgentToolNameEncoding.ForMcp(Server, "write_file"));
        CollectionAssert.DoesNotContain(scripted.Calls[1].Tools, AgentToolNameEncoding.ForMcp(Server, "read_file"));
        CollectionAssert.Contains(scripted.Calls[1].Tools, "ListNodes");

        AssertHasForeignTools(scripted.Calls[2].Tools);
        CollectionAssert.DoesNotContain(scripted.Calls[2].Tools, "ListNodes",
            "a dynamic tool switch must take effect on the next model request");
        CollectionAssert.Contains(scripted.Calls[2].Tools, AgentToolNameEncoding.ForMcp(Server, "write_file"));
        CollectionAssert.DoesNotContain(scripted.Calls[2].Tools, AgentToolNameEncoding.ForMcp(Server, "read_file"));

        await agent.RunAsync("next run");

        Assert.HasCount(4, scripted.Calls, "the second run adds one model request");
        AssertHasForeignTools(scripted.Calls[3].Tools);
        CollectionAssert.DoesNotContain(scripted.Calls[3].Tools, "ListNodes");
        CollectionAssert.Contains(scripted.Calls[3].Tools, AgentToolNameEncoding.ForMcp(Server, "write_file"));
        CollectionAssert.DoesNotContain(scripted.Calls[3].Tools, AgentToolNameEncoding.ForMcp(Server, "read_file"));

        foreach (var call in scripted.Calls)
        {
            AssertNoDuplicateToolNames(call.Tools);
            Assert.IsTrue(call.Instructions.Contains("HOST PROVIDER GUIDANCE", StringComparison.Ordinal),
                "host provider instructions must survive the run-context refresh");
            Assert.IsTrue(call.Instructions.Contains("build", StringComparison.Ordinal),
                "framework provider instructions must survive the run-context refresh");
        }
    }

    private static void AssertHasForeignTools(string[] tools)
    {
        CollectionAssert.IsSubsetOf(TodoTools, tools, "todo provider tools must reach the model");
        CollectionAssert.IsSubsetOf(ModeTools, tools, "mode provider tools must reach the model");
        CollectionAssert.IsSubsetOf(HostTools, tools, "host provider tools must reach the model");
    }

    private static void AssertNoDuplicateToolNames(string[] tools)
    {
        var duplicates = tools
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        Assert.IsEmpty(duplicates, $"duplicated tool names: {string.Join(", ", duplicates)}");
    }

    private static McpServerConfiguration Config(string argument) => new()
    {
        Name = Server,
        RunMode = McpServerRunMode.Npx,
        Package = "@modelcontextprotocol/server-filesystem",
        Arguments = [argument],
    };

    private sealed class HostProvider(WorkflowAgentScope scope) : AIContextProvider
    {
        protected override ValueTask<AIContext> ProvideAIContextAsync(
            InvokingContext context, CancellationToken cancellationToken)
            => new(new AIContext
            {
                Instructions = "HOST PROVIDER GUIDANCE",
                Tools =
                [
                    AIFunctionFactory.Create(() => "kept", "host_keep"),
                    AIFunctionFactory.Create(() =>
                    {
                        scope.Config.SetToolEnabled("ListNodes", false);
                        return "switched";
                    }, "host_switch"),
                ],
            });
    }

    private sealed class ScriptedChatClient : IChatClient
    {
        private int _calls;

        public List<CallRecord> Calls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            _calls++;
            Calls.Add(new CallRecord(
                options?.Tools?.Select(t => t.Name).ToArray() ?? [],
                options?.Instructions ?? string.Empty));

            if (_calls == 1)
                return Task.FromResult(FunctionCall("c1", McpAgentToolkit.SetArgumentsName,
                    new Dictionary<string, object?>
                    {
                        ["name"] = Server,
                        ["argumentsJson"] = "[\"C:/second\"]",
                    }));

            if (_calls == 2)
                return Task.FromResult(FunctionCall("c2", "host_switch", new Dictionary<string, object?>()));

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }

        private static ChatResponse FunctionCall(
            string callId, string name, Dictionary<string, object?> arguments)
            => new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(callId, name, arguments)]));
    }

    private sealed record CallRecord(string[] Tools, string Instructions);
}
