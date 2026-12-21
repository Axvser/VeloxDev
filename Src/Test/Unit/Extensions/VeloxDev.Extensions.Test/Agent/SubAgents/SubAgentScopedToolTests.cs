using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.MCP;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.SubAgents;

[TestClass]
public class SubAgentScopedToolTests
{
    [TestMethod]
    public async Task AChildOfAScopeWithAGraphToolProvider_GetsEachProviderToolOnce()
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(new VeloxDev.Extensions.Test.Agent.InMemoryAgentConfigStore());
            workflow.GraphServices.AddSingleton<IAgentToolProvider>(
            new DelegateAgentToolProvider(
                () => [AIFunctionFactory.Create((Func<string>)(() => "scene"), "GetDemoScene")],
                "Inspect the scene.",
                queryOnly: true));
        });
        using var provider = services.BuildServiceProvider();
        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        var mcp = new McpScope();
        mcp.SeedLoadedTools("filesystem", [AIFunctionFactory.Create((Func<string>)(() => "ok"), "read_file")]);
        await using var parent = new WorkflowAgentScope(tree);
        parent.SetSynchronizationContext(new SerializingContext());
        parent.SetMcps(mcp);
        var subAgents = SubAgentScope.ForClient(new InstantChatClient());
        parent.SetSubAgents(subAgents);

        var reply = JObject.Parse(SubAgentFixture.InvokeTool(
            SubAgentFixture.SubAgentToolOf(parent, "SpawnSubAgent"), ("task", "inspect")));
        Assert.AreEqual("ok", reply["status"]?.Value<string>(), reply.ToString());
        var id = reply["id"]!.Value<string>()!;
        SubAgentFixture.WaitFor(() => subAgents.Snapshot.Any(row =>
            row.Id == id && row.State is SubAgentState.Completed or SubAgentState.Failed));

        var row = subAgents.Snapshot.Single(r => r.Id == id);
        Assert.AreEqual(SubAgentState.Completed, row.State, row.ToString());

        var child = subAgents.SubAgentsOf(id)!.Parent!;
        Assert.AreEqual(1, child.ProvideTools().Count(t => t.Name == "GetDemoScene"));
        Assert.AreEqual(1, child.CreateContextProviders().OfType<WorkflowAgentContextProvider>()
            .Single().BuildContext().Tools!.Count(t => t.Name == "GetDemoScene"));
    }

    private sealed class SerializingContext : SynchronizationContext
    {
        private readonly object _gate = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try { d(state); }
                finally { SetSynchronizationContext(previous); }
            }
        }
    }
}
