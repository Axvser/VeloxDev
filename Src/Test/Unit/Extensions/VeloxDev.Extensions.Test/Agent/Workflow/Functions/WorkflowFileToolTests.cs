using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;
using VeloxDev.Testing;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>The host-configured file channel that lets an embedded Agent handle documents over the result cap.</summary>
[TestClass]
public class WorkflowFileToolTests
{
    private readonly List<string> _directories = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories)
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        _directories.Clear();
    }

    private string Scratch()
    {
        var directory = Path.Combine(TestPaths.Temp, $"veloxdev-agent-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        _directories.Add(directory);
        return directory;
    }

    private static WorkflowAgentScope TreeWith(int nodes)
    {
        var tree = new TreeDefaultViewModel();
        for (var i = 0; i < nodes; i++)
            tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        return new WorkflowAgentScope(tree);
    }

    [TestMethod]
    public void FileToolsAreAbsentWithoutAWorkflowDirectory()
    {
        var names = TreeWith(1).ProvideTools()
            .Select(tool => tool.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.IsFalse(names.Contains("SaveWorkflowToFile"));
        Assert.IsFalse(names.Contains("LoadWorkflowFromFile"));
    }

    [TestMethod]
    public void SaveAndLoadRoundTripInsideTheDirectory()
    {
        var directory = Scratch();
        var scope = TreeWith(2).WithWorkflowDirectory(directory);

        var save = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "SaveWorkflowToFile", ("path", "graph.json")));

        Assert.AreEqual("ok", save["status"]?.Value<string>(), save.ToString());
        Assert.AreEqual(2, save["nodeCount"]?.Value<int>(), save.ToString());
        Assert.IsTrue(File.Exists(Path.Combine(directory, "graph.json")));
        Assert.IsFalse(File.Exists(Path.Combine(directory, "graph.json.lock")),
            "the writer must remove its own lock file when it is done");

        var target = new WorkflowAgentScope(new TreeDefaultViewModel()).WithWorkflowDirectory(directory);
        var changed = 0;
        target.TreeChanged += (_, _) => changed++;

        var load = JObject.Parse(WorkflowToolInvoker.Invoke(
            target, "LoadWorkflowFromFile", ("path", "graph.json")));

        Assert.AreEqual("ok", load["status"]?.Value<string>(), load.ToString());
        Assert.AreEqual(2, target.Tree.Nodes.Count);
        Assert.AreEqual(1, changed, "the host must be told to rebind the surface");
    }

    [TestMethod]
    public void PathsCannotEscapeTheDirectory()
    {
        var directory = Scratch();
        var scope = TreeWith(1).WithWorkflowDirectory(directory);

        var relative = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "SaveWorkflowToFile", ("path", "../escape.json")));
        Assert.AreEqual("error", relative["status"]?.Value<string>(), relative.ToString());

        var absolute = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "SaveWorkflowToFile", ("path", Path.Combine(directory, "absolute.json"))));
        Assert.AreEqual("error", absolute["status"]?.Value<string>(), absolute.ToString());

        Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(directory)!, "escape.json")));
    }

    [TestMethod]
    public void FullDocumentOverTheCapPointsAtTheFileTool()
    {
        var scope = TreeWith(40)
            .WithWorkflowDirectory(Scratch())
            .WithMaxToolResultChars(400);

        var answer = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "SerializeWorkflow", ("mode", "full")));

        Assert.AreEqual("truncated", answer["status"]?.Value<string>(), answer.ToString());
        Assert.AreEqual(400, answer["limit"]?.Value<int>(), answer.ToString());
        Assert.IsTrue(answer["originalLength"]?.Value<int>() > 400);
        Assert.AreEqual("SaveWorkflowToFile", answer["suggestedTool"]?.Value<string>(), answer.ToString());
    }

    [TestMethod]
    public async Task FileToolsBindAsAwaitableFunctions()
    {
        var directory = Scratch();
        var scope = TreeWith(2).WithWorkflowDirectory(directory);

        var save = scope.ProvideTools().OfType<AIFunction>()
            .First(tool => tool.Name == "SaveWorkflowToFile");
        var saved = JObject.Parse(AsText(await save.InvokeAsync(
            new AIFunctionArguments { ["path"] = "graph.json" }, CancellationToken.None)));
        Assert.AreEqual("ok", saved["status"]?.Value<string>(), saved.ToString());

        var target = new WorkflowAgentScope(new TreeDefaultViewModel()).WithWorkflowDirectory(directory);
        var load = target.ProvideTools().OfType<AIFunction>()
            .First(tool => tool.Name == "LoadWorkflowFromFile");
        var loaded = JObject.Parse(AsText(await load.InvokeAsync(
            new AIFunctionArguments { ["path"] = "graph.json" }, CancellationToken.None)));
        Assert.AreEqual("ok", loaded["status"]?.Value<string>(), loaded.ToString());
        Assert.AreEqual(2, target.Tree.Nodes.Count);
    }

    [TestMethod]
    public void SaveReportsAFileLockHeldByAnotherWriter()
    {
        var directory = Scratch();
        var scope = TreeWith(1).WithWorkflowDirectory(directory);
        var lockPath = Path.Combine(directory, "graph.json.lock");

        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var answer = JObject.Parse(WorkflowToolInvoker.Invoke(
                scope, "SaveWorkflowToFile", ("path", "graph.json")));

            Assert.AreEqual("error", answer["status"]?.Value<string>(), answer.ToString());
            Assert.IsTrue(
                (answer["message"]?.Value<string>() ?? string.Empty).Contains(lockPath, StringComparison.OrdinalIgnoreCase),
                "the refusal must name the lock file: " + answer);
            Assert.IsFalse(File.Exists(Path.Combine(directory, "graph.json")));
            Assert.IsTrue(File.Exists(lockPath), "a writer that never held the lock must not delete it");
        }
    }

    [TestMethod]
    public void LoadRefusesAFileOverTheConfiguredByteCap()
    {
        var directory = Scratch();
        var source = TreeWith(2).WithWorkflowDirectory(directory);
        var saved = JObject.Parse(WorkflowToolInvoker.Invoke(
            source, "SaveWorkflowToFile", ("path", "graph.json")));
        Assert.AreEqual("ok", saved["status"]?.Value<string>(), saved.ToString());

        var length = new FileInfo(Path.Combine(directory, "graph.json")).Length;
        Assert.IsTrue(length > 1);

        var target = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithWorkflowDirectory(directory)
            .WithWorkflowFileMaxBytes((int)length - 1);
        var changed = 0;
        target.TreeChanged += (_, _) => changed++;

        var answer = JObject.Parse(WorkflowToolInvoker.Invoke(
            target, "LoadWorkflowFromFile", ("path", "graph.json")));

        Assert.AreEqual("error", answer["status"]?.Value<string>(), answer.ToString());
        Assert.IsTrue(
            (answer["message"]?.Value<string>() ?? string.Empty)
                .Contains("limit", StringComparison.OrdinalIgnoreCase),
            answer.ToString());
        Assert.AreEqual(0, target.Tree.Nodes.Count, "an over-cap file must not replace the tree");
        Assert.AreEqual(0, changed, "an over-cap file must not raise TreeChanged");
    }

    [TestMethod]
    public void APathThroughAnEscapingLinkIsRejected()
    {
        var directory = Scratch();
        var outside = Scratch();
        var scope = TreeWith(1).WithWorkflowDirectory(directory);

        try
        {
            Directory.CreateSymbolicLink(Path.Combine(directory, "escape"), outside);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("symbolic links are not available here: " + ex.Message);
        }

        var answer = JObject.Parse(WorkflowToolInvoker.Invoke(
            scope, "SaveWorkflowToFile", ("path", "escape/graph.json")));

        Assert.AreEqual("error", answer["status"]?.Value<string>(), answer.ToString());
        Assert.IsFalse(File.Exists(Path.Combine(outside, "graph.json")));
    }

    private static string AsText(object? result) => result switch
    {
        string text => text,
        JsonElement element => element.GetString() ?? string.Empty,
        _ => result?.ToString() ?? string.Empty,
    };
}
