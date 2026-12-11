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
public class TaskStressTests
{
    [TestMethod]
    public void CreatesListsReadsAndDeletesTwoHundredTasks()
    {
        using var workspace = new WorkspaceFixture();
        var store = workspace.Store;
        for (var i = 0; i < 200; i++)
            store.Create($"task {i}", $"request-{i}", EmptyArchive(), EmptyManifest());

        var scan = store.List();
        Assert.AreEqual(200, scan.Tasks.Count);
        foreach (var task in scan.Tasks.Take(20))
            Assert.AreEqual(task.Id, store.Read(task.Id).Id);

        foreach (var task in scan.Tasks)
            store.Delete(task.Id, permanently: true);
        Assert.AreEqual(0, store.List().Tasks.Count);
    }

    [TestMethod]
    public void ConcurrentCreatesProduceUniqueIds()
    {
        using var workspace = new WorkspaceFixture();
        var store = workspace.Store;
        var ids = new System.Collections.Concurrent.ConcurrentBag<string>();

        Parallel.For(0, 64, i =>
            ids.Add(store.Create($"task {i}", $"request-{i}", EmptyArchive(), EmptyManifest()).Id));

        Assert.AreEqual(64, ids.Count);
        Assert.AreEqual(64, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(64, store.List().Tasks.Count);
    }

    [TestMethod]
    public async Task InvocationBurstOnOneTaskIsSerialized()
    {
        using var workspace = new WorkspaceFixture();
        var task = workspace.CreateTask("burst");
        var settings = Settings();
        var hash = await ReadSurfaceHashAsync(workspace, settings);
        await using var registry = new TaskRegistry(
            workspace.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        var results = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ =>
            registry.InvokeAsync(task.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None)));

        Assert.AreEqual(64, results.Count(result => result == "[]"));
        await registry.CloseAsync(task.Id, save: false, CancellationToken.None);
    }

    [TestMethod]
    public async Task EightWorkersRunConcurrently()
    {
        using var workspace = new WorkspaceFixture();
        var settings = Settings(maxWorkers: 8);
        var hash = await ReadSurfaceHashAsync(workspace, settings);
        var tasks = Enumerable.Range(0, 8).Select(i => workspace.CreateTask($"worker {i}")).ToArray();
        await using var registry = new TaskRegistry(
            workspace.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        var results = await Task.WhenAll(tasks.Select(task =>
            registry.InvokeAsync(task.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None)));

        Assert.AreEqual(8, results.Count(result => result == "[]"));
        foreach (var task in tasks)
            await registry.CloseAsync(task.Id, save: false, CancellationToken.None);
    }

    [TestMethod]
    public void SnapshotChurnLeavesOneRuntime()
    {
        using var workspace = new WorkspaceFixture();
        var store = workspace.Store;
        var source = Path.Combine(store.Workspace, "source");
        Directory.CreateDirectory(source);
        var archive = Path.Combine(source, "graph.json");
        File.WriteAllText(archive, EmptyArchive());
        var task = store.Create("churn", null, EmptyArchive(), EmptyManifest());
        var metadata = TaskImporter.Import(store, task.Id, new TaskImportRequest(
            archive, [], [], null, false, [], [store.Workspace]));
        var directory = TaskDirectory.Open(store.DirectoryFor(task.Id));

        for (var i = 0; i < 20; i++)
            TaskImporter.CreateSnapshot(directory, metadata, $"open-{i}");

        TaskImporter.CleanupRuntime(directory, "open-19");
        var runtime = store.RuntimeDirectory(task.Id);
        Assert.AreEqual(1, Directory.EnumerateDirectories(runtime).Count());
        Assert.IsTrue(Directory.Exists(Path.Combine(runtime, "open-19")));
    }

    private static async Task<string> ReadSurfaceHashAsync(WorkspaceFixture workspace, TaskWorkerSettings settings)
    {
        var probe = workspace.CreateTask("probe");
        await using var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(workspace.Store.DirectoryFor(probe.Id)), settings, CancellationToken.None);
        return client.SurfaceHash;
    }

    private static TaskWorkerSettings Settings(int maxWorkers = 4)
        => new(
            SandboxKind.Auto,
            null,
            new ResourceLimits(MemoryMb: 512, CpuPercent: 100, MaxProcesses: 64),
            maxWorkers,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(60),
            2,
            []);

    private static string EmptyArchive() => new TreeDefaultViewModel().Serialize();

    private static string EmptyManifest()
        => JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() });

    private sealed class WorkspaceFixture : IDisposable
    {
        public WorkspaceFixture()
        {
            var path = Path.Combine(TestPaths.Temp, "veloxdev-stress-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Store = new TaskStore(path);
        }

        public TaskStore Store { get; }

        public TaskMetadata CreateTask(string description)
            => Store.Create(description, null, EmptyArchive(), EmptyManifest());

        public void Dispose()
        {
            try { Directory.Delete(Store.Workspace, recursive: true); } catch { }
        }
    }
}
