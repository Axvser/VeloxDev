using System.Text.Json;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

/// <summary>Direct checks for the task directory format; no process or MCP transport is involved.</summary>
[TestClass]
public class TaskStoreTests
{
    [TestMethod]
    public void IdsAreLowercaseUuidv7AndPathSafe()
    {
        var id = TaskId.NewId();
        Assert.AreEqual(36, id.Length);
        Assert.AreEqual(id.ToLowerInvariant(), id);
        Assert.IsTrue(TaskId.IsValid(id));
        Assert.AreEqual('7', id[14]);
        Assert.IsFalse(TaskId.IsValid("../" + id));
        Assert.IsFalse(TaskId.IsValid(id.ToUpperInvariant()));
    }

    [TestMethod]
    public void CreateListReadAndDeleteUseOneDirectoryPerTask()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var metadata = store.Create(
                "first task", "request-1", new TreeDefaultViewModel().Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));

            Assert.AreEqual(metadata.Id, Path.GetFileName(store.DirectoryFor(metadata.Id)));
            Assert.IsTrue(File.Exists(Path.Combine(store.DirectoryFor(metadata.Id), ".task.json")));
            Assert.AreEqual(1, store.List().Tasks.Count);
            Assert.AreEqual("first task", store.Read(metadata.Id).Description);

            var again = store.Create(
                "duplicate", "request-1", new TreeDefaultViewModel().Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));
            Assert.AreEqual(metadata.Id, again.Id, "requestId must make creation idempotent");

            store.Delete(metadata.Id, permanently: false);
            Assert.AreEqual(0, store.List().Tasks.Count);
            Assert.IsTrue(Directory.Exists(Path.Combine(store.TrashRoot)));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void ImportCopiesAndHashesIntoTheTaskSource()
    {
        var workspace = NewWorkspace();
        try
        {
            var source = Path.Combine(workspace, "import");
            Directory.CreateDirectory(source);
            var archive = Path.Combine(source, "graph.vxwf");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());

            var store = new TaskStore(workspace);
            var metadata = store.Create(
                "imported", null, new TreeDefaultViewModel().Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));

            var imported = TaskImporter.Import(store, metadata.Id, new TaskImportRequest(
                archive,
                Array.Empty<string>(),
                Array.Empty<TaskPackage>(),
                RootType: null,
                AllowExecution: false,
                AllowedCommands: Array.Empty<string>(),
                SourceRoots: new[] { workspace }));

            Assert.AreEqual(1, imported.Revision);
            Assert.IsTrue(File.Exists(store.ArchivePath(metadata.Id)));
            Assert.IsTrue(imported.Hashes.ContainsKey(TaskLayout.ArchiveRelativePath));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    private static string NewWorkspace()
    {
        var path = Path.Combine(TestPaths.Temp, "veloxdev-task-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch { /* the test process may still hold a handle on Windows */ }
    }
}
