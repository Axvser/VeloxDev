using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

[TestClass]
public class AgentSelectionToolTests
{
    [TestMethod]
    public void GetAgentSelection_ReportsTheNodesTheUserSelected()
    {
        var tree = new TreeDefaultViewModel();
        var helper = tree.GetHelper();
        helper.CreateNode(new NodeDefaultViewModel());
        helper.CreateNode(new NodeDefaultViewModel());

        var selected = tree.Nodes[1];
        Assert.IsTrue(selected.SelectForAgent());

        var json = WorkflowToolInvoker.Invoke(new WorkflowAgentScope(tree), "GetAgentSelection");
        var result = JObject.Parse(json);

        Assert.AreEqual("ok", (string?)result["status"]);
        Assert.AreEqual(1, (int)result["count"]!);
        Assert.AreEqual(((IRuntimeIdentifiable)selected).RuntimeId, (string?)result["nodes"]![0]!["id"]);
        Assert.AreEqual(nameof(NodeDefaultViewModel), (string?)result["nodes"]![0]!["t"]);
        Assert.AreEqual(1, (int)result["nodes"]![0]!["i"]!);
    }

    [TestMethod]
    public void GetAgentSelection_WithoutASelection_ReturnsAnEmptyList()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        var json = WorkflowToolInvoker.Invoke(new WorkflowAgentScope(tree), "GetAgentSelection");
        var result = JObject.Parse(json);

        Assert.AreEqual(0, (int)result["count"]!);
        Assert.IsEmpty((JArray)result["nodes"]!);
    }
}
