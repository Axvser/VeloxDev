using System.Text.Json;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskImporterTests
{
    [TestMethod]
    public void ImportCopiesHashesAndSnapshotVerifies()
    {
        var workspace = NewWorkspace();
        try
        {
            var source = Path.Combine(workspace, "import");
            Directory.CreateDirectory(source);
            var archive = Path.Combine(source, "graph.json");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());
            var assembly = Path.Combine(source, "Fake.dll");
            File.WriteAllText(assembly, "not really an assembly");

            var store = new TaskStore(workspace);
            var task = store.Create("imported", null, EmptyArchive(), EmptyManifest());
            var imported = TaskImporter.Import(store, task.Id, new TaskImportRequest(
                archive,
                [assembly],
                [],
                RootType: null,
                AllowExecution: false,
                AllowedCommands: [],
                SourceRoots: [workspace]));

            Assert.AreEqual(1, imported.Revision);
            Assert.AreEqual(1, imported.Resources.Assemblies.Count);
            Assert.IsTrue(File.Exists(store.ArchivePath(task.Id)));
            Assert.IsTrue(File.Exists(Path.Combine(store.SourceDirectory(task.Id), "lib", "Fake.dll")));

            var directory = TaskDirectory.Open(store.DirectoryFor(task.Id));
            var snapshot = TaskImporter.CreateSnapshot(directory, imported, "open-1");
            Assert.IsTrue(File.Exists(snapshot.ArchivePath));
            Assert.IsTrue(File.Exists(Path.Combine(snapshot.Directory, "lib", "Fake.dll")));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void SnapshotRejectsTamperedSource()
    {
        var workspace = NewWorkspace();
        try
        {
            var source = Path.Combine(workspace, "import");
            Directory.CreateDirectory(source);
            var archive = Path.Combine(source, "graph.json");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());

            var store = new TaskStore(workspace);
            var task = store.Create("task", null, EmptyArchive(), EmptyManifest());
            var imported = TaskImporter.Import(store, task.Id, new TaskImportRequest(
                archive, [], [], null, false, [], [workspace]));

            File.AppendAllText(store.ArchivePath(task.Id), " ");
            var directory = TaskDirectory.Open(store.DirectoryFor(task.Id));
            Assert.ThrowsExactly<TaskStoreException>(
                () => TaskImporter.CreateSnapshot(directory, imported, "open-1"));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void ImportRejectsSourcesOutsideAllowedRoots()
    {
        var workspace = NewWorkspace();
        var outside = NewWorkspace();
        try
        {
            var archive = Path.Combine(outside, "graph.json");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());
            var store = new TaskStore(workspace);
            var task = store.Create("task", null, EmptyArchive(), EmptyManifest());

            Assert.ThrowsExactly<TaskPathException>(() => TaskImporter.Import(store, task.Id, new TaskImportRequest(
                archive, [], [], null, false, [], [workspace])));
        }
        finally
        {
            TryDelete(workspace);
            TryDelete(outside);
        }
    }

    [TestMethod]
    public void DuplicateAssemblyFileNamesAreRejected()
    {
        var workspace = NewWorkspace();
        try
        {
            var source = Path.Combine(workspace, "import");
            var one = Path.Combine(source, "one");
            var two = Path.Combine(source, "two");
            Directory.CreateDirectory(one);
            Directory.CreateDirectory(two);
            var archive = Path.Combine(source, "graph.json");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());
            var first = Path.Combine(one, "Same.dll");
            var second = Path.Combine(two, "Same.dll");
            File.WriteAllText(first, "one");
            File.WriteAllText(second, "two");

            var store = new TaskStore(workspace);
            var task = store.Create("task", null, EmptyArchive(), EmptyManifest());
            Assert.ThrowsExactly<TaskStoreException>(() => TaskImporter.Import(store, task.Id, new TaskImportRequest(
                archive, [first, second], [], null, false, [], [workspace])));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void CleanupRuntimeKeepsOnlyTheNamedSnapshot()
    {
        var workspace = NewWorkspace();
        try
        {
            var source = Path.Combine(workspace, "import");
            Directory.CreateDirectory(source);
            var archive = Path.Combine(source, "graph.json");
            File.WriteAllText(archive, new TreeDefaultViewModel().Serialize());
            var store = new TaskStore(workspace);
            var task = store.Create("task", null, EmptyArchive(), EmptyManifest());
            var metadata = TaskImporter.Import(store, task.Id, new TaskImportRequest(
                archive, [], [], null, false, [], [workspace]));
            var directory = TaskDirectory.Open(store.DirectoryFor(task.Id));
            TaskImporter.CreateSnapshot(directory, metadata, "keep");
            TaskImporter.CreateSnapshot(directory, metadata, "drop");

            TaskImporter.CleanupRuntime(directory, "keep");
            var runtime = store.RuntimeDirectory(task.Id);
            Assert.IsTrue(Directory.Exists(Path.Combine(runtime, "keep")));
            Assert.IsFalse(Directory.Exists(Path.Combine(runtime, "drop")));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    private static string EmptyArchive() => new TreeDefaultViewModel().Serialize();

    private static string EmptyManifest()
        => JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() });

    private static string NewWorkspace()
    {
        var path = Path.Combine(TestPaths.Temp, "veloxdev-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
