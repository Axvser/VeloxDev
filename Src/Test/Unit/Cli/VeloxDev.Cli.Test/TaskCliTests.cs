using System.Text.Json;
using VeloxDev.Serialization;
using VeloxDev.Testing;

namespace VeloxDev.Cli.Test;

[TestClass]
public class TaskCliTests
{
    [TestMethod]
    public void CreateListShowAndDeleteUseTheJsonContract()
    {
        var workspace = NewWorkspace();
        try
        {
            var (createCode, createOut, _) = Capture(() => TaskCli.Run(
                ["create", "--workspace", workspace, "--description", "cli task", "--json"]));
            Assert.AreEqual(0, createCode);
            using var created = JsonDocument.Parse(createOut);
            var id = created.RootElement.GetProperty("id").GetString()!;

            var (listCode, listOut, _) = Capture(() => TaskCli.Run(
                ["list", "--workspace", workspace, "--json"]));
            Assert.AreEqual(0, listCode);
            StringAssert.Contains(listOut, id);

            var (showCode, showOut, _) = Capture(() => TaskCli.Run(
                ["show", "--workspace", workspace, "--id", id, "--json"]));
            Assert.AreEqual(0, showCode);
            StringAssert.Contains(showOut, "cli task");

            var (deleteCode, _, _) = Capture(() => TaskCli.Run(
                ["delete", "--workspace", workspace, "--id", id, "--permanent", "--json"]));
            Assert.AreEqual(0, deleteCode);

            var (afterCode, afterOut, _) = Capture(() => TaskCli.Run(
                ["list", "--workspace", workspace, "--json"]));
            Assert.AreEqual(0, afterCode);
            StringAssert.Contains(afterOut, "\"total\": 0");
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    [TestMethod]
    public async Task OneShotRunCompletes()
    {
        var workspace = NewWorkspace();
        try
        {
            var tree = VeloxDev.Cli.Test.TestArchive.TreeWithOneNode(out _);
            var store = new VeloxDev.Cli.Tasks.TaskStore(workspace);
            var task = store.Create(
                "run", null, tree.Serialize(),
                JsonSerializer.Serialize(new { assemblies = Array.Empty<string>() }));

            var (code, output, error) = await CaptureAsync(() => TaskCli.RunTaskAsync(
                ["--workspace", workspace, "--task", task.Id, "--start", "0", "--timeout-ms", "20000"],
                CancellationToken.None));

            Assert.AreEqual(0, code, output + error);
            StringAssert.Contains(output, "\"status\":\"ok\"");
        }
        finally
        {
            TryDelete(workspace);
        }
    }

    private static async Task<(int Code, string Output, string Error)> CaptureAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var code = await action();
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    [TestMethod]
    public void MissingRequiredArgumentsFail()
    {
        Assert.AreEqual(1, TaskCli.Run(["create", "--workspace", NewWorkspace()]));
        Assert.AreEqual(1, TaskCli.Run(["show", "--workspace", NewWorkspace()]));
        Assert.AreEqual(1, TaskCli.Run(["delete", "--workspace", NewWorkspace()]));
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
        var path = Path.Combine(TestPaths.Temp, "veloxdev-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
