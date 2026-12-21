using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Skills;

namespace VeloxDev.Extensions.Test.Agent.Safety;

/// <summary>Every VeloxDev AI surface, including standalone ones, obeys a permission gate.</summary>
[TestClass]
public class StandalonePermissionGateTests
{
    private static string Invoke(AITool tool, params (string Name, object? Value)[] args)
    {
        var callArgs = new AIFunctionArguments();
        foreach (var (name, value) in args) callArgs[name] = value;
        var result = ((AIFunction)tool).InvokeAsync(callArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result?.ToString() ?? string.Empty;
    }

    [TestMethod]
    public void AgentObjectToolkit_DeniesAMissingPermission()
    {
        var toolkit = new AgentObjectToolkit(new AgentObjectToolkitTests.Probe());
        toolkit.PermissionGate.Config.Permissions = AgentPermissions.Observe;
        var set = toolkit.CreateTools().Single(t => t.Name == "SetProperty");

        var result = JObject.Parse(Invoke(set, ("propertyName", "Calls"), ("jsonValue", "1")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual("not_allowed", result["code"]?.Value<string>());
    }

    [TestMethod]
    public void StandaloneSkillProvider_DeniesAMissingPermission()
    {
        var skills = new SkillScope().SetSource(new TestSkillSource());
        skills.Refresh();
        skills.PermissionGate.Config.Permissions = AgentPermissions.Observe;
        var provider = new SkillAgentContextProvider(skills);
        var context = provider.BuildContext();
        var unload = context.Tools!.Single(t => t.Name == "UnloadSkill");

        var result = JObject.Parse(Invoke(unload, ("skillName", "compiler-usage")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual("not_allowed", result["code"]?.Value<string>());
    }
}
