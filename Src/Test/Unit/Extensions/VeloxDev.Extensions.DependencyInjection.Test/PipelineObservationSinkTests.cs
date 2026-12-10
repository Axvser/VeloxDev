using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.DependencyInjection.Test;

[TestClass]
[DoNotParallelize]
public sealed class PipelineObservationSinkTests
{
    private sealed class RecordingSink : IPipelineObservationSink
    {
        public List<PipelineObservationKind> Kinds { get; } = [];

        public Task OnObservedAsync(PipelineObservation observation, CancellationToken cancellationToken)
        {
            lock (Kinds) Kinds.Add(observation.Kind);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task CompileAndRun_ReachTheRegisteredDiSink()
    {
        var sink = new RecordingSink();
        var services = new ServiceCollection();
        services.AddVeloxDev(configuration =>
            configuration.GraphServices.AddSingleton<IPipelineObservationSink>(sink));
        using var provider = services.BuildServiceProvider();

        using var tree = new TreeDefaultViewModel();
        tree.Services(provider);
        var node = new EntryTestNode();
        tree.GetHelper().CreateNode(node);

        var graphs = await WorkflowEngine.CompileAsync(tree);
        Assert.IsTrue(graphs.Count > 0);

        using var run = WorkflowRunContext.Create(tree);
        await new RuntimeEngine().RunAsync(graphs[0], run.Context, CancellationToken.None);

        lock (sink.Kinds)
        {
            var seen = string.Join(", ", sink.Kinds);
            Assert.IsTrue(sink.Kinds.Contains(PipelineObservationKind.NodeCompiled), seen);
            Assert.IsTrue(sink.Kinds.Contains(PipelineObservationKind.NodeStarted), seen);
            Assert.IsTrue(sink.Kinds.Contains(PipelineObservationKind.NodeSucceeded), seen);
        }
    }
}
