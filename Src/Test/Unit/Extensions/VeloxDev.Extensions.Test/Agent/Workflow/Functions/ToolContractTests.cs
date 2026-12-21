using Demo.ViewModels;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

[TestClass]
public class ToolContractTests
{
    private static string Invoke(WorkflowAgentScope scope, string name, params (string Name, object? Value)[] args)
        => WorkflowToolInvoker.Invoke(scope, name, args);

    [TestMethod]
    public void FailedTool_ReturnsStandardEnvelopeAndSpendsBudget()
    {
        var tree = new TreeDefaultViewModel();
        var scope = new WorkflowAgentScope(tree);
        var seen = new System.Collections.Generic.List<AgentToolCallEventArgs>();
        scope.ToolCalled += (_, e) => seen.Add(e);
        scope.SetTools(null, AIFunctionFactory.Create((Func<string>)(() =>
            throw new AgentToolException(AgentToolErrorCodes.InvalidArgument, "bad input")), "FailTool"));

        var result = JObject.Parse(Invoke(scope, "FailTool"));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(AgentToolErrorCodes.InvalidArgument, result["code"]?.Value<string>());
        Assert.AreEqual("bad input", result["message"]?.Value<string>());
        Assert.AreEqual(1, scope.CreateToolkit().CallUsage.WriteCalls, "an executed failure is charged");
        Assert.HasCount(1, seen);
        Assert.AreEqual(AgentToolOutcome.Failed, seen[0].Outcome);
    }

    [TestMethod]
    public void RefusedTool_DoesNotSpendBudgetOrRaiseToolCalled()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree).ConfigureToolEnabled("ListNodes", false);
        var called = 0;
        scope.ToolCalled += (_, _) => called++;

        var tool = (AIFunction)scope.CreateToolkit().CreateAllTools()
            .Single(t => t.Name == "ListNodes");
        var raw = tool.InvokeAsync(new AIFunctionArguments(), CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        var result = JObject.Parse(raw is System.Text.Json.JsonElement element
            ? element.GetString() ?? string.Empty
            : raw?.ToString() ?? string.Empty);

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(AgentToolErrorCodes.PolicyDisabled, result["code"]?.Value<string>());
        Assert.AreEqual(0, scope.CreateToolkit().CallUsage.ToolCalls);
        Assert.AreEqual(0, called);
    }

    [TestMethod]
    public async Task CancelledBeforeBody_ThrowsWithoutSpendingBudget()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());
        var tool = (AIFunction)scope.ProvideTools().Single(t => t.Name == "GetWorkflowSummary");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => tool.InvokeAsync(new AIFunctionArguments(), cts.Token).AsTask());

        Assert.AreEqual(0, scope.CreateToolkit().CallUsage.ToolCalls);
    }

    [TestMethod]
    public void RejectedConnection_UsesTheStandardErrorContract()
    {
        var node = new NodeDefaultViewModel();
        node.GetHelper().CreateSlot(new SlotDefaultViewModel { Channel = SlotChannel.OneBoth });
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        var scope = new WorkflowAgentScope(tree);

        var result = JObject.Parse(Invoke(scope, "ConnectByProperty",
            ("senderNodeIndex", 0), ("senderProperty", "Slots"),
            ("receiverNodeIndex", 0), ("receiverProperty", "Slots")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual(AgentToolErrorCodes.ConnectionRejected, result["code"]?.Value<string>());
        Assert.IsNotNull(result["details"]?["reasons"]);
        Assert.IsNotNull(result["details"]?["hint"]);
    }

    [TestMethod]
    public void LegacySnapshotTools_AreGoneFromTheSurface()
    {
        var names = new WorkflowAgentScope(new TreeDefaultViewModel())
            .ProvideTools()
            .Select(t => t.Name)
            .ToArray();

        CollectionAssert.DoesNotContain(names, "TakeSnapshot");
        CollectionAssert.DoesNotContain(names, "GetChangesSinceSnapshot");
    }
}
