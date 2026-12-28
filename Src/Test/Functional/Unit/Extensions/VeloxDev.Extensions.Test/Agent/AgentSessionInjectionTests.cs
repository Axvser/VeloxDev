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
using VeloxDev.AI.Configuration;
using VeloxDev.AI.MCP;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Tools;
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
        services.AddVeloxDev(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(new InMemoryAgentConfigStore());
            configure?.Invoke(workflow);
        });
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
        var scope = tree.AsAgentScope().SetTools(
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
    public void AgentConfiguration_IsResolvedFromDiAndApplied()
    {
        var config = new AgentConfigViewModel { Permissions = AgentPermissions.Modify };
        config.PermissionRules.Add(new AgentPermissionRule(PermissionDecision.Deny, "dangerous*"));
        var store = new InMemoryAgentConfigStore();
        using var provider = Build(workflow =>
        {
            workflow.GraphServices.AddSingleton(config);
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(store);
        });
        using var tree = Bind(provider);
        var scope = tree.AsAgentScope();

        var invocation = new ToolInvocation(
            new AgentToolDescriptor
            {
                Name = "dangerous",
                Source = new AgentToolSource(AgentToolSourceKind.Custom),
                RequiredPermissions = AgentPermissions.Modify,
                BudgetBucket = AgentToolBudgetBucket.Write,
            },
            new Dictionary<string, object?>());

        Assert.AreSame(config, scope.Config);
        Assert.AreEqual(AgentPermissions.Modify, scope.Permissions);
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
        var scope = tree.AsAgentScope().SetMcps(new McpScope());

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

        var response = await client.SetAgentSession(scope).GetResponseAsync(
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

        await new ProbeChatClient().SetAgentSession(scope).GetResponseAsync(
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
        Assert.AreSame(scope, scope.ConfigureMaxToolIterationsPerRequest(200));
        Assert.AreEqual(200, scope.MaxToolIterationsPerRequest);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => scope.ConfigureMaxToolIterationsPerRequest(0));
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

}
