using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Threading;
using VeloxDev.AI;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;

namespace VeloxDev.Extensions.Test.Agent;

[TestClass]
public class AgentObjectToolkitPermissionTests
{
    [AgentContext(AgentLanguages.English, "Permission-aware target")]
    [AgentPermission(AgentPermissions.Observe)]
    internal sealed class PermissionTarget
    {
        [AgentContext(AgentLanguages.English, "Visible value")]
        public int Visible { get; set; } = 1;

        [AgentPermission(AgentPermissions.Modify)]
        [AgentContext(AgentLanguages.English, "Editable value")]
        public int Editable { get; set; } = 2;

        [AgentPermission(AgentPermissions.None)]
        [AgentContext(AgentLanguages.English, "Secret value")]
        public int Secret { get; set; } = 3;
    }

    private static string Invoke(AITool tool, params (string Name, object? Value)[] args)
    {
        var callArgs = new AIFunctionArguments();
        foreach (var (name, value) in args) callArgs[name] = value;
        var result = ((AIFunction)tool).InvokeAsync(callArgs, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        return result?.ToString() ?? string.Empty;
    }

    [TestMethod]
    public void ListProperties_ShowsOnlyMembersAllowedByTheCurrentPermissionSet()
    {
        var toolkit = new AgentObjectToolkit(new PermissionTarget());
        toolkit.PermissionGate.Config.Permissions = AgentPermissions.Observe;
        var list = toolkit.CreateTools().Single(t => t.Name == "ListProperties");

        var observed = JArray.Parse(Invoke(list));
        CollectionAssert.AreEquivalent(new[] { "Visible" }, observed.Select(p => (string)p["name"]!).ToArray());

        toolkit.PermissionGate.Config.Permissions = AgentPermissions.All;
        var all = JArray.Parse(Invoke(list));
        CollectionAssert.AreEquivalent(new[] { "Visible", "Editable" }, all.Select(p => (string)p["name"]!).ToArray());
    }

    [TestMethod]
    public void SetProperty_RequiresTheMemberPermission_AndNoneIsAlwaysAbsent()
    {
        var target = new PermissionTarget();
        var toolkit = new AgentObjectToolkit(target);
        var set = toolkit.CreateTools().Single(t => t.Name == "SetProperty");

        toolkit.PermissionGate.Config.Permissions = AgentPermissions.Observe;
        var denied = JObject.Parse(Invoke(set, ("propertyName", "Editable"), ("jsonValue", "9")));
        Assert.AreEqual("error", denied["status"]?.Value<string>(), denied.ToString());
        Assert.AreEqual(2, target.Editable);

        toolkit.PermissionGate.Config.Permissions = AgentPermissions.All;
        var allowed = JObject.Parse(Invoke(set, ("propertyName", "Editable"), ("jsonValue", "9")));
        Assert.AreEqual("ok", allowed["status"]?.Value<string>(), allowed.ToString());
        Assert.AreEqual(9, target.Editable);

        var hidden = JObject.Parse(Invoke(set, ("propertyName", "Secret"), ("jsonValue", "9")));
        Assert.AreEqual("error", hidden["status"]?.Value<string>(), hidden.ToString());
        Assert.AreEqual(3, target.Secret);
    }

    [TestMethod]
    public void ContextAndSchemaRenderOnlyPermittedMembers()
    {
        var observed = AgentContextCollector.GetDataContext(
            typeof(PermissionTarget), AgentLanguages.English, AgentPermissions.Observe);
        StringAssert.Contains(observed, "Visible");
        Assert.DoesNotContain("Editable", observed);
        Assert.DoesNotContain("Secret", observed);

        var schema = TypeIntrospector.GetTypeSchema(typeof(PermissionTarget), AgentPermissions.Observe);
        StringAssert.Contains(schema, "Visible");
        Assert.DoesNotContain("Editable", schema);
        Assert.DoesNotContain("Secret", schema);
    }
}
