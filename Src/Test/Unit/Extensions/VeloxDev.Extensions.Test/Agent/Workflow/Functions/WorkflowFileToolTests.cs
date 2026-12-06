using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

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
        var directory = Path.Combine(Path.GetTempPath(), $"veloxdev-agent-files-{Guid.NewGuid():N}");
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
}
