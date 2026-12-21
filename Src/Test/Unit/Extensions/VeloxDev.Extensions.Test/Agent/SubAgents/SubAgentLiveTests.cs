using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VeloxDev.AI;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.SubAgents;

/// <summary>
/// The live questions no offline double can answer.
/// <para>
/// Every other test in this folder drives the machinery with a fake model, which proves the machinery works
/// but says nothing about whether a model will use it. Only a real one can settle that: whether the tool
/// descriptions are clear enough that an agent dispatches a child at all, whether a child with a narrowed
/// tool set can actually do the work it was handed and report back, whether a model asked to narrow a
/// capability populates the argument that carries it rather than letting the default stand, whether it
/// fills the optional task title — the one argument whose reader is a person rather than the model — and
/// whether the provider's token usage survives the agent wrap to reach the panel.
/// </para>
/// <para>
/// Gated on <c>VELOXDEV_LIVE</c> (see <see cref="LiveModelGate"/>): unset, these are <c>Inconclusive</c>, so the
/// default run stays deterministic and free. It used to be the key's mere presence that decided, which meant the
/// people most able to run them paid seven model calls and a flake on every full run. When they do run they cost
/// a handful of model calls, so they are kept to one turn of the host agent each rather than a suite.
/// </para>
/// </summary>
[TestClass]
public class SubAgentLiveTests
{
    /// <summary>What the host agent is asked, phrased the way a user would rather than the way a tool wants.</summary>
    private const string DispatchInstruction =
        "The workflow graph is in front of you. Work out how many nodes it has by dispatching a background "
        + "sub-agent to do the counting — do not count them yourself. Then wait for it and tell me the number "
        + "it reported.";

    [TestMethod]
    public async Task ARealModel_DispatchesAChildAtAll()
    {
        // The question the plan could not answer from the code: are the tool descriptions good enough that
        // a model reaches for SpawnSubAgent when it is the right tool? A green offline suite says nothing
        // about it, and a description written badly fails silently.
        var client = LiveModelGate.ClientOrNull();
        if (client is null) Assert.Inconclusive(LiveModelGate.Skipped);

        await using var session = new LiveSession(client!);
        using var tree = new SubAgentTreeViewModel(session.SubAgents);

        await session.Host.RunAsync(DispatchInstruction);

        Assert.AreNotEqual(0, session.SubAgents.Snapshot.Count,
            "the model was asked to delegate and did not. The tool descriptions are the only thing that "
            + "could be wrong here — the offline suite already proves the tools work when they are called.");

        var row = session.SubAgents.Snapshot[0];
        Assert.AreEqual(1, row.Depth);
        Assert.AreNotEqual(0, row.GrantedToolCount, "and the child it dispatched was given tools to work with");
        Assert.IsNotNull(session.SubAgents.Children.FirstOrDefault(r => r.Id == row.Id));
    }

    [TestMethod]
    public async Task ARealChild_DoesTheWork_AndReportsItBack()
    {
        // The other half: a narrowed child, built by the library's own factory, running on a real model, with
        // the count it was sent for. That it actually called a tool is the claim worth making — an answer
        // invented from nothing would pass a "reply is non-empty" assertion.
        var client = LiveModelGate.ClientOrNull();
        if (client is null) Assert.Inconclusive(LiveModelGate.Skipped);

        await using var session = new LiveSession(client!);

        await session.Host.RunAsync(DispatchInstruction);

        var id = session.SubAgents.Snapshot.FirstOrDefault()?.Id;
        if (id is null)
            Assert.Inconclusive("The model did not dispatch a child this time; ARealModel_DispatchesAChildAtAll is the test that reports on that.");

        // Waited for here rather than by the model, so the assertion is about the child and not about whether
        // the model chose to poll. The child's own turn is a real call on the same key.
        var reply = JObject.Parse(SubAgentFixture.InvokeTool(
            SubAgentFixture.SubAgentToolOf(session.Scope, "WaitSubAgents"),
            ("ids", new[] { id }), ("timeoutMs", 180_000)));

        var agent = ((JArray)reply["agents"]!).Single();
        Assert.AreEqual("Completed", (string?)agent["state"], (string?)agent["error"] ?? (string?)agent["stateText"]);
        StringAssert.Contains((string?)agent["result"] ?? string.Empty, "1",
            "the graph has exactly one node, so a child that looked says one");
        Assert.IsTrue((int?)agent["callCount"] > 0,
            "and it looked: a child that reported without calling a tool answered from nothing");
    }

    [TestMethod]
    public async Task ARealChild_ReportsWhatItSpent()
    {
        // The one claim about the metrics that no double can make. `UsageChatClient` proves the half of the
        // wiring this repository owns — that a UsageDetails on the response becomes a number on the row. It
        // cannot prove the half it does not own: that a real provider reports usage at all and that MAF
        // aggregates it onto AgentResponse. If that ever stops, the panel's token column goes quietly blank,
        // and this is the test that says so first.
        var client = LiveModelGate.ClientOrNull();
        if (client is null) Assert.Inconclusive(LiveModelGate.Skipped);

        await using var session = new LiveSession(client!);

        await session.Host.RunAsync(DispatchInstruction);

        var id = session.SubAgents.Snapshot.FirstOrDefault()?.Id;
        if (id is null)
            Assert.Inconclusive("The model did not dispatch a child this time; ARealModel_DispatchesAChildAtAll is the test that reports on that.");

        var reply = JObject.Parse(SubAgentFixture.InvokeTool(
            SubAgentFixture.SubAgentToolOf(session.Scope, "WaitSubAgents"),
            ("ids", new[] { id }), ("timeoutMs", 180_000)));

        var agent = ((JArray)reply["agents"]!).Single();
        Assert.AreEqual("Completed", (string?)agent["state"], (string?)agent["error"] ?? (string?)agent["stateText"]);

        var row = session.SubAgents.Snapshot.Single(s => s.Id == id);

        Assert.IsTrue(row.TokensUsed > 0,
            "the provider reported no usage, so the panel's token figure would be empty. Either the provider "
            + "stopped sending it or AgentResponse.Usage stopped carrying it — MAF aggregates it, and a "
            + "version bump is the likely cause.");
        Assert.IsTrue(row.InputTokens > 0, "the prompt side is the half a chat completion always bills");
        Assert.IsNotNull(row.StartedAt);
        Assert.IsNotNull(row.FinishedAt);
        Assert.IsTrue(row.Duration > TimeSpan.Zero, "a real child takes time, and the panel prints that time");

        // And the same figures reach the tree, which is the thing the panel actually binds.
        using var tree = new SubAgentTreeViewModel(session.SubAgents);
        var node = tree.Roots.Single();
        Assert.AreEqual(row.TokensUsed, node.TokensUsed, "the node reports the row's own spend");
        Assert.AreEqual(row.TokensUsed, tree.SubtreeTokens, "one child, so the subtree total is that spend");
        Assert.IsFalse(node.ShowSubtreeTokens, "with no grandchildren there is no second figure to print");
    }

    [TestMethod]
    public async Task ARealModel_PassesTheNarrowingOnRatherThanIgnoringIt()
    {
        // The third question, and the newest: the two capability axes a spawn can now name are only worth
        // having if a model populates them. A description that reads well to a person can still leave a model
        // omitting the argument and taking the default — which for both axes is now "everything the parent
        // has". The two halves are told apart by the grant, so one turn settles it.
        var client = LiveModelGate.ClientOrNull();
        if (client is null) Assert.Inconclusive(LiveModelGate.Skipped);

        var skills = new VeloxDev.AI.Skills.SkillScope()
            .SetSource(new TestSkillSource());
        skills.Refresh();
        var only = skills.Names[0];

        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());

        var scope = tree.AsAgentScope().ConfigureMaxToolCalls(60);
        scope.SetSkills(skills);
        var subAgents = SubAgentScope.ForClient(client!);
        scope.SetSubAgents(subAgents);

        var host = client!.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions
            {
                Instructions = "You are an assistant working on a workflow graph. Use the tools you are given.",
            },
            AIContextProviders = scope.CreateContextProviders(),
        });

        await using (subAgents)
        {
            await host.RunAsync(
                $"Dispatch a background sub-agent to summarise `{only}` for you, and allow it to read that one "
                + "skill and no other. Do not summarise it yourself and do not wait for the child.");

            var row = subAgents.Snapshot.FirstOrDefault();
            if (row is null)
                Assert.Inconclusive("The model did not dispatch a child this time; ARealModel_DispatchesAChildAtAll is the test that reports on that.");

            Assert.AreEqual(1, row.GrantedSkillCount,
                "the spawn named one skill; a model that omitted `allowedSkills` would have granted all "
                + $"{skills.Names.Count} of them, and that is the failure this asserts against");
        }
    }

    [TestMethod]
    public async Task ARealModel_TitlesTheTaskItDelegates()
    {
        // The title is the one argument whose reader is neither the model nor the child but the person
        // watching the panel, so no feedback loop can teach it: nothing the model observes says that
        // "node-counter" reads badly on a row a human scans. Offline, both halves are provable and proven —
        // the fallback is a number per parent (AChildWithNoTitle_FallsBackToANumberUnderItsOwnParent). What
        // neither can answer is whether a model reading the parameter description actually puts one in, and
        // an omitted optional argument is silent rather than an error — the same silence the narrowing test
        // above is aimed at.
        var client = LiveModelGate.ClientOrNull();
        if (client is null) Assert.Inconclusive(LiveModelGate.Skipped);

        await using var session = new LiveSession(client!);

        await session.Host.RunAsync(DispatchInstruction);

        var row = session.SubAgents.Snapshot.FirstOrDefault();
        if (row is null)
            Assert.Inconclusive("The model did not dispatch a child this time; ARealModel_DispatchesAChildAtAll is the test that reports on that.");

        Assert.IsFalse(row.Name.StartsWith("Sub-agent ", StringComparison.Ordinal),
            "the model left `name` out, so the panel is showing a number where the title should be. The "
            + "argument is being skipped, not misused — its parameter description names it as the "
            + "human-facing panel title.");
        Assert.IsTrue(row.Name.Length <= 60,
            $"a title is what the panel reads at a glance, so a sentence defeats the point. Got: {row.Name}");
    }

    /// <summary>
    /// The host agent and the sub-agent subsystem over one real client, assembled the way a host would.
    /// <para>
    /// Held in one place because the first two live tests need exactly this and differ only in what they ask.
    /// The graph is one node, so "how many nodes" has a known answer. The narrowing test builds its own scope
    /// because it needs a skill source attached before the sub-agent subsystem is.
    /// </para>
    /// </summary>
    private sealed class LiveSession : IAsyncDisposable
    {
        public LiveSession(IChatClient client)
        {
            Tree = new TreeDefaultViewModel();
            Tree.GetHelper().CreateNode(new NodeDefaultViewModel());

            Scope = Tree.AsAgentScope().ConfigureMaxToolCalls(60);
            SubAgents = SubAgentScope.ForClient(client);
            Scope.SetSubAgents(SubAgents);

            Host = client.AsAIAgent(new ChatClientAgentOptions
            {
                ChatOptions = new ChatOptions
                {
                    Instructions = "You are an assistant working on a workflow graph. Use the tools you are given.",
                },
                AIContextProviders = Scope.CreateContextProviders(),
            });
        }

        public TreeDefaultViewModel Tree { get; }
        public WorkflowAgentScope Scope { get; }
        public SubAgentScope SubAgents { get; }
        public AIAgent Host { get; }

        public ValueTask DisposeAsync() => SubAgents.DisposeAsync();
    }

}
