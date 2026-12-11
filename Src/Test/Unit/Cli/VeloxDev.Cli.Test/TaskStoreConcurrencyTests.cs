using System.Text.Json;
using VeloxDev.Cli.Tasks;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskStoreConcurrencyTests
{
    [TestMethod]
    public void CollidingIdFactoryRetriesWithAnotherId()
    {
        var workspace = NewWorkspace();
        try
        {
            var fixedId = TaskId.NewId();
            var alternate = TaskId.NewId();
            var calls = 0;
            var store = new TaskStore(workspace, () => Interlocked.Increment(ref calls) <= 2 ? fixedId : alternate);

            var first = store.Create("first", null, EmptyArchive(), EmptyManifest());
            var second = store.Create("second", null, EmptyArchive(), EmptyManifest());

            Assert.AreEqual(fixedId, first.Id);
            Assert.AreEqual(alternate, second.Id);
            Assert.AreEqual(2, store.List().Tasks.Count);
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void CorruptMetadataIsReportedAndSkipped()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var id = TaskId.NewId();
            var directory = Path.Combine(store.TasksRoot, id);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, TaskLayout.MetadataFileName), "{ not json");

            var scan = store.List();
            Assert.AreEqual(0, scan.Tasks.Count);
            Assert.IsTrue(scan.Warnings.Any(warning => warning.Contains(id, StringComparison.Ordinal)));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void RequestIdIsIdempotentUnderConcurrency()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var ids = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, 32, _ =>
                ids.Add(store.Create("same", "request-42", EmptyArchive(), EmptyManifest()).Id));

            Assert.AreEqual(1, ids.Distinct(StringComparer.Ordinal).Count());
            Assert.AreEqual(1, store.List().Tasks.Count);
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void UpdateRefusesWhileTheTaskIsOpen()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var metadata = store.Create("task", null, EmptyArchive(), EmptyManifest());
            using var taskLock = store.Acquire(metadata.Id, TimeSpan.Zero);
            Assert.ThrowsExactly<TaskBusyException>(
                () => store.Rename(metadata.Id, "renamed"));
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void DeleteReleasesItsOwnLockBeforeMoving()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var metadata = store.Create("task", null, EmptyArchive(), EmptyManifest());
            var directory = store.DirectoryFor(metadata.Id);
            store.Delete(metadata.Id, permanently: false);
            Assert.IsFalse(Directory.Exists(directory));
            Assert.AreEqual(0, store.List().Tasks.Count);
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
        var path = Path.Combine(TestPaths.Temp, "veloxdev-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
