using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem.StandardEx;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

[TestClass]
public class NodeGroupToolTests
{
    [TestMethod]
    public void DeleteNodes_DeletesTheSetAndUndoesItInOneStep()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var initialNodes = tree.Nodes.Count;
        var initialLinks = tree.Links.Count;

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "DeleteNodes",
            ("nodeIndicesJson", "[0,1]")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(2, result["deleted"]?.Value<int>());
        Assert.AreEqual(initialNodes - 2, result["remaining"]?.Value<int>());
        Assert.AreEqual(initialNodes - 2, tree.Nodes.Count);
        Assert.IsLessThan(initialLinks, tree.Links.Count);

        tree.StandardUndo();

        Assert.AreEqual(initialNodes, tree.Nodes.Count);
        Assert.AreEqual(initialLinks, tree.Links.Count);
    }

    [TestMethod]
    public void ForkNodes_CopiesTheSetWithInternalLinksAndOffset()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var beforeNodes = tree.Nodes.Count;
        var beforeLinks = tree.Links.Count;
        var origin = tree.Nodes[0].GetWorldAnchor();

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ForkNodes",
            ("nodeIndicesJson", "[0,1]"), ("offsetX", 100), ("offsetY", 50)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(2, result["nodes"]?.Value<int>());
        Assert.AreEqual(1, result["links"]?.Value<int>());
        Assert.AreEqual(2, ((JArray)result["created"]!).Count);
        Assert.AreEqual(beforeNodes + 2, tree.Nodes.Count);
        Assert.AreEqual(beforeLinks + 1, tree.Links.Count);
        var clone = tree.Nodes[beforeNodes].GetWorldAnchor();
        Assert.AreEqual(origin.Horizontal + 100, clone.Horizontal, 1e-9);
        Assert.AreEqual(origin.Vertical + 50, clone.Vertical, 1e-9);
    }

    [TestMethod]
    public void MoveNodes_MovesEveryIndexedNodeByTheOffset()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var first = tree.Nodes[0].GetWorldAnchor();
        var second = tree.Nodes[1].GetWorldAnchor();

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "MoveNodes",
            ("nodeIndicesJson", "[0,1]"), ("offsetX", 25), ("offsetY", -10)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(2, result["moved"]?.Value<int>());
        var movedFirst = tree.Nodes[0].GetWorldAnchor();
        var movedSecond = tree.Nodes[1].GetWorldAnchor();
        Assert.AreEqual(first.Horizontal + 25, movedFirst.Horizontal, 1e-9);
        Assert.AreEqual(first.Vertical - 10, movedFirst.Vertical, 1e-9);
        Assert.AreEqual(second.Horizontal + 25, movedSecond.Horizontal, 1e-9);
        Assert.AreEqual(second.Vertical - 10, movedSecond.Vertical, 1e-9);
    }

    [TestMethod]
    public void GroupTools_AcceptANativeJsonArrayArgument()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var indices = JsonSerializer.SerializeToElement(new[] { 0, 1 });

        var fork = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ForkNodes",
            ("nodeIndicesJson", indices), ("offsetX", 10), ("offsetY", 20)));
        Assert.AreEqual("ok", fork["status"]?.Value<string>(), fork.ToString());
        Assert.AreEqual(2, fork["nodes"]?.Value<int>());

        var move = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "MoveNodes",
            ("nodeIndicesJson", indices), ("offsetX", 5), ("offsetY", 5)));
        Assert.AreEqual("ok", move["status"]?.Value<string>(), move.ToString());
        Assert.AreEqual(2, move["moved"]?.Value<int>());

        var delete = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "DeleteNodes",
            ("nodeIndicesJson", indices)));
        Assert.AreEqual("ok", delete["status"]?.Value<string>(), delete.ToString());
        Assert.AreEqual(2, delete["deleted"]?.Value<int>());
    }

    [TestMethod]
    public void DeleteNodes_RejectsMalformedElementsWithoutTouchingNodeZero()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var before = tree.Nodes.Count;
        var first = tree.Nodes[0];

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "DeleteNodes",
            ("nodeIndicesJson", JsonSerializer.SerializeToElement(new object?[] { null }))));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(before, tree.Nodes.Count);
        Assert.AreSame(first, tree.Nodes[0]);
    }

    [TestMethod]
    public void DeleteNodes_SkipsAndReportsMalformedElementsBesideValidOnes()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var before = tree.Nodes.Count;
        var first = tree.Nodes[0];

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "DeleteNodes",
            ("nodeIndicesJson", JsonSerializer.SerializeToElement(new object?[] { 1, "abc" }))));

        Assert.AreEqual("partial", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(1, result["deleted"]?.Value<int>());
        Assert.AreEqual(before - 1, tree.Nodes.Count);
        Assert.AreSame(first, tree.Nodes[0]);
        Assert.Contains("not a node index", result["errors"]!.ToString());
    }

    [TestMethod]
    public void DeleteNodes_ReportsDuplicateIndices()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "DeleteNodes",
            ("nodeIndicesJson", "[0,0]")));

        Assert.AreEqual("partial", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(1, result["requested"]?.Value<int>());
        Assert.AreEqual(1, result["deleted"]?.Value<int>());
        Assert.Contains("Duplicate index 0", result["errors"]!.ToString());
    }

    [TestMethod]
    public void GroupTools_SerializeConcurrentCallsOnTheSameTree()
    {
        using var session = HeadlessDemo.Create();
        var tree = session.Tree;
        var scope = new WorkflowAgentScope(tree);
        var tools = scope.ProvideTools().OfType<AIFunction>()
            .ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        var beforeNodes = tree.Nodes.Count;
        var beforeLinks = tree.Links.Count;

        string Invoke(string name, params (string Name, object? Value)[] args)
        {
            var callArgs = new AIFunctionArguments();
            foreach (var (key, value) in args) callArgs[key] = value;
            return tools[name].InvokeAsync(callArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult()?.ToString() ?? string.Empty;
        }

        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            i % 2 == 0
                ? Invoke("ForkNodes", ("nodeIndicesJson", "[0,1]"), ("offsetX", 10.0), ("offsetY", 10.0))
                : Invoke("MoveNodes", ("nodeIndicesJson", "[0,1]"), ("offsetX", 1.0), ("offsetY", 1.0)))).ToArray();
        Task.WaitAll(tasks);

        foreach (var task in tasks)
        {
            var result = JObject.Parse(task.Result);
            Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        }

        Assert.AreEqual(beforeNodes + 4 * 2, tree.Nodes.Count);
        Assert.AreEqual(beforeLinks + 4, tree.Links.Count);
        foreach (var node in tree.Nodes)
            Assert.AreSame(tree, node.Parent);
        foreach (var link in tree.Links)
            Assert.IsTrue(tree.LinksMap.TryGetValue(link.Sender!, out var targets) && targets.ContainsKey(link.Receiver!));
    }
}
