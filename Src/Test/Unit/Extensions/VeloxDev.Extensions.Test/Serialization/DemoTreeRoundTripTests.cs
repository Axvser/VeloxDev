using System;
using System.Linq;
using Demo.DependencyInjection;
using Demo.ViewModels;
using VeloxDev.Serialization;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Serialization;

/// <summary>
/// The demo's own tree type survives a round trip.
/// </summary>
/// <remarks>
/// The frozen documents cover the framework's <c>TreeDefaultViewModel</c>; the demo's <c>TreeViewModel</c> is a
/// different type with its own members, and the seven demos save and load it through
/// <c>Serialize()</c> / <c>TryDeserialize&lt;TreeViewModel&gt;</c>. A failure here is silent in the app — the load
/// path is <c>if (success &amp;&amp; result is not null)</c>, so a refusal looks like the button doing nothing.
/// <para>
/// "Survives" is asserted on values, not on the deserializer not refusing: a tree that reads back with its own
/// members defaulted would still pass an <c>IsNotNull</c>, and the panels would simply show an empty canvas.
/// </para>
/// </remarks>
[TestClass]
public class DemoTreeRoundTripTests
{
    private static string Head(string json) => json.Length <= 600 ? json : json.Substring(0, 600) + "…";

    [TestMethod]
    public void AnEmptyDemoTreeRoundTrips()
    {
        var tree = new TreeViewModel();
        tree.AgentLog.Add("[User] do the thing");
        tree.ConversationMarkdown = "## conversation";
        tree.UseStreamingAgentResponse = false;

        var json = tree.Serialize();

        Assert.IsTrue(
            json.TryDeserialize<TreeViewModel>(out var restored),
            $"the demo's own tree must read back.\n--- json head ---\n{Head(json)}");
        Assert.IsNotNull(restored);

        // These four are declared by the demo, not by the framework tree the golden files cover — a writer
        // that only walked the base type would drop every one of them without refusing.
        Assert.HasCount(1, restored!.AgentLog, "the demo's own log collection must survive");
        Assert.AreEqual("[User] do the thing", restored.AgentLog[0], "the log lines must survive, not just the collection");
        Assert.AreEqual("## conversation", restored.ConversationMarkdown, "the demo's own scalar must survive");
        Assert.IsFalse(restored.UseStreamingAgentResponse, "the demo's own flag must survive");
    }

    /// <summary>
    /// The structured chat list is in the document: the activation path constructs each message with its
    /// constructor's defaults and restores the writable members. The constructor-only <c>Role</c> and tool
    /// fields keep their defaults — the price of not carrying them in the document.
    /// </summary>
    [TestMethod]
    public void AgentMessages_LoadWithWritableValuesAndKeepConstructorDefaults()
    {
        var tree = new TreeViewModel();
        tree.AgentLog.Add("[User] hi");
        tree.AgentMessages.Add(AgentMessageViewModel.FromLogLine("[User] hi"));
        tree.AgentMessages.Add(AgentMessageViewModel.ToolCall("FindNodes", """{"status":"ok"}"""));

        var json = tree.Serialize();

        Assert.IsTrue(
            json.TryDeserialize<TreeViewModel>(out var restored),
            $"a tree with agent messages must read back.\n--- json head ---\n{Head(json)}");
        Assert.HasCount(2, restored!.AgentMessages);

        Assert.AreEqual("hi", restored.AgentMessages[0].Text);
        Assert.IsFalse(restored.AgentMessages[0].IsExpanded);
        Assert.AreEqual(AgentMessageRole.User, restored.AgentMessages[0].Role);

        Assert.AreEqual(AgentMessageRole.User, restored.AgentMessages[1].Role,
            "the constructor-only Role keeps its default");
        Assert.AreEqual(string.Empty, restored.AgentMessages[1].ToolName,
            "the constructor-only tool fields keep their defaults");
        Assert.AreEqual(string.Empty, restored.AgentMessages[1].Detail);

        Assert.HasCount(1, restored.AgentLog, "the plain log stays in the document");
    }

    [TestMethod]
    public void ADemoTreeWithANodeRoundTrips()
    {
        var tree = new TreeViewModel();
        var node = new TimerNodeViewModel { Title = "source", IntervalMilliseconds = 250 };
        tree.GetHelper().CreateNode(node);

        var json = tree.Serialize();

        Assert.IsTrue(
            json.TryDeserialize<TreeViewModel>(out var restored),
            $"a tree with a node must read back.\n--- json head ---\n{Head(json)}");

        var restoredNode = restored!.Nodes.OfType<TimerNodeViewModel>().SingleOrDefault();
        Assert.IsNotNull(restoredNode, "the node must come back as the demo's own type, not a base template");
        Assert.AreEqual("source", restoredNode!.Title, "the node's own property must survive");
        Assert.AreEqual(250, restoredNode.IntervalMilliseconds, "the node's own property must survive");
    }

    [TestMethod]
    public void Serialization_DefaultsToCompact()
    {
        var tree = new TreeViewModel();
        tree.GetHelper().CreateNode(new TimerNodeViewModel { Title = "compact" });

        var compact = tree.Serialize();
        Assert.IsFalse(compact.Contains('\n'), "the default document must stay on one line");
        Assert.IsFalse(compact.Contains('\r'), "the default document must stay on one line");

        var indented = tree.Serialize(SerializationOptions.Create().WithIndented());
        Assert.IsTrue(indented.Contains('\n'), "indentation remains available by request");
    }

    [TestMethod]
    public void ADemoTreeCanBeFilledInPlace()
    {
        // The agent's LoadWorkflow must not hand the UI a different tree: the canvas and the scope would
        // then point at different graphs, and the Agent's selection would live on the tree nobody shows.
        var source = new TreeViewModel();
        var first = new TimerNodeViewModel { Title = "restored" };
        var second = new TimerNodeViewModel();
        source.GetHelper().CreateNode(first);
        source.GetHelper().CreateNode(second);
        first.OutputSlot.SetChannelCommand.Execute(SlotChannel.OneTarget);
        second.InputSlot.SetChannelCommand.Execute(SlotChannel.OneSource);
        source.GetHelper().SendConnection(first.OutputSlot);
        source.GetHelper().ReceiveConnection(second.InputSlot);
        var json = source.Serialize();

        var target = new TreeViewModel();
        target.GetHelper().CreateNode(new TimerNodeViewModel { Title = "stale" });
        target.Nodes.Clear();
        target.Links.Clear();

        VeloxJsonSerializer.Populate(target, json, typeof(TreeViewModel));

        Assert.HasCount(2, target.Nodes);
        Assert.AreEqual("restored", target.Nodes.OfType<TimerNodeViewModel>().First().Title);
        Assert.HasCount(1, target.Links);
        Assert.IsTrue(target.Nodes.Contains(target.Links[0].Sender.Parent!), "the link must hang off the target's nodes");
    }

    [TestMethod]
    public void TheDemoLoaderFillsTheExistingTreeInsteadOfReplacingIt()
    {
        var source = new TreeViewModel();
        source.GetHelper().CreateNode(new TimerNodeViewModel { Title = "loaded" });
        var json = source.Serialize();

        var target = new TreeViewModel();
        target.GetHelper().CreateNode(new TimerNodeViewModel { Title = "stale" });

        var restored = new DemoWorkflowLoader(target).Load(json);

        Assert.AreSame(target, restored, "the host must keep the tree it is already showing");
        Assert.HasCount(1, target.Nodes);
        Assert.AreEqual("loaded", target.Nodes.OfType<TimerNodeViewModel>().Single().Title);
    }

    [TestMethod]
    public void ADemoTreeWithAConnectionRoundTrips()
    {
        var tree = new TreeViewModel();
        var source = new TimerNodeViewModel();
        var sink = new TimerNodeViewModel();
        tree.GetHelper().CreateNode(source);
        tree.GetHelper().CreateNode(sink);

        // A slot's default channel is None, so a connection is only ever made after the demos set the
        // channels — the same two lines WorkflowDemoSession.Connect relies on.
        source.OutputSlot.SetChannelCommand.Execute(SlotChannel.OneTarget);
        sink.InputSlot.SetChannelCommand.Execute(SlotChannel.OneSource);
        tree.GetHelper().SendConnection(source.OutputSlot);
        tree.GetHelper().ReceiveConnection(sink.InputSlot);
        Assert.HasCount(1, tree.Links, "precondition: the two nodes are connected before saving");

        var json = tree.Serialize();

        Assert.IsTrue(
            json.TryDeserialize<TreeViewModel>(out var restored),
            $"a tree with a connection must read back.\n--- json head ---\n{Head(json)}");
        Assert.HasCount(1, restored!.Links,
            "the connection must survive — a dropped link leaves a tree that looks fine and routes nothing");

        // The endpoints must hang off the restored tree's own nodes. A link whose slots were rebuilt as
        // standalone copies would pass the count and still be dead.
        var link = restored.Links[0];
        var restoredNodes = restored.Nodes.ToList();
        Assert.IsTrue(restoredNodes.Contains(link.Sender.Parent!), "the sender slot must belong to a restored node");
        Assert.IsTrue(restoredNodes.Contains(link.Receiver.Parent!), "the receiver slot must belong to a restored node");
    }
}
