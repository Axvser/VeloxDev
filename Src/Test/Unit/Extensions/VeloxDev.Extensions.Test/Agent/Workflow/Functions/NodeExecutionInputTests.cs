using System;
using System.Linq;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;
using VeloxDev.Extensions.Test.Examples;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Node execution parameters and batch outcomes: JSON text is delivered as a structured value, and a batch
/// that failed in whole or in part says so in its standard outcome fields.
/// </summary>
[TestClass]
public class NodeExecutionInputTests
{
    [TestMethod]
    public void ExecuteNode_ParsesJsonParameterIntoStructuredValue()
    {
        var tree = new TreeDefaultViewModel();
        var node = new PythonScriptNodeViewModel();
        tree.GetHelper().CreateNode(node);
        var stub = new StubPythonHelper();
        node.SetHelper(stub);
        var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ExecuteNode",
            ("nodeIndex", 0),
            ("parameter", """{"seed":"probe"}""")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(1, stub.Drives(node.Title),
            "a JSON object parameter must arrive as a dictionary, not a string");
    }

    [TestMethod]
    public void ExecuteNode_KeepsPlainTextParameterAsString()
    {
        var tree = new TreeDefaultViewModel();
        var node = new PythonScriptNodeViewModel();
        tree.GetHelper().CreateNode(node);
        var stub = new StubPythonHelper();
        node.SetHelper(stub);
        var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ExecuteNode",
            ("nodeIndex", 0),
            ("parameter", "probe")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(0, stub.Drives(node.Title), "plain text stays a string");
    }

    [TestMethod]
    public void ExecuteNodes_ReportsPartialOutcome()
    {
        var tree = new TreeDefaultViewModel();
        var hanging = new PythonScriptNodeViewModel();
        var fast = new PythonScriptNodeViewModel();
        tree.GetHelper().CreateNode(hanging);
        tree.GetHelper().CreateNode(fast);
        hanging.SetHelper(new StubPythonHelper { PerCallDelay = TimeSpan.FromSeconds(30) });
        fast.SetHelper(new StubPythonHelper());
        var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);

        // 足够宽松的单节点超时：慢 runner 上 100ms 连立即返回的节点都可能来不及完成。
        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ExecuteNodes",
            ("nodeIndicesJson", "[0,1]"),
            ("timeoutMs", 2000)));

        Assert.AreEqual("partial", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(2, result["total"]?.Value<int>());
        Assert.AreEqual(1, result["completed"]?.Value<int>());
        Assert.AreEqual(1, result["failed"]?.Value<int>());
        Assert.HasCount(1, (result["errors"] as JArray)!);
    }
    [TestMethod]
    public void ExecuteNode_TextMode_KeepsJsonLookingTextAsString()
    {
        var tree = new TreeDefaultViewModel();
        var node = new PythonScriptNodeViewModel();
        tree.GetHelper().CreateNode(node);
        var stub = new StubPythonHelper();
        node.SetHelper(stub);
        var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ExecuteNode",
            ("nodeIndex", 0),
            ("parameter", """{"seed":"probe"}"""),
            ("parameterMode", "text")));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(0, stub.Drives(node.Title), "text mode keeps raw JSON-looking text as a string");
    }

    [TestMethod]
    public void ExecuteNode_JsonMode_RejectsInvalidJson()
    {
        var tree = new TreeDefaultViewModel();
        var node = new PythonScriptNodeViewModel();
        tree.GetHelper().CreateNode(node);
        node.SetHelper(new StubPythonHelper());
        var scope = new WorkflowAgentScope(tree).ConfigureAllowNodeExecution(true);

        var result = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "ExecuteNode",
            ("nodeIndex", 0),
            ("parameter", "not-json"),
            ("parameterMode", "json")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        StringAssert.Contains(result["message"]?.Value<string>() ?? string.Empty, "Invalid JSON");
    }
}
