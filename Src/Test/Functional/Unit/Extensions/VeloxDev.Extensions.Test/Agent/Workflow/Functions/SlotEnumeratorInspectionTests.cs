using System.Linq;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// SlotEnumerator introspection: the Agent must be able to see each conditional port's label, value, slot id
/// and channel, and get a selector hint that matches the selector kind instead of assuming enum/bool.
/// </summary>
[TestClass]
public class SlotEnumeratorInspectionTests
{
    private static WorkflowAgentScope ScopeWith(INodeComponent node)
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(node);
        return new WorkflowAgentScope(tree);
    }

    [TestMethod]
    public void ListSlotProperties_ReportsItemsAndNonEnumHint()
    {
        var node = new PythonScriptNodeViewModel();
        var scope = ScopeWith(node);

        var set = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SetEnumSlotCollection",
            ("nodeIndex", 0),
            ("propertyName", "InputSlots"),
            ("selectorTypeOrJson", """{"Ports":[{"Name":"stats"},{"Name":"dist"},{"Name":"anomalies"}]}"""),
            ("nonEnumTypeName", typeof(PythonPortProvider).FullName!),
            ("channel", "OneSource")));
        Assert.AreEqual("ok", set["status"]?.Value<string>(), set.ToString());

        var listed = JArray.Parse(WorkflowToolInvoker.Invoke(scope, "ListSlotProperties", ("nodeIndex", 0)));
        var entry = listed.Single(e => e!["name"]!.Value<string>() == "InputSlots")!;

        StringAssert.Contains(entry["hint"]!.Value<string>(), "nonEnumTypeName",
            "a non-enum provider must get the non-enum selector hint, not the enum/bool one");
        var items = (JArray)entry["items"]!;
        Assert.AreEqual(3, items.Count, "each conditional slot is listed");
        CollectionAssert.AreEqual(
            new[] { "stats", "dist", "anomalies" },
            items.Select(i => i["name"]!.Value<string>()).ToArray());
        CollectionAssert.AreEqual(
            new[] { "stats", "dist", "anomalies" },
            items.Select(i => i["value"]!.Value<string>()).ToArray());
        Assert.IsTrue(items.All(i => !string.IsNullOrEmpty(i["id"]!.Value<string>())), "each item carries its slot id");
        Assert.IsTrue(items.All(i => i["ch"]!.Value<string>() == "OneSource"), "the requested channel is reported");
        Assert.IsTrue(node.InputSlots.Items.All(i => i.Slot.Channel == SlotChannel.OneSource),
            "SetEnumSlotCollection applies the requested channel to every generated slot");
    }

    [TestMethod]
    public void ListSlotProperties_KeepsTheEnumHintForEnumSelectors()
    {
        var node = new TestPortProviderNode();
        var scope = ScopeWith(node);

        var set = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "SetEnumSlotCollection",
            ("nodeIndex", 0),
            ("propertyName", "Modes"),
            ("selectorTypeOrJson", typeof(TestPortKind).FullName!)));
        Assert.AreEqual("ok", set["status"]?.Value<string>(), set.ToString());

        var listed = JArray.Parse(WorkflowToolInvoker.Invoke(scope, "ListSlotProperties", ("nodeIndex", 0)));
        var entry = listed.Single(e => e!["name"]!.Value<string>() == "Modes")!;
        StringAssert.Contains(entry["hint"]!.Value<string>(), "enum/bool");
        Assert.AreEqual(2, ((JArray)entry["items"]!).Count);
    }

    [TestMethod]
    public void GetNodeDetail_ReportsConditionalSlotNameAndValue()
    {
        var node = new PythonScriptNodeViewModel();
        var scope = ScopeWith(node);
        WorkflowToolInvoker.Invoke(scope, "SetEnumSlotCollection",
            ("nodeIndex", 0),
            ("propertyName", "OutputSlots"),
            ("selectorTypeOrJson", """{"Ports":[{"Name":"out"},{"Name":"samples"}]}"""),
            ("nonEnumTypeName", typeof(PythonPortProvider).FullName!));

        var detail = JObject.Parse(WorkflowToolInvoker.Invoke(scope, "GetNodeDetail", ("nodeIndex", 0)));
        var slots = (JArray)detail["slots"]!;
        CollectionAssert.AreEqual(
            new[] { "out", "samples" },
            slots.Select(s => s["name"]?.Value<string>()).Where(n => n is not null).ToArray());
        CollectionAssert.AreEqual(
            new[] { "out", "samples" },
            slots.Select(s => s["value"]?.Value<string>()).Where(v => v is not null).ToArray());
    }
}
