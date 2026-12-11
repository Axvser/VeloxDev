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
public class TaskWorkerTests
{
    [TestMethod]
    public async Task ClientStartsInvokesAndShutsDown()
    {
        using var workspace = new WorkspaceFixture();
        var task = workspace.CreateTask();
        var settings = Settings();

        await using var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(workspace.Store.DirectoryFor(task.Id)), settings, CancellationToken.None);

        Assert.IsTrue(client.IsAlive);
        Assert.AreEqual(task.Id, client.TaskId);
        Assert.AreEqual(64, client.SurfaceHash.Length);
        Assert.AreEqual("[]", await client.InvokeAsync("ListNodes", new AIFunctionArguments(), CancellationToken.None));

        var status = await client.StatusAsync(CancellationToken.None);
        Assert.AreEqual(0, status.Revision);
        await client.ShutdownAsync(save: false, CancellationToken.None);
    }

    [TestMethod]
    public async Task SecondWriterIsRefusedByTheTaskLock()
    {
        using var workspace = new WorkspaceFixture();
        var task = workspace.CreateTask();
        var settings = Settings();
        var directory = TaskDirectory.Open(workspace.Store.DirectoryFor(task.Id));

        await using var first = await TaskWorkerClient.StartAsync(directory, settings, CancellationToken.None);
        await Assert.ThrowsExactlyAsync<TaskStoreException>(
            () => TaskWorkerClient.StartAsync(directory, settings, CancellationToken.None));
    }

    [TestMethod]
    public async Task RegistryRoutesByTaskIdAndRejectsSurfaceDrift()
    {
        using var workspace = new WorkspaceFixture();
        var task = workspace.CreateTask();
        var settings = Settings();
        var hash = await ReadSurfaceHashAsync(workspace, settings);

        await using var registry = new TaskRegistry(
            workspace.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        var result = await registry.InvokeAsync(
            task.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None);
        Assert.AreEqual("[]", result);
        await registry.CloseAsync(task.Id, save: false, CancellationToken.None);

        await using var drifted = new TaskRegistry(
            workspace.Store, new TaskToolSurface([], "wrong"), new TaskRuntimeSettings(settings, [], 10));
        Assert.ThrowsExactly<TaskStoreException>(() =>
            drifted.InvokeAsync(task.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None)
                .GetAwaiter().GetResult());
    }

    [TestMethod]
    public async Task MaxWorkersEvictsAnIdleTask()
    {
        using var workspace = new WorkspaceFixture();
        var settings = Settings(maxWorkers: 1);
        var hash = await ReadSurfaceHashAsync(workspace, settings);
        await using var registry = new TaskRegistry(
            workspace.Store, new TaskToolSurface([], hash), new TaskRuntimeSettings(settings, [], 10));

        for (var i = 0; i < 3; i++)
        {
            var task = workspace.CreateTask($"task {i}");
            Assert.AreEqual("[]", await registry.InvokeAsync(
                task.Id, "ListNodes", new AIFunctionArguments(), CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task SaveWritesSourceAndClearsDirty()
    {
        using var workspace = new WorkspaceFixture();
        var task = workspace.CreateTask();
        var settings = Settings();
        await using var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(workspace.Store.DirectoryFor(task.Id)), settings, CancellationToken.None);

        var typesText = await client.InvokeAsync("ListCreatableTypes", new AIFunctionArguments(), CancellationToken.None);
        using var types = JsonDocument.Parse(typesText);
        var fullName = types.RootElement.GetProperty("nodeTypes")[0].GetProperty("fullName").GetString()!;
        await client.InvokeAsync("CreateNode", new AIFunctionArguments
        {
            ["fullTypeName"] = fullName,
            ["x"] = 0,
            ["y"] = 0,
        }, CancellationToken.None);
        Assert.IsTrue((await client.StatusAsync(CancellationToken.None)).Dirty);

        await client.InvokeAsync("SaveArchive", new AIFunctionArguments(), CancellationToken.None);
        var metadata = workspace.Store.Read(task.Id);
        Assert.IsTrue(metadata.Revision >= 1);
        Assert.IsFalse((await client.StatusAsync(CancellationToken.None)).Dirty);
        await client.ShutdownAsync(save: false, CancellationToken.None);
    }

    private static async Task<string> ReadSurfaceHashAsync(WorkspaceFixture workspace, TaskWorkerSettings settings)
    {
        var task = workspace.CreateTask("probe");
        await using var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(workspace.Store.DirectoryFor(task.Id)), settings, CancellationToken.None);
        return client.SurfaceHash;
    }

    private static TaskWorkerSettings Settings(int maxWorkers = 2)
        => new(
            SandboxKind.Auto,
            null,
            new ResourceLimits(MemoryMb: 512, MaxProcesses: 64),
            maxWorkers,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(30),
            2,
            []);

    private sealed class WorkspaceFixture : IDisposable
    {
        public WorkspaceFixture()
        {
            var path = Path.Combine(TestPaths.Temp, "veloxdev-worker-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Store = new TaskStore(path);
        }

        public TaskStore Store { get; }

        public TaskMetadata CreateTask(string description = "task")
            => Store.Create(
                description,
                null,
                new TreeDefaultViewModel().Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));

        public void Dispose()
        {
            try { Directory.Delete(Store.Workspace, recursive: true); } catch { }
        }
    }
}
