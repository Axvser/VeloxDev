using System;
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
}
