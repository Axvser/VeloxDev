using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Dirty marking is unconditional: a read-only tool call marks the tree exactly like a mutation does. The helper's
/// raw-request counter is what makes that visible without depending on the tick's coalescing.
/// </summary>
[TestClass]
public class DirtyMarkingMetricsTests
{
    [TestMethod]
    public void AQueryToolCountsAsADirtyRequest()
    {
        var tree = new TreeDefaultViewModel();
        var helper = new TreeHelper(200d);
        tree.SetHelper(helper);

        try
        {
            var scope = new WorkflowAgentScope(tree);

            WorkflowToolInvoker.Invoke(scope, "ListNodes");

            Assert.AreEqual(
                1,
                helper.DirtyRequestCount,
                "a read-only tool call marks the tree dirty, and the helper counts the raw request");
        }
        finally
        {
            helper.Uninstall(tree);
        }
    }

    [TestMethod]
    public void ACompiledRunMarksTheTreeDirtyForNodeCompletionAndRunEnd()
    {
        var tree = new TreeDefaultViewModel();
        var helper = new CountingHelper();
        tree.SetHelper(helper);

        try
        {
            var node = new NodeDefaultViewModel();
            tree.GetHelper().CreateNode(node);

            var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);
            var result = JObject.Parse(
                WorkflowToolInvoker.Invoke(scope, "RunCompiledWorkflow", ("startNodeIndex", 0)));

            Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
            Assert.IsTrue(helper.DirtyMarks >= 2,
                $"the compiled run marks after its node and at run end, in addition to the tool wrapper; got {helper.DirtyMarks}");
        }
        finally
        {
            helper.Uninstall(tree);
        }
    }
}
