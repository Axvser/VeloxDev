using System.Diagnostics;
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
public class DockerSandboxTests
{
    private const string Image = "veloxdev-taskworker:local";

    [TestMethod]
    public async Task WorkerRunsInsideAContainer()
    {
        if (!DockerAvailable()) Assert.Inconclusive("Docker engine is unavailable: " + LastError);
        if (!ImageExists()) Assert.Inconclusive($"Docker image '{Image}' is not built.");

        using var fixture = new WorkspaceFixture();
        var task = fixture.CreateTask();
        var settings = Settings();
        await using var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(fixture.Store.DirectoryFor(task.Id)), settings, CancellationToken.None);

        StringAssert.Contains(client.Description, "docker");
        Assert.AreEqual("[]", await client.InvokeAsync(
            "ListNodes", new AIFunctionArguments(), CancellationToken.None));

        var typesText = await client.InvokeAsync(
            "ListCreatableTypes", new AIFunctionArguments(), CancellationToken.None);
        using var types = JsonDocument.Parse(typesText);
        var fullName = types.RootElement.GetProperty("nodeTypes")[0].GetProperty("fullName").GetString()!;
        await client.InvokeAsync("CreateNode", new AIFunctionArguments
        {
            ["fullTypeName"] = fullName,
            ["x"] = 0,
            ["y"] = 0,
        }, CancellationToken.None);
        await client.InvokeAsync("SaveArchive", new AIFunctionArguments(), CancellationToken.None);

        var metadata = fixture.Store.Read(task.Id);
        Assert.IsTrue(metadata.Revision >= 1, "the container must write through the task bind mount");
        await client.ShutdownAsync(save: false, CancellationToken.None);
    }

    [TestMethod]
    public async Task DisposingTheWorkerRemovesTheContainer()
    {
        if (!DockerAvailable()) Assert.Inconclusive("Docker engine is unavailable: " + LastError);
        if (!ImageExists()) Assert.Inconclusive($"Docker image '{Image}' is not built.");

        using var fixture = new WorkspaceFixture();
        var task = fixture.CreateTask();
        var client = await TaskWorkerClient.StartAsync(
            TaskDirectory.Open(fixture.Store.DirectoryFor(task.Id)), Settings(), CancellationToken.None);
        await client.DisposeAsync();

        var names = Run("ps", "-a", "--filter", "name=veloxdev-task-", "--format", "{{.Names}}");
        Assert.AreEqual("", names?.Trim(), "dispose must remove its container");
    }

    private static TaskWorkerSettings Settings()
        => new(
            SandboxKind.Docker,
            Image,
            new ResourceLimits(MemoryMb: 1024, CpuPercent: 100, MaxProcesses: 64, MaxOpenFiles: 4096),
            1,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(2),
            TimeSpan.FromMinutes(2),
            1,
            []);

    private static string LastError = "";

    private static bool DockerAvailable()
        => Run("version", "--format", "{{.Server.Version}}") is not null;

    private static bool ImageExists()
        => Run("image", "inspect", Image) is not null;

    private static string? Run(params string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "docker",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit(30_000);
            LastError = $"exit={process.ExitCode} stderr={error.Trim()}";
            return process.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        public WorkspaceFixture()
        {
            var path = Path.Combine(TestPaths.Temp, "veloxdev-docker-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Store = new TaskStore(path);
        }

        public TaskStore Store { get; }

        public TaskMetadata CreateTask()
            => Store.Create(
                "docker task", null, new TreeDefaultViewModel().Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));

        public void Dispose()
        {
            try { Directory.Delete(Store.Workspace, recursive: true); } catch { }
        }
    }
}
