using VeloxDev.AI.Configuration;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Demo.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Examples;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// A compiled run the Agent starts is a run scope like any other: the capabilities registered in
/// <c>RuntimeServices</c> reach it without the host wiring <c>SetSessionConfiguration</c>.
/// </summary>
[TestClass]
public class AgentRunScopeInjectionTests
{
    [TestMethod]
    public async Task AgentStartedRun_ResolvesRuntimeServicesFromTheRunScope()
    {
        var scratch = Path.Combine(TestPaths.Temp, $"veloxdev-agent-run-{Guid.NewGuid():N}");
        var session = HeadlessDemo.Create(scratch);
        var observer = new ProbeObserver();

        try
        {
            foreach (var node in session.Tree.Nodes.OfType<PythonScriptNodeViewModel>())
                node.SetHelper(new StubPythonHelper());

            var services = new ServiceCollection();
            services.AddVeloxDev(workflow =>
        {
            workflow.GraphServices.AddSingleton<IAgentConfigStore>(new VeloxDev.Extensions.Test.Agent.InMemoryAgentConfigStore());
            workflow.RuntimeServices.AddScoped<IExecutionObserver>(_ => observer);
        });
            using var provider = services.BuildServiceProvider();
            // 演示树默认的 Helper 不承载容器；换成 ContainerTreeHelper 才有 graph scope。
            session.Tree.SetHelper(new ContainerTreeHelper());
            session.Tree.Services(provider);

            await using var scope = session.Tree.AsAgentScope().ConfigureAllowNodeExecution(true);
            var controller = session.Tree.Nodes.ToList().FindIndex(node => node is ControllerViewModel);

            var started = JObject.Parse(WorkflowToolInvoker.Invoke(
                scope, "StartCompiledWorkflow", ("startNodeIndex", controller)));
            Assert.AreEqual("ok", started["status"]?.Value<string>(), started.ToString());

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (observer.Count == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            Assert.IsTrue(observer.Count > 0, "The run never reached the run-scoped observer.");
        }
        finally
        {
            session.Dispose();
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    private sealed class ProbeObserver : IExecutionObserver
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public Task OnObservedAsync(ExecutionObservation observation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _count);
            return Task.CompletedTask;
        }
    }
}
