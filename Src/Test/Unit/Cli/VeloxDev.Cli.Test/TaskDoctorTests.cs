using VeloxDev.Cli.Tasks;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskDoctorTests
{
    [TestMethod]
    public void HealthyWorkspaceExitsZero()
    {
        var workspace = NewWorkspace();
        try
        {
            var (code, output, _) = Capture(() => TaskDoctor.Run(["--workspace", workspace, "--json"]));
            Assert.AreEqual(0, code);
            StringAssert.Contains(output, "\"status\": \"ok\"");
            StringAssert.Contains(output, "\"file-lock\"");
            StringAssert.Contains(output, "\"atomic-write\"");
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public void MissingWorkspaceIsAUsageError()
    {
        var (code, _, error) = Capture(() => TaskDoctor.Run([]));
        Assert.AreEqual(2, code);
        StringAssert.Contains(error, "--workspace");
    }

    [TestMethod]
    public void CorruptTaskIsAWarningNotAnError()
    {
        var workspace = NewWorkspace();
        try
        {
            var store = new TaskStore(workspace);
            var id = TaskId.NewId();
            var directory = Path.Combine(store.TasksRoot, id);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, TaskLayout.MetadataFileName), "not json");

            var (code, output, _) = Capture(() => TaskDoctor.Run(["--workspace", workspace, "--json"]));
            Assert.AreEqual(0, code, "warnings alone must not fail doctor");
            StringAssert.Contains(output, "warning");
            StringAssert.Contains(output, id);
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    private static (int Code, string Output, string Error) Capture(Func<int> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var code = action();
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string NewWorkspace()
    {
        var path = Path.Combine(TestPaths.Temp, "veloxdev-doctor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
