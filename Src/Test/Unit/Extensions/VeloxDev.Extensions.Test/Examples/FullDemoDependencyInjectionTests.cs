using System.Linq;
using System.Threading.Tasks;
using Demo.DependencyInjection;
using Demo.ViewModels;
using VeloxDev.AI;
using VeloxDev.AI.Configuration;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Examples;

/// <summary>
/// The full demo's own wiring: the tree hosts its graph scope and the Agent seams registered by
/// <c>DemoWorkflowServices</c> resolve without going through the helper locator.
/// </summary>
[TestClass]
[DoNotParallelize]
public class FullDemoDependencyInjectionTests
{
    [TestCleanup]
    public void Cleanup() => WorkflowScopeDiagnostics.Reset();

    [TestMethod]
    public void FullDemoTree_CreatesATrackedGraphScope()
    {
        WorkflowScopeDiagnostics.Reset();
        var before = WorkflowScopeDiagnostics.Snapshot;

        using var tree = new TreeViewModel();

        var during = WorkflowScopeDiagnostics.Snapshot;
        Assert.AreEqual(before.GraphCreated + 1, during.GraphCreated);
        Assert.AreEqual(before.Live + 1, during.Live);

        tree.Dispose();
        Assert.AreEqual(before.Live, WorkflowScopeDiagnostics.Snapshot.Live);
    }

    [TestMethod]
    public async Task FullDemoTree_HostsTheGraphScopeAndResolvesTheAgentSeams()
    {
        using var tree = new TreeViewModel();

        Assert.IsInstanceOfType<IGraphServiceHost>(tree);
        var services = ((IGraphServiceHost)tree).Services;
        Assert.IsNotNull(services);

        Assert.IsTrue(services.TryGet<IWorkflowTreeValidator>(out var validator));
        Assert.IsInstanceOfType<DemoTreeValidator>(validator);
        Assert.IsTrue(services.TryGet<ISkillSource>(out var skills));
        Assert.IsInstanceOfType<DemoSkillSource>(skills);
        Assert.IsTrue(services.TryGet<IAgentToolProvider>(out var tools));
        Assert.IsInstanceOfType<DemoToolProvider>(tools);
        Assert.IsTrue(services.TryGet<IWorkflowLoader>(out var loader));
        Assert.IsInstanceOfType<DemoWorkflowLoader>(loader);
        Assert.IsTrue(services.TryGet<ISubAgentAgentFactory>(out var subAgents));
        Assert.IsInstanceOfType<DemoSubAgentAgentFactory>(subAgents);
        Assert.IsTrue(services.TryGet<AgentConfigViewModel>(out var agentConfig));
        Assert.IsNotNull(agentConfig);
        Assert.IsTrue(services.TryGet<IAgentConfigStore>(out var configStore));
        Assert.IsInstanceOfType<FileAgentConfigStore>(configStore);
        Assert.IsTrue(services.TryGet<IAgentMediaTranscoder>(out var transcoder));
        Assert.IsInstanceOfType<DemoMediaTranscoder>(transcoder);

        using var run = WorkflowRunContext.Create(tree);
        Assert.IsInstanceOfType<DemoExecutionObserver>(run.Context.Observer);

        await using var scope = tree.AsAgentScope();
        Assert.IsTrue(scope.ProvideTools().Any(tool => tool.Name == "GetDemoScene"));
        Assert.IsInstanceOfType<DemoMediaTranscoder>(scope.CreateMediaOptions().Transcoder);
    }
}
