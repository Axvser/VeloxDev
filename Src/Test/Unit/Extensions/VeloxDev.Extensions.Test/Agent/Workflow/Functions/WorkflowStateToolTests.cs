using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Demo.ViewModels;
using Newtonsoft.Json.Linq;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// The versioned compact state surface: a full columnar snapshot on the first call, deltas against a version the
/// tracker itself issued, and a full answer whenever that baseline cannot be trusted.
/// </summary>
[TestClass]
public class WorkflowStateToolTests
{
    private const int IdColumn = 0;
    private const int TypeColumn = 1;
    private const int TitleColumn = 2;
    private const int XColumn = 3;
    private const int PropsColumn = 9;

    private static WorkflowAgentScope PythonScope(string script, out PythonScriptNodeViewModel node)
    {
        var tree = new TreeDefaultViewModel();
        node = new PythonScriptNodeViewModel { Title = "Parse", Script = script };
        tree.GetHelper().CreateNode(node);
        return new WorkflowAgentScope(tree);
    }

    private static string Invoke(WorkflowAgentScope scope, string toolName, params (string Name, object? Value)[] args)
        => WorkflowToolInvoker.Invoke(scope, toolName, args);

    private static string IdOf(object component) => ((IRuntimeIdentifiable)component).RuntimeId;

    [TestMethod]
    public void FirstRead_ReturnsAFullCompactSnapshotKeyedByRuntimeId()
    {
        var scope = PythonScope("print(1)", out var node);

        var json = JObject.Parse(Invoke(scope, "GetWorkflowState"));

        Assert.AreEqual("full", json["status"]?.Value<string>());
        Assert.AreEqual(true, json["full"]?.Value<bool>());
        Assert.AreEqual("initial", json["reason"]?.Value<string>());
        Assert.IsTrue(json["version"]?.Value<long>() > 0);

        var columns = ((JArray)json["nodeCols"]!).Select(value => value.Value<string>()).ToArray();
        CollectionAssert.Contains(columns, "id");
        CollectionAssert.Contains(columns, "props");

        var nodes = (JArray)json["nodes"]!;
        Assert.HasCount(1, nodes);

        var row = (JArray)nodes[0];
        Assert.AreEqual(IdOf(node), row[IdColumn]?.Value<string>(), "identity is the runtime ID, not the index");
        Assert.AreEqual("PythonScriptNodeViewModel", row[TypeColumn]?.Value<string>());
        Assert.AreEqual("Parse", row[TitleColumn]?.Value<string>());
        Assert.AreEqual("print(1)", ((JObject)row[PropsColumn]!)["Script"]?.Value<string>());
    }

    [TestMethod]
    public void TheIssuedVersion_ReturnsAddedRemovedAndModifiedNodes()
    {
        var tree = new TreeDefaultViewModel();
        var first = new NodeDefaultViewModel();
        var second = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(first);
        tree.GetHelper().CreateNode(second);
        var scope = new WorkflowAgentScope(tree);

        var baseline = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var version = baseline["version"]!.Value<long>();

        var third = new NodeDefaultViewModel();
        tree.GetHelper().CreateNode(third);
        first.SetAnchorCommand.Execute(new Anchor(99, 88, 0));
        Invoke(scope, "DeleteNode", ("nodeIndex", 1));

        var delta = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version)));

        Assert.AreEqual("diff", delta["status"]?.Value<string>());
        Assert.AreEqual(false, delta["full"]?.Value<bool>());
        Assert.AreEqual(version, delta["baseVersion"]?.Value<long>());
        Assert.IsTrue(delta["version"]!.Value<long>() > version, "each answer advances the server-owned version");

        var added = (JArray)delta["addedNodes"]!;
        Assert.HasCount(1, added);
        Assert.AreEqual(IdOf(third), ((JArray)added[0])[IdColumn]?.Value<string>());

        var removed = (JArray)delta["removedNodes"]!;
        Assert.HasCount(1, removed);
        Assert.AreEqual(IdOf(second), ((JObject)removed[0])["id"]?.Value<string>());

        var modified = (JArray)delta["modifiedNodes"]!;
        Assert.HasCount(1, modified);
        var change = (JObject)modified[0];
        Assert.AreEqual(IdOf(first), change["id"]?.Value<string>());
        Assert.IsNotNull(((JObject)change["fields"]!)["x"], "moving the node is a field change");

        // 增量返回的 version 就是下一个基线：再改一次应对着它算，而不是对着第一份全量。
        first.SetAnchorCommand.Execute(new Anchor(7, 6, 0));
        var next = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", delta["version"]!.Value<long>())));
        Assert.AreEqual("diff", next["status"]?.Value<string>());
        Assert.IsTrue(next["version"]!.Value<long>() > delta["version"]!.Value<long>());
    }

    [TestMethod]
    public void TheIssuedVersion_ReturnsAddedAndRemovedLinks()
    {
        var (tree, scope, links) = LinkedChain(out var firstLink);

        var baseline = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var version = baseline["version"]!.Value<long>();

        var addedLink = links.CreateSecond();
        var added = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version)));

        Assert.AreEqual("diff", added["status"]?.Value<string>());
        var addedLinks = (JArray)added["addedLinks"]!;
        Assert.HasCount(1, addedLinks);
        Assert.AreEqual(IdOf(addedLink), ((JArray)addedLinks[0])[0]?.Value<string>());
        Assert.AreEqual(IdOf(addedLink.Sender!), ((JArray)addedLinks[0])[1]?.Value<string>());
        Assert.AreEqual(IdOf(addedLink.Receiver!), ((JArray)addedLinks[0])[2]?.Value<string>());

        tree.Links.Remove(firstLink);
        var removed = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", added["version"]!.Value<long>())));

        var removedLinks = (JArray)removed["removedLinks"]!;
        Assert.HasCount(1, removedLinks);
        Assert.AreEqual(IdOf(firstLink), ((JObject)removedLinks[0])["id"]?.Value<string>());
    }

    [TestMethod]
    public void AStaleOrNeverIssuedVersion_ReturnsAFullSnapshotWithAReason()
    {
        var scope = PythonScope("print(1)", out _);
        var baseline = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var version = baseline["version"]!.Value<long>();

        var stale = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version - 1)));
        Assert.AreEqual("full", stale["status"]?.Value<string>());
        Assert.AreEqual("stale", stale["reason"]?.Value<string>());

        var unknown = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version + 100)));
        Assert.AreEqual("full", unknown["status"]?.Value<string>());
        Assert.AreEqual("unknown", unknown["reason"]?.Value<string>());

        // 这个 tracker 还没发过任何版本，任何数字都不能当基线。
        var fresh = new WorkflowStateTracker(scope.Tree);
        var noBaseline = JObject.Parse(fresh.GetWorkflowState(sinceVersion: 7));
        Assert.AreEqual("full", noBaseline["status"]?.Value<string>());
        Assert.AreEqual("unknown", noBaseline["reason"]?.Value<string>());
    }

    [TestMethod]
    public void AVersionFromAnotherTracker_ReturnsAFullSnapshot()
    {
        var first = PythonScope("print(1)", out _);
        var baseline = JObject.Parse(Invoke(first, "GetWorkflowState"));

        var secondTree = new TreeDefaultViewModel();
        secondTree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var second = new WorkflowAgentScope(secondTree);

        var answer = JObject.Parse(Invoke(second, "GetWorkflowState",
            ("sinceVersion", baseline["version"]!.Value<long>())));

        Assert.AreEqual("full", answer["status"]?.Value<string>(),
            "a version the second tracker never issued is not a baseline it may diff against");
    }

    [TestMethod]
    public void VersionsAreProcessUniqueAcrossTrackers()
    {
        var first = PythonScope("print(1)", out _);
        var firstVersion = JObject.Parse(Invoke(first, "GetWorkflowState"))["version"]!.Value<long>();

        var secondTree = new TreeDefaultViewModel();
        secondTree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var second = new WorkflowAgentScope(secondTree);
        var secondVersion = JObject.Parse(Invoke(second, "GetWorkflowState"))["version"]!.Value<long>();

        Assert.AreNotEqual(firstVersion, secondVersion,
            "two trackers must not issue the same version number");

        var cross = JObject.Parse(Invoke(second, "GetWorkflowState", ("sinceVersion", firstVersion)));
        Assert.AreEqual("full", cross["status"]?.Value<string>(),
            "a version issued by another tracker is never a baseline this tracker may diff against");
    }

    [TestMethod]
    public void LargeValues_BecomeLengthAndHash_AndNeverAppearInFull()
    {
        var script = new string('x', 4000) + "SECRET_MARKER";
        var scope = PythonScope(script, out _);

        var answer = Invoke(scope, "GetWorkflowState");
        var json = JObject.Parse(answer);
        var props = (JObject)((JArray)json["nodes"]!)[0][PropsColumn]!;

        var value = (JObject)props["Script"]!;
        Assert.AreEqual(script.Length, value["length"]?.Value<int>());
        StringAssert.Matches(value["hash"]?.Value<string>() ?? string.Empty, new Regex("^[0-9a-f]{16}$"));
        Assert.IsFalse(answer.Contains("SECRET_MARKER"), "a large script must never be dumped whole");
        Assert.IsFalse(answer.Contains(new string('x', 300)), "not even a long preview of it");
    }

    [TestMethod]
    public void SmallValues_AreIncludedAndLargeOnesAreCappedByMaxValueChars()
    {
        var scope = PythonScope("abc", out _);

        var small = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var smallProps = (JObject)((JArray)small["nodes"]!)[0][PropsColumn]!;
        Assert.AreEqual("abc", smallProps["Script"]?.Value<string>());

        var capped = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxValueChars", 2)));
        var cappedProps = (JObject)((JArray)capped["nodes"]!)[0][PropsColumn]!;
        Assert.AreEqual(JTokenType.Object, cappedProps["Script"]!.Type);
        Assert.AreEqual(3, cappedProps["Script"]!["length"]?.Value<int>());

        var uncapped = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxValueChars", 0)));
        var uncappedProps = (JObject)((JArray)uncapped["nodes"]!)[0][PropsColumn]!;
        Assert.AreEqual("abc", uncappedProps["Script"]?.Value<string>(), "0 means no cap");
    }

    [TestMethod]
    public void AModifiedLargeValue_IsDetectedByFingerprintOnly()
    {
        var scope = PythonScope(new string('a', 1000), out var node);

        var baseline = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var version = baseline["version"]!.Value<long>();

        node.Script = new string('a', 999) + "b";
        var delta = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version)));

        var modified = (JArray)delta["modifiedNodes"]!;
        Assert.HasCount(1, modified, "a change inside a large value must still be reported");
        var script = (JObject)((JObject)modified[0]["fields"]!)["Script"]!;
        Assert.AreEqual(JTokenType.Object, script["from"]!.Type, "from is a fingerprint, never the old value");
        Assert.AreEqual(1000, script["from"]!["length"]?.Value<int>());
        Assert.AreEqual(1000, script["to"]!["length"]?.Value<int>());
    }

    [TestMethod]
    public void TheLegacySnapshotTools_KeepTheirShape()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree);

        var take = JObject.Parse(Invoke(scope, "TakeSnapshot"));
        Assert.AreEqual("ok", take["status"]?.Value<string>());
        Assert.IsTrue(take["version"]?.Value<long>() > 0);
        Assert.AreEqual(1, take["nodeCount"]?.Value<int>());

        var changes = JObject.Parse(Invoke(scope, "GetChangesSinceSnapshot"));
        Assert.AreEqual("diff", changes["status"]?.Value<string>());
        Assert.IsNotNull(changes["changes"]);

        var fresh = new WorkflowAgentScope(tree);
        var noBaseline = JObject.Parse(Invoke(fresh, "GetChangesSinceSnapshot"));
        Assert.AreEqual("full", noBaseline["status"]?.Value<string>());
        Assert.IsNotNull(noBaseline["state"]);
    }

    [TestMethod]
    public void TheStateTool_IsChargedToTheReadBudget()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree).WithMaxReadToolCalls(1);

        Assert.AreEqual("full", JObject.Parse(Invoke(scope, "GetWorkflowState"))["status"]?.Value<string>(),
            "the first read is inside the budget");

        var refused = JObject.Parse(Invoke(scope, "ListNodes"));
        Assert.AreEqual("error", refused["status"]?.Value<string>());
        StringAssert.Contains(refused["message"]?.Value<string>() ?? string.Empty, "Query tool call limit",
            "a second read must be refused by the read cap — that only happens if GetWorkflowState spent a read call");
    }

    /// <summary>
    /// Reports what the compact surface costs next to the existing reads on a 30-node graph. The assertion is
    /// directional only; the printed numbers are the measurement.
    /// </summary>
    [TestMethod]
    public void Measurement_CompactStateVersusTheExistingReads()
    {
        var tree = new TreeDefaultViewModel();
        var script = string.Concat(Enumerable.Repeat("print('payload')\n", 60));
        for (var i = 0; i < 30; i++)
            tree.GetHelper().CreateNode(new PythonScriptNodeViewModel { Title = $"Node {i}", Script = script });

        var scope = new WorkflowAgentScope(tree).WithMaxToolResultChars(0);

        var listNodes = Invoke(scope, "ListNodes");
        var takeSnapshotTool = Invoke(scope, "TakeSnapshot");

        var tracker = new WorkflowStateTracker(tree);
        var oldFullSnapshot = tracker.TakeSnapshot();

        var compact = Invoke(scope, "GetWorkflowState");
        var version = JObject.Parse(compact)["version"]!.Value<long>();

        ((PythonScriptNodeViewModel)tree.Nodes[0]).Script += "\nprint('edited')";
        var delta = Invoke(scope, "GetWorkflowState", ("sinceVersion", version));

        Console.WriteLine($"[measure] nodes=30 ListNodes={listNodes.Length} chars");
        Console.WriteLine($"[measure] TakeSnapshot(tool summary)={takeSnapshotTool.Length} chars");
        Console.WriteLine($"[measure] TakeSnapshot(full graph the old diff stores)={oldFullSnapshot.Length} chars");
        Console.WriteLine($"[measure] GetWorkflowState(full, maxValueChars=256)={compact.Length} chars");
        Console.WriteLine($"[measure] GetWorkflowState(delta after one edit)={delta.Length} chars");

        Assert.IsTrue(compact.Length < listNodes.Length,
            "the compact snapshot must be smaller than ListNodes when nodes carry script-sized properties");
        Assert.IsTrue(compact.Length < oldFullSnapshot.Length,
            "and smaller than the full snapshot the legacy diff path keeps");
        Assert.IsTrue(delta.Length < compact.Length,
            "a delta after one edit must be much smaller than a full snapshot");
    }

    [TestMethod]
    public void PagingTheNodes_ReconstructsEveryIdAndType()
    {
        var tree = new TreeDefaultViewModel();
        var nodes = new INodeComponent[3];
        for (var i = 0; i < nodes.Length; i++)
        {
            nodes[i] = new NodeDefaultViewModel();
            tree.GetHelper().CreateNode(nodes[i]);
        }
        var scope = new WorkflowAgentScope(tree);

        var first = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxNodes", 2), ("nodeOffset", 0)));
        Assert.AreEqual("full", first["status"]?.Value<string>());
        Assert.AreEqual(false, first["resumable"]?.Value<bool>(), "a page is not a baseline");
        Assert.AreEqual(JTokenType.Null, first["version"]!.Type, "a page issues no version");
        Assert.AreEqual(3, first["totalNodes"]?.Value<int>());
        Assert.AreEqual(2, first["returnedNodes"]?.Value<int>());
        Assert.AreEqual(0, first["nodeOffset"]?.Value<int>());
        Assert.AreEqual(2, first["nextNodeOffset"]?.Value<int>());
        Assert.AreEqual(true, first["truncated"]?.Value<bool>());

        var second = JObject.Parse(Invoke(scope, "GetWorkflowState",
            ("maxNodes", 2), ("nodeOffset", first["nextNodeOffset"]!.Value<int>())));
        Assert.AreEqual(1, second["returnedNodes"]?.Value<int>());
        Assert.AreEqual(JTokenType.Null, second["nextNodeOffset"]!.Type);
        Assert.AreEqual(false, second["truncated"]?.Value<bool>());

        var ids = ((JArray)first["nodes"]!).Concat((JArray)second["nodes"]!)
            .Select(row => ((JArray)row)[IdColumn]?.Value<string>())
            .ToArray();
        CollectionAssert.AreEqual(nodes.Select(IdOf).ToArray(), ids);
        Assert.IsTrue(((JArray)second["nodes"]!).All(row =>
                ((JArray)row)[TypeColumn]?.Value<string>() == "NodeDefaultViewModel"),
            "each page keeps the type column");
    }

    [TestMethod]
    public void PagingTheNodes_KeepsOnlyLinksWhoseEndpointsAreInThePage()
    {
        var (_, scope, chain) = LinkedChain(out var firstLink);
        var secondLink = chain.CreateSecond();

        var firstPage = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxNodes", 2), ("nodeOffset", 0)));
        var firstLinks = (JArray)firstPage["links"]!;
        Assert.HasCount(1, firstLinks, "only 0→1 has both endpoints inside the first two nodes");
        Assert.AreEqual(IdOf(firstLink), ((JArray)firstLinks[0])[0]?.Value<string>());
        Assert.AreEqual(2, firstPage["totalLinks"]?.Value<int>());
        Assert.AreEqual(1, firstPage["returnedLinks"]?.Value<int>());
        Assert.AreEqual(1, firstPage["linksOmitted"]?.Value<int>());
        Assert.AreEqual(true, firstPage["linksTruncated"]?.Value<bool>());

        var secondPage = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxNodes", 2), ("nodeOffset", 1)));
        var secondLinks = (JArray)secondPage["links"]!;
        Assert.HasCount(1, secondLinks, "only 1→2 has both endpoints inside the second page");
        Assert.AreEqual(IdOf(secondLink), ((JArray)secondLinks[0])[0]?.Value<string>());
    }

    [TestMethod]
    public void TheSkeleton_ReturnsTopologyWithoutPropertiesOrGeometry()
    {
        var scope = PythonScope("print('secret')", out var node);

        var skeleton = JObject.Parse(Invoke(scope, "GetWorkflowState", ("skeleton", true)));
        Assert.AreEqual("full", skeleton["status"]?.Value<string>());
        Assert.AreEqual("skeleton", skeleton["reason"]?.Value<string>());
        Assert.AreEqual(false, skeleton["resumable"]?.Value<bool>());
        Assert.AreEqual(JTokenType.Null, skeleton["version"]!.Type);

        var columns = ((JArray)skeleton["nodeCols"]!).Select(value => value.Value<string>()).ToArray();
        CollectionAssert.AreEqual(new[] { "id", "type" }, columns);
        var row = (JArray)((JArray)skeleton["nodes"]!)[0]!;
        Assert.HasCount(2, row);
        Assert.AreEqual(IdOf(node), row[IdColumn]?.Value<string>());
        Assert.AreEqual("PythonScriptNodeViewModel", row[TypeColumn]?.Value<string>());

        var text = skeleton.ToString();
        Assert.IsFalse(text.Contains("secret"), "a skeleton carries no property values");
        Assert.IsFalse(text.Contains("\"props\""), "a skeleton carries no property map");
        Assert.IsFalse(text.Contains("\"slots\""), "a skeleton carries no slot list");
        Assert.IsFalse(text.Contains("\"x\""), "a skeleton carries no geometry");

        Assert.AreEqual(1, skeleton["totalNodes"]?.Value<int>());
        Assert.AreEqual(1, skeleton["returnedNodes"]?.Value<int>());
        Assert.AreEqual(0, skeleton["returnedLinks"]?.Value<int>());
    }

    [TestMethod]
    public void APartialView_CannotAnchorADelta()
    {
        var (_, scope, _) = LinkedChain(out _);

        var full = JObject.Parse(Invoke(scope, "GetWorkflowState"));
        var version = full["version"]!.Value<long>();

        var paged = JObject.Parse(Invoke(scope, "GetWorkflowState", ("maxNodes", 1)));
        Assert.AreEqual(JTokenType.Null, paged["version"]!.Type, "a page issues no version");
        Assert.AreEqual(false, paged["resumable"]?.Value<bool>());

        // 分页之后的条目不完整：上一份完整基线也作废，下一次带旧版本的读必须回到全量。
        var afterPaged = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", version)));
        Assert.AreEqual("full", afterPaged["status"]?.Value<string>(),
            "a partial view invalidates the baseline it superseded");
        Assert.AreEqual("unknown", afterPaged["reason"]?.Value<string>());
        Assert.IsTrue(afterPaged["version"]?.Value<long>() > version,
            "the fresh full issues its own version");

        var nextVersion = afterPaged["version"]!.Value<long>();
        var skeleton = JObject.Parse(Invoke(scope, "GetWorkflowState", ("skeleton", true)));
        Assert.AreEqual(JTokenType.Null, skeleton["version"]!.Type, "a skeleton issues no version");

        var afterSkeleton = JObject.Parse(Invoke(scope, "GetWorkflowState", ("sinceVersion", nextVersion)));
        Assert.AreEqual("full", afterSkeleton["status"]?.Value<string>(),
            "a skeleton reply cannot anchor a delta either");
    }

    [TestMethod]
    public void ANegativeNodeOffset_IsRefused()
    {
        var scope = PythonScope("print(1)", out _);

        var answer = JObject.Parse(Invoke(scope, "GetWorkflowState", ("nodeOffset", -1)));
        Assert.AreEqual("error", answer["status"]?.Value<string>(), answer.ToString());
        StringAssert.Contains(answer["message"]?.Value<string>() ?? string.Empty, "nodeOffset");
    }

    // 两个节点连成 0→1，并提供一个按需补出 1→2 连线的工厂。
    private static (TreeDefaultViewModel Tree, WorkflowAgentScope Scope, LinkChain Links) LinkedChain(
        out ILinkComponent firstLink)
    {
        var tree = new TreeDefaultViewModel();
        var nodes = new[]
        {
            new NodeDefaultViewModel(),
            new NodeDefaultViewModel(),
            new NodeDefaultViewModel(),
        };
        foreach (var node in nodes)
        {
            node.Parent = tree;
            tree.Nodes.Add(node);
            node.SetAnchorCommand.Execute(new Anchor(5, 5, 0));
            node.SetSizeCommand.Execute(new Size(80, 40));
        }

        nodes[0].CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneTarget });
        nodes[1].CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneSource });
        nodes[1].CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneTarget });
        nodes[2].CreateSlotCommand.Execute(new SlotDefaultViewModel { Channel = SlotChannel.OneSource });

        tree.GetHelper().SendConnection(nodes[0].Slots[0]);
        tree.GetHelper().ReceiveConnection(nodes[1].Slots[0]);
        foreach (var link in tree.Links) link.IsVisible = true;

        firstLink = tree.Links[0];
        return (tree, new WorkflowAgentScope(tree), new LinkChain(tree, nodes));
    }

    private sealed class LinkChain(TreeDefaultViewModel tree, INodeComponent[] nodes)
    {
        internal ILinkComponent CreateSecond()
        {
            tree.GetHelper().SendConnection(nodes[1].Slots[1]);
            tree.GetHelper().ReceiveConnection(nodes[2].Slots[0]);
            var link = tree.Links[tree.Links.Count - 1];
            link.IsVisible = true;
            return link;
        }
    }
}
