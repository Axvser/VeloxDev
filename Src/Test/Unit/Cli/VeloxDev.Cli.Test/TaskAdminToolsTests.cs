using System.Text.Json;
using VeloxDev.Cli;
using VeloxDev.Cli.Sandbox;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskAdminToolsTests
{
    [TestMethod]
    public void CreatesListsDescribesRenamesAndDeletes()
    {
        using var fixture = new WorkspaceFixture();
        var (store, admin, _) = fixture.Build();

        var created = Parse(admin.CreateTask("first task"));
        var id = created.GetProperty("task").GetProperty("id").GetString()!;
        Assert.AreEqual(36, id.Length);

        var listed = Parse(admin.ListTasks());
        Assert.AreEqual(1, listed.GetProperty("total").GetInt32());

        var described = Parse(admin.DescribeTask(id));
        Assert.AreEqual(id, described.GetProperty("task").GetProperty("id").GetString());

        var renamed = Parse(admin.RenameTask(id, "renamed"));
        Assert.AreEqual("renamed", renamed.GetProperty("task").GetProperty("description").GetString());

        Parse(admin.DeleteTask(id).GetAwaiter().GetResult());
        Assert.AreEqual(0, store.List().Tasks.Count);
    }

    [TestMethod]
    public void RequestIdReturnsTheSameTaskWithoutReimporting()
    {
        using var fixture = new WorkspaceFixture();
        var (_, admin, _) = fixture.Build();

        var first = Parse(admin.CreateTask("task", "request-1"));
        var second = Parse(admin.CreateTask("task", "request-1"));

        Assert.AreEqual(
            first.GetProperty("task").GetProperty("id").GetString(),
            second.GetProperty("task").GetProperty("id").GetString());
        Assert.IsTrue(second.GetProperty("idempotent").GetBoolean());
    }

    [TestMethod]
    public void TaskLimitAndPathEscapeAreRefused()
    {
        using var fixture = new WorkspaceFixture(maxTasks: 1);
        var (_, admin, _) = fixture.Build();
        Parse(admin.CreateTask("one"));

        using var tooMany = JsonDocument.Parse(admin.CreateTask("two"));
        Assert.AreEqual("error", tooMany.RootElement.GetProperty("status").GetString());

        var outside = Path.Combine(TestPaths.Temp, "veloxdev-outside-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(outside, new TreeDefaultViewModel().Serialize());
        try
        {
            using var other = new WorkspaceFixture(maxTasks: 10);
            var (_, otherAdmin, _) = other.Build();
            using var escaped = JsonDocument.Parse(otherAdmin.CreateTask("escape", sourceArchive: outside));
            Assert.AreEqual("error", escaped.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            try { File.Delete(outside); } catch { }
        }
    }

    [TestMethod]
    public void ReadOnlyPolicyHidesMutatingManagementTools()
    {
        using var fixture = new WorkspaceFixture();
        var (_, admin, _) = fixture.Build();
        var tools = ToolRegistrar.Create(admin, new ToolPolicy(true, [], []))
            .Select(tool => tool.ProtocolTool.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.IsTrue(tools.Contains("WorkspaceInfo"));
        Assert.IsTrue(tools.Contains("ListTasks"));
        Assert.IsTrue(tools.Contains("DescribeTask"));
        Assert.IsFalse(tools.Contains("CreateTask"));
        Assert.IsFalse(tools.Contains("DeleteTask"));
        Assert.IsFalse(tools.Contains("ImportTaskResources"));
    }

    [TestMethod]
    public void ImportsAnArchiveAndManifestIntoTheTask()
    {
        using var fixture = new WorkspaceFixture();
        var (store, admin, _) = fixture.Build();
        var source = Path.Combine(store.Workspace, "source");
        Directory.CreateDirectory(source);
        var archive = Path.Combine(source, "graph.json");
        File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());

        var created = Parse(admin.CreateTask("imported", sourceArchive: archive));
        var id = created.GetProperty("task").GetProperty("id").GetString()!;
        var metadata = store.Read(id);
        Assert.AreEqual(1, metadata.Revision);
        Assert.IsTrue(File.Exists(store.ArchivePath(id)));
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.AreNotEqual("error", document.RootElement.TryGetProperty("status", out var status)
            ? status.GetString()
            : "ok", json);
        return document.RootElement.Clone();
    }

    private sealed class WorkspaceFixture : IDisposable
    {
        private readonly string _workspace;
        private readonly int _maxTasks;

        public WorkspaceFixture(int maxTasks = 10)
        {
            _workspace = Path.Combine(TestPaths.Temp, "veloxdev-admin-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_workspace);
            _maxTasks = maxTasks;
        }

        public (TaskStore Store, TaskAdminTools Admin, TaskRegistry Registry) Build()
        {
            var store = new TaskStore(_workspace);
            var settings = new TaskRuntimeSettings(
                new TaskWorkerSettings(
                    SandboxKind.BestEffort,
                    null,
                    ResourceLimits.None,
                    1,
                    TimeSpan.FromMinutes(1),
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromSeconds(30),
                    1,
                    []),
                [],
                _maxTasks);
            var registry = new TaskRegistry(store, new TaskToolSurface([], "test"), settings);
            var trust = PluginTrustPolicy.Create(null, [], store.Workspace);
            return (store, new TaskAdminTools(store, registry, settings, trust), registry);
        }

        public void Dispose()
        {
            try { Directory.Delete(_workspace, recursive: true); } catch { }
        }
    }
}
