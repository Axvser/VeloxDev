using VeloxDev.Cli.Tasks;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskPathTests
{
    [TestMethod]
    public void ResolvesOnlyRelativePathsInsideTheRoot()
    {
        var root = NewDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "source"));
            var resolved = TaskPaths.ResolveInside(root, "source/workflow.vxwf", "Archive");
            Assert.AreEqual(
                Path.GetFullPath(Path.Combine(root, "source", "workflow.vxwf")),
                resolved);

            var badPaths = new List<string> { "../escape", "/absolute", "source/../../x", "source\\..\\x", "" };
            // "C:/x" is drive-qualified on Windows but a valid relative path on Unix.
            if (OperatingSystem.IsWindows()) badPaths.Add("C:/x");
            foreach (var bad in badPaths)
                Assert.ThrowsExactly<TaskPathException>(() => TaskPaths.ResolveInside(root, bad, "Archive"));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [TestMethod]
    public void LinkToOutsideRootIsRejected()
    {
        var root = NewDirectory();
        var outside = NewDirectory();
        try
        {
            var link = Path.Combine(root, "link");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Assert.Inconclusive("symbolic links are unavailable on this host");
            }

            Assert.ThrowsExactly<TaskPathException>(() => TaskPaths.ResolveInside(root, "link/x", "File"));
        }
        finally
        {
            TryDelete(root);
            TryDelete(outside);
        }
    }

    [TestMethod]
    public void RelativeFormUsesForwardSlashes()
    {
        var root = NewDirectory();
        try
        {
            var nested = Path.Combine(root, "a", "b.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
            File.WriteAllText(nested, "x");
            Assert.AreEqual("a/b.txt", TaskPaths.ToRelative(root, nested));
            Assert.IsTrue(TaskPaths.IsWithin(root, nested));
            Assert.IsFalse(TaskPaths.IsWithin(Path.Combine(root, "a"), Path.Combine(root, "other", "b.txt")));
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static string NewDirectory()
    {
        var path = Path.Combine(TestPaths.Temp, "veloxdev-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
