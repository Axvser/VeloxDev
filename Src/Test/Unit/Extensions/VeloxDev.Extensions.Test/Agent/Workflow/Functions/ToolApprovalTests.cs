using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Covers the human gate on mutating tool calls: an Ask rule puts a matching call to the host's confirmation
/// handler, a query passes untouched, and with no handler the call is denied.
/// </summary>
[TestClass]
public class ToolApprovalTests
{
    /// <summary>
    /// Invokes a workflow tool through its public registration path — the same route an AI host uses — so the
    /// test exercises the wrapper's gate rather than calling a tool body directly.
    /// </summary>
    private static string InvokeTool(WorkflowAgentScope scope, string toolName, params (string Name, object? Value)[] args)
    {
        var tool = scope.ProvideTools()
            .FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.OrdinalIgnoreCase)) as AIFunction
            ?? throw new InvalidOperationException($"Tool '{toolName}' was not registered.");

        var aiArgs = new AIFunctionArguments();
        foreach (var (name, value) in args)
            if (value is not null)
                aiArgs[name] = value;

        var result = tool.InvokeAsync(aiArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result switch
        {
            string s => s,
            JsonElement je => je.GetString() ?? string.Empty,
            _ => result?.ToString() ?? string.Empty,
        };
    }

    /// <summary>
    /// A tree with exactly one mounted node — the smallest thing DeleteNode can act on. <paramref name="approval"/>
    /// has no default on purpose: the first version of this file defaulted it to <c>true</c>, which silently
    /// turned the "gate is off" test into a second denial test.
    /// </summary>
    private static (TreeDefaultViewModel Tree, WorkflowAgentScope Scope) OneNodeScope(
        bool approval, Func<AgentConfirmationEventArgs, Task>? confirm = null)
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        var scope = new WorkflowAgentScope(tree);
        if (approval) scope.ConfigurePermissionRule(PermissionDecision.Ask, "permission:Modify");
        if (confirm is not null) scope.SetConfirmationHandler(confirm);
        return (tree, scope);
    }

    /// <summary>Off is the default, so a host that never asks for the gate keeps today's behaviour.</summary>
    [TestMethod]
    public void WithoutTheGate_AMutationRunsWithoutAskingAnybody()
    {
        var asked = 0;
        var (tree, scope) = OneNodeScope(approval: false, confirm: e =>
        {
            asked++;
            e.Result = AgentConfirmationResult.AllowOnce;
            return Task.CompletedTask;
        });

        var result = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));

        Assert.AreEqual("ok", JObject.Parse(result)["status"]?.Value<string>());
        Assert.HasCount(0, tree.Nodes, "the deletion was supposed to happen");
        Assert.AreEqual(0, asked, "the gate is off, so nobody may be asked");
    }

    /// <summary>An approval is asked, answered yes, and the call then runs.</summary>
    [TestMethod]
    public void WithTheGate_AnApprovedMutationRuns()
    {
        AgentConfirmationEventArgs? asked = null;
        var (tree, scope) = OneNodeScope(approval: true, confirm: e =>
        {
            asked = e;
            e.Result = AgentConfirmationResult.AllowOnce;
            return Task.CompletedTask;
        });

        var result = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));

        Assert.AreEqual("ok", JObject.Parse(result)["status"]?.Value<string>());
        Assert.HasCount(0, tree.Nodes, "an approved call must actually run");
        Assert.IsNotNull(asked, "the host has to be asked before a mutation runs");
        Assert.AreEqual("DeleteNode", asked.OperationKey, "the key is the tool name, which is what a host allows for the session");
    }

    /// <summary>
    /// The point of the gate: a denial stops the call before its body, which is what a model that never calls
    /// RequestConfirmation cannot get around.
    /// </summary>
    [TestMethod]
    public void WithTheGate_ADeniedMutationNeverRunsAndSaysSo()
    {
        var (tree, scope) = OneNodeScope(approval: true, confirm: e =>
        {
            e.Result = AgentConfirmationResult.Deny;
            return Task.CompletedTask;
        });

        var result = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));

        Assert.AreEqual("error", JObject.Parse(result)["status"]?.Value<string>());
        StringAssert.Contains(result, "not approved");
        Assert.HasCount(1, tree.Nodes, "a denied call must leave the graph exactly as it was");
    }

    /// <summary>Read-only queries are not put to the user: approving a read would be noise.</summary>
    [TestMethod]
    public void WithTheGate_AQueryIsNotPutToTheHost()
    {
        var asked = 0;
        var (tree, scope) = OneNodeScope(approval: true, confirm: e =>
        {
            asked++;
            e.Result = AgentConfirmationResult.AllowOnce;
            return Task.CompletedTask;
        });

        var result = InvokeTool(scope, "GetWorkflowSummary");

        Assert.AreEqual(0, asked, "a query has nothing to approve");
        // The summary carries no status field, so the effect is the assertion: the tool ran and saw the tree.
        Assert.AreEqual(1, JObject.Parse(result)["nodeCount"]?.Value<int>());
        Assert.HasCount(1, tree.Nodes);
    }

    /// <summary>
    /// Nobody to ask means no. The gate is closed by default for the same reason a confirmation dialog
    /// defaults to Deny: an unanswered prompt must never read as permission.
    /// </summary>
    [TestMethod]
    public void WithTheGateAndNoHandler_TheMutationIsDenied()
    {
        var (tree, scope) = OneNodeScope(approval: true);

        var result = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));

        Assert.AreEqual("error", JObject.Parse(result)["status"]?.Value<string>());
        Assert.HasCount(1, tree.Nodes, "an unanswerable prompt denies");
    }

    [TestMethod]
    public void ARuleDecidesBeforeThePermissionGroups()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var asked = 0;
        var scope = new WorkflowAgentScope(tree)
            .ConfigurePermissions(AgentPermissions.Observe)
            .ConfigurePermissionRule(PermissionDecision.Ask, "permission:Modify")
            .ConfigurePermissionRule(PermissionDecision.Allow, "Gated*")
            .SetConfirmationHandler(args =>
            {
                asked++;
                args.Result = AgentConfirmationResult.AllowOnce;
                return Task.CompletedTask;
            });

        var askedResult = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));
        Assert.AreEqual("ok", JObject.Parse(askedResult)["status"]?.Value<string>(), askedResult);
        Assert.AreEqual(1, asked, "a matching Ask rule prompts even when Modify is not granted");
        Assert.HasCount(0, tree.Nodes, "the rule decision runs the tool regardless of the missing group bit");
    }

    [TestMethod]
    public void AllowRule_OverridesADisabledGroup_AndDenyRuleOverridesEnabledGroups()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree)
            .ConfigurePermissions(AgentPermissions.Observe)
            .ConfigurePermissionRule(PermissionDecision.Allow, "DeleteNode");

        var allowed = InvokeTool(scope, "DeleteNode", ("nodeIndex", 0));
        Assert.AreEqual("ok", JObject.Parse(allowed)["status"]?.Value<string>(), allowed);
        Assert.HasCount(0, tree.Nodes);

        var deniedScope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .ConfigurePermissions(AgentPermissions.All)
            .ConfigurePermissionRule(PermissionDecision.Deny, "ListNodes");
        var denied = InvokeTool(deniedScope, "ListNodes");

        Assert.AreEqual("error", JObject.Parse(denied)["status"]?.Value<string>(), denied);
    }

    [TestMethod]
    public void WithoutInteractPermission_InteractionToolsAreDeniedWithoutPrompting()
    {
        var tree = new TreeDefaultViewModel();
        var confirmations = 0;
        var selections = 0;
        var scope = new WorkflowAgentScope(tree)
            .ConfigurePermissions(AgentPermissions.Observe | AgentPermissions.Modify | AgentPermissions.Execute | AgentPermissions.Configure)
            .SetConfirmationHandler(args =>
            {
                confirmations++;
                args.Result = AgentConfirmationResult.AllowOnce;
                return Task.CompletedTask;
            })
            .SetSelectionHandler(args =>
            {
                selections++;
                return Task.CompletedTask;
            });

        var confirmation = JObject.Parse(InvokeTool(scope, "RequestConfirmation",
            ("operationKey", "probe"), ("description", "Probe.")));
        var selection = JObject.Parse(InvokeTool(scope, "RequestSelection",
            ("prompt", "Pick one."), ("optionsJson", "[\"A\"]"), ("freeTextPrompt", "Other")));

        Assert.AreEqual("error", confirmation["status"]?.Value<string>(), confirmation.ToString());
        Assert.AreEqual("error", selection["status"]?.Value<string>(), selection.ToString());
        Assert.AreEqual(0, confirmations);
        Assert.AreEqual(0, selections);
    }
}
