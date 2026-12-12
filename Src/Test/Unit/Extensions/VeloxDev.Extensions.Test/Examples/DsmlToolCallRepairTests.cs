using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Demo.DependencyInjection;

namespace VeloxDev.Extensions.Test.Examples;

[TestClass]
public class DsmlToolCallRepairTests
{
    private const string Envelope = """
        <｜｜DSML｜｜ calls>
        <｜｜DSML｜｜ invoke name="GetCompiledRunStatus">
        <｜｜DSML｜｜ parameter name="handle" string="true">run-4</｜｜DSML｜｜ parameter>
        <｜｜DSML｜｜ parameter name="maxDataChars" string="false">200</｜｜DSML｜｜ parameter>
        </｜｜DSML｜｜ invoke>
        </｜｜DSML｜｜ calls>
        """;

    [TestMethod]
    public async Task Streaming_OneTextUpdate_TurnsTheEnvelopeIntoAFunctionCall()
    {
        var updates = await RunStreamingAsync(
            Update(new TextContent("正在查询。\n" + Envelope)));

        var text = TextOf(updates);
        var call = SingleCall(updates);

        Assert.AreEqual("正在查询。\n", text);
        Assert.AreEqual("GetCompiledRunStatus", call.Name);
        Assert.AreEqual("run-4", call.Arguments!["handle"]);
        Assert.AreEqual(200, ((JsonElement)call.Arguments!["maxDataChars"]!).GetInt32());
    }

    [TestMethod]
    public async Task Streaming_SplitAcrossUpdates_StillProducesOneCall()
    {
        // The provider may split the envelope at any character. Hold only the bytes that could still
        // become a marker; everything before it has to stream through.
        var chunks = Chunk("前缀。" + Envelope + "后缀。", 7);
        var updates = await RunStreamingAsync([.. chunks.Select(t => Update(new TextContent(t)))]);

        Assert.AreEqual("前缀。后缀。", TextOf(updates));
        Assert.AreEqual("GetCompiledRunStatus", SingleCall(updates).Name);
    }

    [TestMethod]
    public async Task Streaming_TextWithoutAMarker_PassesThroughUnchanged()
    {
        var updates = await RunStreamingAsync(
            Update(new TextContent("a < b 是普通文本，没有 DS")),
            Update(new TextContent("ML 标记。")));

        Assert.AreEqual("a < b 是普通文本，没有 DSML 标记。", TextOf(updates));
        Assert.IsFalse(updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Any());
    }

    [TestMethod]
    public async Task NonStreaming_RepairsTheWholeMessage()
    {
        var message = new ChatMessage(ChatRole.Assistant, "查询结果：" + Envelope);
        var client = new DsmlToolCallRepairChatClient(new ScriptedClient([], new ChatResponse(message)));

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "q")]);

        var contents = response.Messages[0].Contents;
        var text = string.Concat(contents.OfType<TextContent>().Select(t => t.Text));
        var call = contents.OfType<FunctionCallContent>().Single();

        Assert.AreEqual("查询结果：", text);
        Assert.AreEqual("GetCompiledRunStatus", call.Name);
    }

    [TestMethod]
    public async Task Streaming_ABrokenEnvelopeAtEndOfStream_IsDropped()
    {
        // Leaving an unterminated marker on screen is worse than losing an envelope that never carried a
        // complete call: the former shows the user garbage, the latter at least ends the turn cleanly.
        var updates = await RunStreamingAsync(
            Update(new TextContent("前缀。<｜｜DSML｜｜ calls>\n<｜｜DSML｜｜ invoke name=\"X\">")));

        Assert.AreEqual("前缀。", TextOf(updates));
    }

    [TestMethod]
    public async Task Streaming_InvokeWithoutCalls_IsStillRepaired()
    {
        var updates = await RunStreamingAsync(Update(new TextContent(
            "<｜｜DSML｜｜ invoke name=\"ListNodes\"></｜｜DSML｜｜ invoke>")));

        Assert.AreEqual(string.Empty, TextOf(updates));
        Assert.AreEqual("ListNodes", SingleCall(updates).Name);
        Assert.IsNull(SingleCall(updates).Arguments);
    }

    [TestMethod]
    public async Task Streaming_EnvelopeInReasoning_IsRepairedAndReasoningSurvives()
    {
        // DeepSeek can write the envelope into reasoning_content; a repair that only scans TextContent
        // leaves the turn with an empty answer and no call.
        var updates = await RunStreamingAsync(
            Update(new TextReasoningContent("先查一下。\n" + Envelope)));

        Assert.AreEqual("先查一下。\n", string.Concat(
            updates.SelectMany(u => u.Contents).OfType<TextReasoningContent>().Select(t => t.Text)));
        Assert.AreEqual("GetCompiledRunStatus", SingleCall(updates).Name);
    }

    [TestMethod]
    public async Task Streaming_UnterminatedCallsWrapper_StillEmitsCompleteInvokes()
    {
        var updates = await RunStreamingAsync(Update(new TextContent(
            "<｜｜DSML｜｜ calls>\n<｜｜DSML｜｜ invoke name=\"ListNodes\"></｜｜DSML｜｜ invoke>")));

        Assert.AreEqual(string.Empty, TextOf(updates));
        Assert.AreEqual("ListNodes", SingleCall(updates).Name);
    }

    [TestMethod]
    public async Task SyntheticCallBeforeStop_IsInvokedByTheFunctionLoop()
    {
        // This mirrors the live stream that ended silently: text, then a synthetic call, then the
        // provider's stop chunk. The loop must still invoke the call.
        var fake = new StopSequenceClient();
        var client = fake.AsBuilder().UseFunctionInvocation().Build();
        var options = new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(() => { fake.ToolRuns++; return "ok"; }, "ClearFinishedRuns")],
        };

        var text = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "q")], options))
        {
            text.Append(update.Text);
        }

        Assert.AreEqual(1, fake.ToolRuns, "the synthetic call must run");
        Assert.AreEqual(2, fake.Calls, "the model must be asked again with the tool result");
        StringAssert.EndsWith(text.ToString(), "done");
    }

    [TestMethod]
    public async Task RepairedCall_RunsThroughTheFunctionInvokingClient()
    {
        // The repair has to sit below the framework's function-invocation loop: the call it produces must
        // actually run, and the model must be asked again with the tool's result.
        var fake = new DsmlThenAnswerClient();
        var client = new DsmlToolCallRepairChatClient(fake)
            .AsBuilder()
            .UseFunctionInvocation()
            .Build();

        var options = new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(
                (string handle, int maxDataChars) =>
                {
                    fake.ToolRuns++;
                    return "run-4 status";
                },
                "GetCompiledRunStatus")],
        };

        var text = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "status?")], options))
        {
            text.Append(update.Text);
        }

        Assert.AreEqual(2, fake.Calls, "the model must be asked again after the tool result");
        Assert.AreEqual(1, fake.ToolRuns);
        Assert.AreEqual("done", text.ToString());
    }

    [TestMethod]
    public async Task RepairedUnknownCall_GetsAResultAndTheModelContinues()
    {
        // The framework answers an unknown call with a "not found" result and asks the model again. Dropping
        // the call instead would end the turn with no visible answer — the silent stop this guards against.
        var fake = new DsmlThenAnswerClient("ListDirectory");
        var client = new DsmlToolCallRepairChatClient(fake)
            .AsBuilder()
            .UseFunctionInvocation()
            .Build();

        var options = new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(() => "ok", "ListNodes")],
        };

        var text = new StringBuilder();
        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "look")], options))
        {
            text.Append(update.Text);
        }

        Assert.AreEqual(2, fake.Calls, "the model must be asked again after the not-found result");
        Assert.AreEqual("done", text.ToString());
    }

    [TestMethod]
    public async Task History_AfterARepairedCall_PairsEveryToolCall()
    {
        // A second turn sends the history back to the provider. Every assistant tool_calls entry must have
        // one tool message per call id; an orphan is what DeepSeek answers with HTTP 400.
        var fake = new HistoryProbeClient();
        var agent = new DsmlToolCallRepairChatClient(fake).AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions
            {
                Tools = [AIFunctionFactory.Create(() => "ok", "ValidateWorkflow")],
            },
        });

        var session = await agent.CreateSessionAsync();
        await DrainAsync(agent, "first", session);
        await DrainAsync(agent, "second", session);

        var messages = fake.SecondTurnMessages!;
        var results = messages
            .SelectMany(m => m.Contents.OfType<FunctionResultContent>())
            .Select(r => r.CallId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var call in messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>())
            Assert.IsTrue(results.Contains(call.CallId!), $"tool call '{call.CallId}' has no result message");
    }

    [TestMethod]
    public async Task History_OrphanToolCall_GetsASyntheticResult()
    {
        var history = new List<ChatMessage>
        {
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant, [new FunctionCallContent("call-1", "ValidateWorkflow")]),
            new(ChatRole.User, "next"),
        };

        var fake = new CapturingClient();
        await new DsmlToolCallRepairChatClient(fake).GetResponseAsync(history);

        var sent = fake.Messages!;
        var assistantIndex = sent.ToList().FindIndex(m => m.Role == ChatRole.Assistant);
        Assert.AreEqual(ChatRole.Tool, sent[assistantIndex + 1].Role, "the result must follow the call");
        Assert.AreEqual("call-1", sent[assistantIndex + 1].Contents.OfType<FunctionResultContent>().Single().CallId);
        Assert.AreEqual("next", sent[^1].Text, "the user turn must stay after the repaired pair");
    }

    [TestMethod]
    public async Task History_PairedToolCall_IsLeftAlone()
    {
        var history = new List<ChatMessage>
        {
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant, [new FunctionCallContent("call-1", "ValidateWorkflow")]),
            new(ChatRole.Tool, [new FunctionResultContent("call-1", "ok")]),
            new(ChatRole.User, "next"),
        };

        var fake = new CapturingClient();
        await new DsmlToolCallRepairChatClient(fake).GetResponseAsync(history);

        Assert.HasCount(history.Count, fake.Messages!);
    }

    [TestMethod]
    public async Task History_MissingOneOfTwoResults_AddsOnlyTheMissingOne()
    {
        var history = new List<ChatMessage>
        {
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant,
            [
                new FunctionCallContent("call-1", "ValidateWorkflow"),
                new FunctionCallContent("call-2", "ListNodes"),
            ]),
            new(ChatRole.Tool, [new FunctionResultContent("call-1", "ok")]),
            new(ChatRole.User, "next"),
        };

        var fake = new CapturingClient();
        await new DsmlToolCallRepairChatClient(fake).GetResponseAsync(history);

        var sent = fake.Messages!;
        var resultIds = sent.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Select(r => r.CallId).ToList();
        CollectionAssert.AreEquivalent(new[] { "call-1", "call-2" }, resultIds);
    }

    private static async Task DrainAsync(AIAgent agent, string message, AgentSession session)
    {
        await foreach (var _ in agent.RunStreamingAsync(message, session)) { }
    }

    private static ChatResponseUpdate Update(params AIContent[] contents)
        => new(ChatRole.Assistant, contents);

    private static Task<List<ChatResponseUpdate>> RunStreamingAsync(params ChatResponseUpdate[] updates)
        => RunStreamingAsync(null, updates);

    private static async Task<List<ChatResponseUpdate>> RunStreamingAsync(
        ChatOptions? options, params ChatResponseUpdate[] updates)
    {
        var client = new DsmlToolCallRepairChatClient(new ScriptedClient(updates));
        var result = new List<ChatResponseUpdate>();

        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "q")], options))
        {
            result.Add(update);
        }

        return result;
    }

    private static string TextOf(IEnumerable<ChatResponseUpdate> updates)
        => string.Concat(updates.SelectMany(u => u.Contents).OfType<TextContent>().Select(t => t.Text));

    private static FunctionCallContent SingleCall(IEnumerable<ChatResponseUpdate> updates)
        => updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().Single();

    private static IEnumerable<string> Chunk(string text, int size)
    {
        for (var i = 0; i < text.Length; i += size)
            yield return text.Substring(i, Math.Min(size, text.Length - i));
    }

    // 第一轮把工具调用写成 DSML 正文；第二轮（带工具结果）才正常回答。
    private sealed class DsmlThenAnswerClient(string toolName = "GetCompiledRunStatus") : IChatClient
    {
        internal int Calls;
        internal int ToolRuns;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Calls++;


            var hasToolResult = messages.Any(m => m.Role == ChatRole.Tool);
            if (!hasToolResult)
            {
                yield return Update(new TextContent(
                    toolName == "GetCompiledRunStatus"
                        ? Envelope
                        : "<｜｜DSML｜｜ invoke name=\"" + toolName + "\"></｜｜DSML｜｜ invoke>"));
                yield break;
            }

            yield return Update(new TextContent("done"));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    // 第一轮发一个 DSML 调用；带工具结果的那次回答 done；第二轮记录发来的完整历史。
    private sealed class HistoryProbeClient : IChatClient
    {
        internal IReadOnlyList<ChatMessage>? SecondTurnMessages;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var list = messages.ToList();

            if (list.LastOrDefault(m => m.Role == ChatRole.User)?.Text == "second")
            {
                SecondTurnMessages = list;
                yield return Update(new TextContent("again"));
                yield break;
            }

            if (!list.Any(m => m.Role == ChatRole.Tool))
            {
                yield return Update(new TextContent(
                    "<｜｜DSML｜｜ invoke name=\"ValidateWorkflow\"></｜｜DSML｜｜ invoke>"));
                yield break;
            }

            yield return Update(new TextContent("done"));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class CapturingClient : IChatClient
    {
        internal IReadOnlyList<ChatMessage>? Messages;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Messages = messages.ToList();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return Update(new TextContent("ok"));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class StopSequenceClient : IChatClient
    {
        internal int Calls;
        internal int ToolRuns;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Calls++;

            if (Calls == 1)
            {
                yield return Update(new TextContent("\n\n"));
                yield return Update(new FunctionCallContent("dsml-test", "ClearFinishedRuns"));
                var stop = new ChatResponseUpdate { Role = ChatRole.Assistant, FinishReason = ChatFinishReason.Stop };
                stop.Contents.Add(new TextContent(string.Empty));
                yield return stop;
                yield break;
            }

            yield return Update(new TextContent("done"));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class ScriptedClient(
        IReadOnlyList<ChatResponseUpdate> updates, ChatResponse? response = null) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Task.FromResult(response ?? new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in updates)
            {
                await Task.Yield();
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
