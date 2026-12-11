using System.Text.Json;
using Microsoft.Extensions.AI;
using VeloxDev.Cli;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskFaultIsolationTests
{
    [TestMethod]
    public async Task CrashingNodeKillsOnlyItsWorker()
    {
        using var fixture = new PluginWorkspace();
        var crashing = fixture.CreateTask("crash", new VeloxDev.Cli.Test.Plugin.CrashingNodeViewModel());
        var healthy = fixture.CreateTask("healthy", new NodeDefaultViewModel());
        var settings = fixture.Settings(TimeSpan.FromSeconds(10));
        var hash = await fixture.ReadSurfaceHashAsync(settings);
        await using var registry = new TaskRegistry(
            fixture.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        Assert.ThrowsExactly<TaskStoreException>(() =>
            registry.InvokeAsync(crashing.Id, "ExecuteNode",
                new AIFunctionArguments { ["nodeIndex"] = 0 }, CancellationToken.None)
                .GetAwaiter().GetResult());

        var healthyText = await registry.InvokeAsync(
            healthy.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None);
        StringAssert.Contains(healthyText, "\"i\":0");
        var state = JsonSerializer.Serialize(registry.DescribeState(crashing.Id));
        StringAssert.Contains(state, "faulted");

        Assert.ThrowsExactly<TaskStoreException>(() =>
            registry.InvokeAsync(crashing.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None)
                .GetAwaiter().GetResult());
        await registry.ResetAsync(crashing.Id);
        var recovered = await registry.InvokeAsync(
            crashing.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None);
        StringAssert.Contains(recovered, "\"i\":0");
    }

    [TestMethod]
    public async Task HangingNodeIsKilledByTheCallTimeout()
    {
        using var fixture = new PluginWorkspace();
        var hanging = fixture.CreateTask("hang", new VeloxDev.Cli.Test.Plugin.HangingNodeViewModel());
        var healthy = fixture.CreateTask("healthy", new NodeDefaultViewModel());
        var settings = fixture.Settings(TimeSpan.FromSeconds(2));
        var hash = await fixture.ReadSurfaceHashAsync(settings);
        await using var registry = new TaskRegistry(
            fixture.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        Assert.ThrowsExactly<TaskStoreException>(() =>
            registry.InvokeAsync(hanging.Id, "ExecuteNode",
                new AIFunctionArguments { ["nodeIndex"] = 0 }, CancellationToken.None)
                .GetAwaiter().GetResult());

        var healthyText = await registry.InvokeAsync(
            healthy.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None);
        StringAssert.Contains(healthyText, "\"i\":0");
    }

    private sealed class PluginWorkspace : IDisposable
    {
        public PluginWorkspace()
        {
            var path = Path.Combine(TestPaths.Temp, "veloxdev-fault-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Store = new TaskStore(path);
            PluginDirectory = Path.GetDirectoryName(
                typeof(VeloxDev.Cli.Test.Plugin.CrashingNodeViewModel).Assembly.Location)!;
        }

        public TaskStore Store { get; }

        public string PluginDirectory { get; }

        public TaskWorkerSettings Settings(TimeSpan callTimeout)
            => new(
                SandboxKind.Auto,
                null,
                new ResourceLimits(MemoryMb: 512, MaxProcesses: 64),
                2,
                TimeSpan.FromMinutes(1),
                TimeSpan.FromSeconds(60),
                callTimeout,
                1,
                ["--allow-execution"]);

        public TaskMetadata CreateTask(string description, INodeComponent node)
        {
            var tree = new TreeDefaultViewModel();
            tree.GetHelper().CreateNode(node);
            var archive = Path.Combine(Store.Workspace, description + ".json");
            File.WriteAllText(archive, tree.Serialize());

            var metadata = Store.Create(
                description, null, tree.Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));
            return TaskImporter.Import(Store, metadata.Id, new TaskImportRequest(
                archive,
                [Path.Combine(PluginDirectory, "VeloxDev.Cli.Test.Plugin.dll")],
                [],
                RootType: null,
                AllowExecution: true,
                AllowedCommands: [],
                SourceRoots: [Store.Workspace, PluginDirectory]));
        }

        public async Task<string> ReadSurfaceHashAsync(TaskWorkerSettings settings)
        {
            var probe = CreateTask("probe", new NodeDefaultViewModel());
            await using var client = await TaskWorkerClient.StartAsync(
                TaskDirectory.Open(Store.DirectoryFor(probe.Id)), settings, CancellationToken.None);
            return client.SurfaceHash;
        }

        public void Dispose()
        {
            try { Directory.Delete(Store.Workspace, recursive: true); } catch { }
        }
    }
}
