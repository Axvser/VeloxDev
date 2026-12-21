using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Safety;

/// <summary>
/// The new composable permission model: bits combine, Observe is optional, None hides a tool, rules refine
/// the result, and the gate reads the policy per call.
/// </summary>
[TestClass]
public class AgentPermissionPolicyTests
{
    private static ToolInvocation Call(string name, AgentPermissions required, string source = "workflow")
        => new(new AgentToolDescriptor
        {
            Name = name,
            Source = new AgentToolSource(source switch
            {
                "custom" => AgentToolSourceKind.Custom,
                "skill" => AgentToolSourceKind.Skill,
                "subagent" => AgentToolSourceKind.SubAgent,
                "mcp:management" => AgentToolSourceKind.McpManagement,
                _ when source.StartsWith("mcp:", StringComparison.Ordinal) => AgentToolSourceKind.McpServer,
                _ => AgentToolSourceKind.Workflow,
            }, source.StartsWith("mcp:", StringComparison.Ordinal) && source != "mcp:management" ? source[4..] : null),
            RequiredPermissions = required,
        }, new Dictionary<string, object?>());

    private static JObject Invoke(WorkflowAgentScope scope, string name, params (string Name, object? Value)[] args)
    {
        var tool = scope.ProvideTools()
            .FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) as AIFunction
            ?? throw new InvalidOperationException($"Tool '{name}' was not registered.");
        var arguments = new AIFunctionArguments();
        foreach (var (key, value) in args)
            if (value is not null) arguments[key] = value;
        var result = tool.InvokeAsync(arguments, System.Threading.CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return JObject.Parse(result switch
        {
            string s => s,
            System.Text.Json.JsonElement je => je.GetString() ?? "{}",
            _ => result?.ToString() ?? "{}",
        });
    }

    [TestMethod]
    public void Permissions_AreComposableFlags_AndObserveIsOptional()
    {
        var policy = AgentPermissionPolicy.For(AgentPermissions.Modify | AgentPermissions.Execute);

        Assert.AreEqual(PermissionDecision.Allow, policy.Evaluate(Call("CreateNode", AgentPermissions.Modify)));
        Assert.AreEqual(PermissionDecision.Allow, policy.Evaluate(Call("ExecuteNode", AgentPermissions.Execute)));
        Assert.AreEqual(PermissionDecision.Deny, policy.Evaluate(Call("ListNodes", AgentPermissions.Observe)),
            "Observe is optional and must be granted explicitly");

        var withObserve = policy.Grant(AgentPermissions.Observe);
        Assert.AreEqual(PermissionDecision.Allow, withObserve.Evaluate(Call("ListNodes", AgentPermissions.Observe)));
        Assert.AreEqual(PermissionDecision.Deny, withObserve.Revoke(AgentPermissions.Observe)
            .Evaluate(Call("ListNodes", AgentPermissions.Observe)));
    }

    [TestMethod]
    public void HiddenRequirement_IsDeniedAndNeverExposed()
    {
        var policy = AgentPermissionPolicy.For(AgentPermissions.All);
        Assert.AreEqual(PermissionDecision.Deny, policy.Evaluate(Call("Hidden", AgentPermissions.None)));

        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());
        var registry = new AgentToolRegistry(
        [
            new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = "HiddenTool",
                    Source = new AgentToolSource(AgentToolSourceKind.Workflow),
                    RequiredPermissions = AgentPermissions.None,
                },
                AIFunctionFactory.Create(() => "secret", "HiddenTool")),
            new AgentToolRegistration(
                new AgentToolDescriptor
                {
                    Name = "VisibleTool",
                    Source = new AgentToolSource(AgentToolSourceKind.Workflow),
                    RequiredPermissions = AgentPermissions.Observe,
                },
                AIFunctionFactory.Create(() => "ok", "VisibleTool")),
        ]);
        var names = registry.SelectTools(WorkflowToolCategory.All, _ => true, new ToolPipeline(), null)
            .Select(t => t.Name).ToArray();
        CollectionAssert.DoesNotContain(names, "HiddenTool");
        CollectionAssert.Contains(names, "VisibleTool");
    }

    [TestMethod]
    public void DenyRuleBeatsAllowAndHoldsForEveryPermissionSet()
    {
        var policy = AgentPermissionPolicy.For(AgentPermissions.All)
            .SetRule(new AgentPermissionRule(PermissionDecision.Allow, "DeleteNode"))
            .SetRule(new AgentPermissionRule(PermissionDecision.Deny, "DeleteNode"));

        Assert.AreEqual(PermissionDecision.Deny, policy.Evaluate(Call("DeleteNode", AgentPermissions.Modify)));
    }

    [TestMethod]
    public void PermissionAndSourceRules_SelectByGroupAndOrigin()
    {
        var policy = AgentPermissionPolicy.For(AgentPermissions.All)
            .SetRule(new AgentPermissionRule(PermissionDecision.Ask, "permission:Configure"))
            .SetRule(new AgentPermissionRule(PermissionDecision.Deny, "source:mcp:filesystem"));

        Assert.AreEqual(PermissionDecision.Ask, policy.Evaluate(Call("AddMcpServer", AgentPermissions.Configure)));
        Assert.AreEqual(PermissionDecision.Deny,
            policy.Evaluate(Call("read_file", AgentPermissions.Execute, "mcp:filesystem")));
        Assert.AreEqual(PermissionDecision.Allow,
            policy.Evaluate(Call("read_file", AgentPermissions.Execute, "mcp:other")));
    }

    [TestMethod]
    public void JudgeIsConsultedAfterPermissionAndAFailureDenies()
    {
        var asked = 0;
        var policy = AgentPermissionPolicy.For(AgentPermissions.All).SetJudge(call =>
        {
            asked++;
            return call.Name == "RunCompiledWorkflow" ? PermissionDecision.Deny : PermissionDecision.Allow;
        });
        Assert.AreEqual(PermissionDecision.Deny, policy.Evaluate(Call("RunCompiledWorkflow", AgentPermissions.Execute)));
        Assert.AreEqual(PermissionDecision.Allow, policy.Evaluate(Call("MoveNode", AgentPermissions.Modify)));
        Assert.AreEqual(2, asked);

        var broken = AgentPermissionPolicy.For(AgentPermissions.All).SetJudge(_ => throw new InvalidOperationException());
        Assert.AreEqual(PermissionDecision.Deny, broken.Evaluate(Call("MoveNode", AgentPermissions.Modify)));
    }

    [TestMethod]
    public void MissingPermission_RefusesAtTheGate_AndNamesThePermission()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .ConfigurePermissions(AgentPermissions.Observe);

        var refused = Invoke(scope, "CreateNode",
            ("fullTypeName", typeof(NodeDefaultViewModel).FullName!), ("x", 0d), ("y", 0d));

        Assert.AreEqual("error", refused["status"]?.Value<string>(), refused.ToString());
        StringAssert.Contains(refused["message"]!.Value<string>()!, "Modify");
        Assert.IsEmpty(scope.Tree.Nodes);
    }

    [TestMethod]
    public void PermissionsSwitchMidSession_GovernsTheVeryNextCall()
    {
        var tree = new TreeDefaultViewModel();
        var scope = new WorkflowAgentScope(tree);
        var create = new (string, object?)[]
        {
            ("fullTypeName", typeof(NodeDefaultViewModel).FullName!), ("x", 0d), ("y", 0d),
        };

        Assert.AreEqual("ok", Invoke(scope, "CreateNode", create)["status"]?.Value<string>());
        scope.ConfigurePermissions(AgentPermissions.Observe);
        Assert.AreEqual("error", Invoke(scope, "CreateNode", create)["status"]?.Value<string>());
        scope.ConfigurePermissions(AgentPermissions.All);
        Assert.AreEqual("ok", Invoke(scope, "CreateNode", create)["status"]?.Value<string>());
    }

    [TestMethod]
    public void ConfigMutation_UpdatesTheEffectivePermissions()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel());

        scope.Config.Permissions = AgentPermissions.Observe;

        Assert.AreEqual(AgentPermissions.Observe, scope.Permissions);
        Assert.AreEqual(AgentPermissions.Observe, scope.GrantedPermissions);
    }

    [TestMethod]
    public async Task RestrictAndRestorePermissions_AreGenericAndConfirmed()
    {
        var asked = new List<string>();
        var tree = new TreeDefaultViewModel();
        var scope = new WorkflowAgentScope(tree)
            .ConfigurePermissions(AgentPermissions.All)
            .SetConfirmationHandler(args =>
            {
                asked.Add(args.OperationKey);
                args.Result = AgentConfirmationResult.AllowOnce;
                return Task.CompletedTask;
            });

        var got = Invoke(scope, "GetPermissions");
        Assert.AreEqual("ok", got["status"]?.Value<string>(), got.ToString());

        var entered = await Task.FromResult(Invoke(scope, "RestrictPermissions", ("permissions", "Observe, Configure")));
        Assert.AreEqual("ok", entered["status"]?.Value<string>(), entered.ToString());
        Assert.IsTrue(scope.IsPermissionRestricted);
        Assert.AreEqual(AgentPermissions.Observe | AgentPermissions.Configure, scope.Permissions);
        CollectionAssert.Contains(asked, "permissions:restrict");

        Assert.AreEqual("error", Invoke(scope, "CreateNode",
            ("fullTypeName", typeof(NodeDefaultViewModel).FullName!), ("x", 0d), ("y", 0d))["status"]?.Value<string>());
        Assert.IsEmpty(tree.Nodes);

        var exited = Invoke(scope, "RestorePermissions");
        Assert.AreEqual("ok", exited["status"]?.Value<string>(), exited.ToString());
        Assert.IsFalse(scope.IsPermissionRestricted);
        Assert.AreEqual(AgentPermissions.All, scope.Permissions);
        CollectionAssert.Contains(asked, "permissions:restore");
    }
}
