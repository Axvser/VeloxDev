using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using VeloxDev.AI;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent;

[TestClass]
public class AgentSessionInjectionTests
{
    private static ServiceProvider Build(Action<WorkflowServiceConfiguration>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(configure);
        return services.BuildServiceProvider();
    }

    private static TreeDefaultViewModel Bind(IServiceProvider provider)
    {
        var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        return tree;
    }

    [TestMethod]
    public async Task Observer_ReceivesPipelineEvents()
    {
        var observer = new ProbeObserver();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentSessionObserver>(observer));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        await scope.Pipeline.PublishAsync(new AgentTextDelta("hello"));

        var message = observer.Messages.Single();
        Assert.AreEqual(AgentMessageKind.AssistantText, message.Kind);
        Assert.AreEqual("hello", ((AgentTextDelta)message.Content!).Text);
    }

    [TestMethod]
    public async Task Interceptor_RewritesInboundMessages()
    {
        var observer = new ProbeObserver();
        var interceptor = new RewriteInterceptor();
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentSessionInterceptor>(interceptor);
            workflow.GraphServices.AddSingleton<IAgentSessionObserver>(observer);
        });
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        using var lease = scope.SessionRouter.Push(
            await scope.SessionRouter.CreateContextAsync(null, CancellationToken.None));
        var result = await scope.SessionRouter.ProcessInboundAsync(
            [new ChatMessage(ChatRole.User, "before")], CancellationToken.None);

        Assert.AreEqual("after", result.Single().Text);
        Assert.AreEqual("after", ((ChatMessage)observer.Messages.Single().Content!).Text);
    }

    [TestMethod]
    public async Task Accessor_AddsMetadataAndStableSessionId()
    {
        var accessor = new ProbeAccessor();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentSessionAccessor>(accessor));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();
        var native = new object();

        using var first = scope.SessionRouter.Push(
            await scope.SessionRouter.CreateContextAsync(native, CancellationToken.None));
        var firstId = scope.SessionRouter.Current!.SessionId;
        Assert.AreEqual("user-1", scope.SessionRouter.Current!.Metadata!["user"]);

        using var second = scope.SessionRouter.Push(
            await scope.SessionRouter.CreateContextAsync(native, CancellationToken.None));
        Assert.AreEqual(firstId, scope.SessionRouter.Current!.SessionId);
        Assert.IsNotNull(firstId);
    }

    [TestMethod]
    public async Task Store_SavesAndLoadsHistory()
    {
        var store = new MemoryStore();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentMessageStore>(store));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();
        var native = new object();

        using (scope.SessionRouter.Push(await scope.SessionRouter.CreateContextAsync(native, CancellationToken.None)))
            await scope.SessionRouter.PublishEventAsync(new AgentTextDelta("remembered"), CancellationToken.None);

        using (scope.SessionRouter.Push(await scope.SessionRouter.CreateContextAsync(native, CancellationToken.None)))
            Assert.AreEqual("remembered", ((AgentTextDelta)scope.SessionRouter.Current!.History!.Single().Content!).Text);
    }

    [TestMethod]
    public async Task ToolInterceptor_TransformsArgumentsAndResult()
    {
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IAgentToolInterceptor>(new EchoToolInterceptor()));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope().WithTools(
            null, AIFunctionFactory.Create((string text) => $"echo:{text}", "EchoTool"));

        var tool = scope.ProvideTools().OfType<AIFunction>().Single(candidate => candidate.Name == "EchoTool");
        var result = await tool.InvokeAsync(new AIFunctionArguments { ["text"] = "original" });

        Assert.AreEqual("echo:changed!", result?.ToString());
    }

    [TestMethod]
    public void PromptInterceptor_RewritesRenderedPrompt()
    {
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IAgentPromptInterceptor>(new SuffixPromptInterceptor("[[intercepted]]")));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        StringAssert.EndsWith(scope.ProvideProgressiveContextPrompt(), "[[intercepted]]");
    }

    [TestMethod]
    public void PermissionProviders_ApplyWhenTheHostSetNone()
    {
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentPermissionModeProvider>(new ModeProvider(AgentPermissionMode.Manual));
            workflow.GraphServices.AddSingleton<IAgentPermissionRuleProvider>(new RuleProvider());
        });
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var invocation = new ToolInvocation(
            "dangerous", AgentActionCategory.Edit, null, new Dictionary<string, object?>());

        Assert.AreEqual(AgentPermissionMode.Manual, scope.PermissionPolicy.Mode);
        Assert.AreEqual(PermissionDecision.Deny, scope.PermissionPolicy.Evaluate(invocation));
    }

    [TestMethod]
    public void SynchronizationContextProvider_IsUsedWhenTheHostSetNone()
    {
        var context = new SynchronizationContext();
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IAgentSynchronizationContextProvider>(new ContextProvider(context)));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        Assert.AreSame(context, scope.UIContext);
    }

    [TestMethod]
    public void CompactionPolicy_AddsAProvider()
    {
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IAgentContextCompactionPolicy>(new CompactionPolicy()));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        Assert.IsTrue(scope.CreateContextProviders().Any(candidate =>
            candidate.GetType().Name.Contains("CompactionProvider", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void UserContextProvider_AddsAContextProvider()
    {
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IAgentUserContextProvider>(new UserContext()));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        Assert.IsTrue(scope.CreateContextProviders().Any(candidate =>
            candidate.GetType().Name == "UserContextAgentProvider"));
    }

    [TestMethod]
    public void McpServerProvider_ContributesServers()
    {
        var server = new McpServerConfiguration { Name = "probe", Package = "probe" };
        using var provider = Build(workflow =>
            workflow.GraphServices.AddSingleton<IMcpServerProvider>(new ServerProvider(server)));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope().WithMcps(new McpScope());

        Assert.IsTrue(scope.Mcp!.RegisteredServers.Any(candidate => candidate.Name == "probe"));
    }

    [TestMethod]
    public async Task ChatInterceptor_AndModelSelector_Run()
    {
        var client = new ProbeChatClient();
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentModelSelector>(new ModelSelector("model-2"));
            workflow.GraphServices.AddSingleton<IAgentChatInterceptor>(new ChatInterceptor());
        });
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var response = await client.WithAgentSession(scope).GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hi")]);

        Assert.AreEqual("model-2", client.LastOptions?.ModelId);
        Assert.AreEqual("intercepted", response.Text);
    }

    [TestMethod]
    public async Task ChatOptionsInstructions_AreForwardedAsSystemContext()
    {
        var observer = new ProbeObserver();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentSessionObserver>(observer));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        await new ProbeChatClient().WithAgentSession(scope).GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hi")],
            new ChatOptions { Instructions = "system context" });

        Assert.IsTrue(observer.Messages.Any(message =>
            message.Kind == AgentMessageKind.SystemContext && (string?)message.Content == "system context"));
    }

    [TestMethod]
    public async Task ForkSession_ProducesAnIndependentSession()
    {
        var agent = new ProbeChatClient().AsAIAgent(new ChatClientAgentOptions());
        var session = await agent.CreateSessionAsync();

        var fork = await agent.ForkSessionAsync(session);

        Assert.AreNotSame(session, fork);
    }

    [TestMethod]
    public async Task MessageQueue_SerializesAndDrainsInOrder()
    {
        var queue = new AgentMessageQueue();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        var active = 0;
        var maxActive = 0;

        var first = queue.EnqueueAsync("one", async (message, ct) =>
        {
            var running = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, running);
            order.Add(message);
            firstStarted.SetResult();
            await releaseFirst.Task.ConfigureAwait(false);
            Interlocked.Decrement(ref active);
        });

        await firstStarted.Task;

        var second = queue.EnqueueAsync("two", (message, ct) =>
        {
            var running = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, running);
            order.Add(message);
            Interlocked.Decrement(ref active);
            return Task.CompletedTask;
        });
        var third = queue.EnqueueAsync("three", (message, ct) =>
        {
            var running = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, running);
            order.Add(message);
            Interlocked.Decrement(ref active);
            return Task.CompletedTask;
        });

        Assert.AreEqual(2, queue.PendingCount);
        releaseFirst.SetResult();
        await Task.WhenAll(first, second, third);

        CollectionAssert.AreEqual(new[] { "one", "two", "three" }, order);
        Assert.AreEqual(1, maxActive);
        Assert.AreEqual(0, queue.PendingCount);
    }

    [TestMethod]
    public void MaxToolIterations_DefaultsTo128AndCanBeRaised()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());

        Assert.AreEqual(128, scope.MaxToolIterationsPerRequest);
        Assert.AreSame(scope, scope.WithMaxToolIterationsPerRequest(200));
        Assert.AreEqual(200, scope.MaxToolIterationsPerRequest);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => scope.WithMaxToolIterationsPerRequest(0));
    }

    [TestMethod]
    public void AgentFactory_IsUsedByCreateAgent()
    {
        var client = new ProbeChatClient();
        var factory = new ChatAgentFactory();
        using var provider = Build(workflow => workflow.GraphServices.AddSingleton<IAgentFactory>(factory));
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var agent = scope.CreateAgent(client);

        Assert.AreEqual(1, factory.Calls);
        Assert.IsNotNull(agent);
    }

    [TestMethod]
    public void AuditSinkAndSubAgentObserver_ResolveFromTheGraphScope()
    {
        var audit = new ProbeAuditSink();
        var observer = new ProbeSubAgentObserver();
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentAuditSink>(audit);
            workflow.GraphServices.AddSingleton<ISubAgentObserver>(observer);
        });
        using var tree = Bind(provider);

        CollectionAssert.AreEqual(
            new[] { audit }, AgentServiceLookup.All<IAgentAuditSink>(tree).ToArray());
        CollectionAssert.AreEqual(
            new[] { observer }, AgentServiceLookup.All<ISubAgentObserver>(tree).ToArray());
        CollectionAssert.AreEqual(
            Array.Empty<IAgentAuditSink>(),
            AgentServiceLookup.All<IAgentAuditSink>(new TreeDefaultViewModel()).ToArray());
    }

    private sealed class ProbeAuditSink : IAgentAuditSink
    {
        public ValueTask WriteAsync(
            AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    private sealed class ProbeSubAgentObserver : ISubAgentObserver
    {
        public ValueTask OnEventAsync(SubAgentObservation observation, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    private sealed class ProbeObserver : IAgentSessionObserver
    {
        public List<AgentSessionMessage> Messages { get; } = [];

        public ValueTask OnMessageAsync(
            AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return default;
        }
    }

    private sealed class RewriteInterceptor : IAgentSessionInterceptor
    {
        public ValueTask<AgentSessionMessage?> InterceptAsync(
            AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
            => new(message with { Content = new ChatMessage(ChatRole.User, "after") });
    }

    private sealed class ProbeAccessor : IAgentSessionAccessor
    {
        public ValueTask<IReadOnlyDictionary<string, object?>?> GetMetadataAsync(
            object? nativeSession, ITreeComponent tree, CancellationToken cancellationToken)
            => new(new Dictionary<string, object?> { ["user"] = "user-1" });
    }

    private sealed class MemoryStore : IAgentMessageStore
    {
        private readonly List<AgentSessionMessage> _messages = [];

        public ValueTask SaveAsync(
            AgentSessionContext session, AgentSessionMessage message, CancellationToken cancellationToken)
        {
            _messages.Add(message);
            return default;
        }

        public ValueTask<IReadOnlyList<AgentSessionMessage>> LoadAsync(
            AgentSessionContext session, CancellationToken cancellationToken)
            => new(_messages.ToArray());
    }

    private sealed class EchoToolInterceptor : IAgentToolInterceptor
    {
        public ValueTask<ToolInvocation> BeforeAsync(
            AgentSessionContext session, ToolInvocation invocation, CancellationToken cancellationToken)
            => new(invocation with
            {
                Arguments = new Dictionary<string, object?> { ["text"] = "changed" },
            });

        public ValueTask<object?> AfterAsync(
            AgentSessionContext session, ToolInvocation invocation, AgentToolResult result, CancellationToken cancellationToken)
            => new(result.Result + "!");
    }

    private sealed class SuffixPromptInterceptor(string suffix) : IAgentPromptInterceptor
    {
        public string Transform(AgentSessionContext? session, string prompt) => prompt + suffix;
    }

    private sealed class ModeProvider(AgentPermissionMode mode) : IAgentPermissionModeProvider
    {
        public AgentPermissionMode? GetMode() => mode;
    }

    private sealed class RuleProvider : IAgentPermissionRuleProvider
    {
        public IReadOnlyList<AgentPermissionRule> GetRules() => [new(PermissionDecision.Deny, "dangerous*")];
    }

    private sealed class ContextProvider(SynchronizationContext context) : IAgentSynchronizationContextProvider
    {
        public SynchronizationContext? GetContext() => context;
    }

    private sealed class CompactionPolicy : IAgentContextCompactionPolicy
    {
        public bool TryGetLimits(out int maxContextWindowTokens, out int maxOutputTokens)
        {
            maxContextWindowTokens = 4_096;
            maxOutputTokens = 512;
            return true;
        }
    }

    private sealed class UserContext : IAgentUserContextProvider
    {
        public ValueTask<string?> GetContextAsync(
            AgentSessionContext? session, CancellationToken cancellationToken)
            => new("user: probe");
    }

    private sealed class ServerProvider(McpServerConfiguration server) : IMcpServerProvider
    {
        public IReadOnlyList<McpServerConfiguration> GetServers() => [server];
    }

    private sealed class ModelSelector(string model) : IAgentModelSelector
    {
        public string? SelectModel(AgentChatRequest request, AgentSessionContext? session) => model;
    }

    private sealed class ChatInterceptor : IAgentChatInterceptor
    {
        public ValueTask<AgentChatRequest> BeforeAsync(
            AgentChatRequest request, AgentSessionContext? session, CancellationToken cancellationToken)
            => new(request);

        public ValueTask<ChatResponse> AfterAsync(
            AgentChatRequest request, ChatResponse response, AgentSessionContext? session, CancellationToken cancellationToken)
            => new(new ChatResponse([new ChatMessage(ChatRole.Assistant, "intercepted")]));

        public ValueTask OnStreamingAsync(
            AgentChatRequest request, ChatResponseUpdate update, AgentSessionContext? session,
            CancellationToken cancellationToken)
            => default;
    }

    private sealed class ProbeChatClient : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse([new ChatMessage(ChatRole.Assistant, "base")]));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            await Task.CompletedTask;
            yield break;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class ChatAgentFactory : IAgentFactory
    {
        public int Calls { get; private set; }

        public AIAgent Create(WorkflowAgentScope scope, IChatClient chatClient, ChatClientAgentOptions? options)
        {
            Calls++;
            return chatClient.AsAIAgent(options ?? new ChatClientAgentOptions());
        }
    }
}
