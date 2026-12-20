using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Compile results have a compact summary mode: counts and node orders without the full per-node plans.
/// </summary>
[TestClass]
public class CompileSummaryTests
{
    private static WorkflowAgentScope ScopeWithNode()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        return new WorkflowAgentScope(tree);
    }

    [TestMethod]
    public void CompileWorkflow_SummaryOnly_OmitsFullGraphEntries()
    {
        var scope = ScopeWithNode();

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "CompileWorkflow",
            ("startNodeIndex", 0),
            ("summaryOnly", true)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsTrue(result["summaryOnly"]?.Value<bool>() ?? false);
        Assert.IsNull(result["entries"], "summary mode must not send the full graph entries");
        var graphs = (JArray)result["graphs"]!;
        Assert.IsNotEmpty(graphs);
        Assert.AreEqual(1, graphs[0]!["nodeCount"]?.Value<int>());
        Assert.IsNotNull(result["nodeOrders"]);
    }

    [TestMethod]
    public void CompileWorkflow_Default_StillReturnsEntries()
    {
        var scope = ScopeWithNode();

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "CompileWorkflow",
            ("startNodeIndex", 0)));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.IsNotNull(result["entries"]);
        Assert.IsNull(result["graphs"]);
    }
}
