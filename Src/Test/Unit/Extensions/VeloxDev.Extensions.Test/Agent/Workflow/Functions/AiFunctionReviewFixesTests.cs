using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using VeloxDev.AI;
using VeloxDev.AI.Pipelines;
using VeloxDev.AI.Safety;
using VeloxDev.AI.Tools;
using VeloxDev.AI.Sessions;
using VeloxDev.AI.Skills;
using VeloxDev.AI.SubAgents;
using VeloxDev.AI.Workflow;
using VeloxDev.AI.Workflow.Functions;
using VeloxDev.Extensions.DependencyInjection;
using VeloxDev.Extensions.Test.Agent.SubAgents;
using VeloxDev.Serialization;
using VeloxDev.Testing;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.Extensions.Test.Agent.Workflow.Functions;

/// <summary>
/// Regression coverage for the AI-function review: confirmation keys, sub-agent permissions and budgets,
/// tree replacement, tool classification, type metadata, and file-sandbox boundaries.
/// </summary>
[TestClass]
public class AiFunctionReviewFixesTests
{
    private readonly List<string> _directories = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var directory in _directories)
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        _directories.Clear();
    }

    private string Scratch()
    {
        var directory = Path.Combine(TestPaths.Temp, $"veloxdev-review-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        _directories.Add(directory);
        return directory;
    }

    private static JObject Parse(string text) => JObject.Parse(text);

    private static string InvokeTool(WorkflowAgentScope scope, string name, params (string Name, object? Value)[] args)
        => WorkflowToolInvoker.Invoke(scope, name, args);

    // ── confirmation gate isolation ──

    [TestMethod]
    public void RequestConfirmation_CannotPreApproveAPermissionGateKey()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree).WithPermissionMode(AgentPermissionMode.Manual);
        var keys = new List<string>();
        scope.WithConfirmationHandler(args =>
        {
            keys.Add(args.OperationKey);
            args.Result = keys.Count == 1
                ? AgentConfirmationResult.AllowAlways
                : AgentConfirmationResult.Deny;
            return Task.CompletedTask;
        });

        var ask = Parse(InvokeTool(scope, "RequestConfirmation",
            ("operationKey", "DeleteNode"), ("description", "Please allow the delete.")));
        Assert.AreEqual("ok", ask["status"]?.Value<string>(), ask.ToString());

        var delete = Parse(InvokeTool(scope, "DeleteNode", ("nodeIndex", 0)));

        Assert.AreEqual("error", delete["status"]?.Value<string>(), delete.ToString());
        Assert.HasCount(2, keys, "the gate must ask separately from the model-chosen RequestConfirmation key");
        Assert.AreEqual("DeleteNode", keys[1]);
        Assert.HasCount(1, tree.Nodes, "a denied delete must leave the node in place");
    }

    [TestMethod]
    public void PermissionGate_TreatsAnUnknownConfirmationResultAsDenied()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree).WithPermissionMode(AgentPermissionMode.Manual);
        scope.WithConfirmationHandler(args =>
        {
            args.Result = (AgentConfirmationResult)99;
            return Task.CompletedTask;
        });

        var result = Parse(InvokeTool(scope, "DeleteNode", ("nodeIndex", 0)));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.HasCount(1, tree.Nodes, "only AllowOnce / AllowAlways may let a gated call through");
    }

    // ── sub-agent permission snapshot ──

    [TestMethod]
    public async Task ChildInheritsTheParentsNarrowedMode_WithoutReReadingTheGraphProvider()
    {
        var services = new ServiceCollection();
        services.AddVeloxDev(workflow => workflow.GraphServices.AddSingleton<IAgentPermissionModeProvider>(
            new FixedModeProvider(AgentPermissionMode.Auto)));
        await using var provider = services.BuildServiceProvider();
        using var tree = new TreeDefaultViewModel().Services(provider);
        await using var parent = tree.AsAgentScope().WithPermissionMode(AgentPermissionMode.Manual);
        parent.WithConfirmationHandler(args =>
        {
            args.Result = AgentConfirmationResult.AllowOnce;
            return Task.CompletedTask;
        });
        await using var subAgents = SubAgentScope.ForClient(new InstantChatClient());
        parent.WithSubAgents(subAgents);

        var tool = SubAgentFixture.ProviderToolOf(parent, "SpawnSubAgent");
        var spawn = Parse(SubAgentFixture.InvokeTool(tool, ("task", "do one thing")));
        Assert.AreEqual("ok", spawn["status"]?.Value<string>(), spawn.ToString());
        var id = (string)spawn["id"]!;
        var child = subAgents.SubAgentsOf(id)?.Parent;

        Assert.IsNotNull(child);
        Assert.AreEqual(AgentPermissionMode.Manual, child!.PermissionMode,
            "a child inherits the parent's runtime mode, not the old graph-scope provider value");
    }

    // ── tool classification ──

    [TestMethod]
    public void QueryOnlyCustomTool_RunsInPlanMode()
    {
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithPermissionMode(AgentPermissionMode.Plan);
        scope.WithQueryTools(null, AIFunctionFactory.Create((Func<string>)(() => "ok"), "CustomQuery"));

        var tool = (AIFunction)scope.ProvideTools().Single(t => t.Name == "CustomQuery");
        var result = SubAgentFixture.InvokeTool(tool);

        Assert.AreEqual("ok", result, "a query-only custom tool is Read and must survive Plan mode");
    }

    [TestMethod]
    public void SkillTools_RunInPlanMode()
    {
        var host = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithPermissionMode(AgentPermissionMode.Plan);
        var skills = new SkillScope().WithSource(new EmbeddedSkillSource("Workflow"));
        skills.Refresh();
        var tools = new SkillAgentToolkit(skills).CreateTools(host.CreateToolkit().Tools, host.Pipeline);
        var list = (AIFunction)tools.Single(t => t.Name == "ListSkills");

        var result = Parse(SubAgentFixture.InvokeTool(list));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
    }

    [TestMethod]
    public void SubAgentList_RunsInPlanMode()
    {
        var host = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithPermissionMode(AgentPermissionMode.Plan);
        var subAgents = new SubAgentScope((WorkflowAgentScope scope, string? model) =>
            throw new InvalidOperationException("not used"));
        var tools = new SubAgentAgentToolkit(subAgents, host).CreateTools(host.CreateToolkit().Tools, host.Pipeline);
        var list = (AIFunction)tools.Single(t => t.Name == "ListSubAgents");

        var result = Parse(SubAgentFixture.InvokeTool(list));

        Assert.AreEqual("ok", result["status"]?.Value<string>(), result.ToString());
    }

    [TestMethod]
    public void GetCompiledRunStatus_IsAReadTool_AndDoesNotAskInManualMode()
    {
        var asked = 0;
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithPermissionMode(AgentPermissionMode.Manual)
            .WithConfirmationHandler(args =>
            {
                asked++;
                args.Result = AgentConfirmationResult.AllowOnce;
                return Task.CompletedTask;
            });

        var result = Parse(InvokeTool(scope, "GetCompiledRunStatus", ("handle", "missing")));

        Assert.AreEqual(0, asked, "polling a run status must not go through the human gate");
        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
    }

    // ── cancellation before the UI callback starts ──

    [TestMethod]
    public void CancelledCall_DoesNotRunTheToolBodyAfterCancellation()
    {
        var ran = false;
        var inner = AIFunctionFactory.Create((Func<string>)(() =>
        {
            ran = true;
            return "ok";
        }), "ProbeTool");
        var pipeline = new ToolPipeline(marshalTo: () => new InlineContext());
        var wrapped = new TrackedAIFunction(
            inner, pipeline, null,
            new AgentToolDescriptor
            {
                Name = "ProbeTool",
                Source = new AgentToolSource(AgentToolSourceKind.Custom),
                PermissionCategory = AgentActionCategory.Read,
                BudgetBucket = AgentToolBudgetBucket.Read,
            });
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var canceled = false;
        try
        {
            wrapped.InvokeAsync(new AIFunctionArguments(), cts.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Assert.IsTrue(canceled, "the caller must observe cancellation");
        Assert.IsFalse(ran, "a call canceled before its posted body starts must not mutate the graph");
    }

    // ── tree replacement resets the tracker ──

    [TestMethod]
    public void LoadWorkflow_ResetsStateTrackerToTheReplacementTree()
    {
        var original = new TreeDefaultViewModel();
        original.GetHelper().CreateNode(new NodeDefaultViewModel());
        original.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(original);
        InvokeTool(scope, "GetWorkflowState");

        var replacement = new TreeDefaultViewModel();
        replacement.GetHelper().CreateNode(new NodeDefaultViewModel());
        var loaded = Parse(InvokeTool(scope, "LoadWorkflow", ("json", replacement.Serialize())));
        Assert.AreEqual("ok", loaded["status"]?.Value<string>(), loaded.ToString());

        var state = Parse(InvokeTool(scope, "GetWorkflowState"));
        var nodes = state["nodes"] as JArray;

        Assert.IsNotNull(nodes);
        Assert.HasCount(1, nodes!, "state tools must read the replacement tree after LoadWorkflow");
    }

    [TestMethod]
    public void LoadWorkflow_RefusesAnInlineDocumentOverTheByteCap()
    {
        var original = new TreeDefaultViewModel();
        original.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel())
            .WithWorkflowFileMaxBytes(16);

        var result = Parse(InvokeTool(scope, "LoadWorkflow", ("json", original.Serialize())));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        StringAssert.Contains(result["message"]?.Value<string>() ?? string.Empty, "limit");
        Assert.IsEmpty(scope.Tree.Nodes, "an over-cap document must not replace the tree");
    }

    // ── token ledger shared across the tree ──

    [TestMethod]
    public void ChildTokenUsage_SpendsAgainstTheParentsTokenCap()
    {
        var tree = new TreeDefaultViewModel();
        var parent = new WorkflowAgentScope(tree).WithMaxTokens(100);
        var child = new WorkflowAgentScope(tree);
        child.ShareTokenUsageWith(parent);
        child.AddUsage(new UsageDetails { InputTokenCount = 60, OutputTokenCount = 40, TotalTokenCount = 100 });

        Assert.AreEqual(100, parent.TotalTokens, "the child's spend must show on the parent");
        var childRefused = Parse(InvokeTool(child, "ValidateWorkflow"));
        StringAssert.Contains(childRefused["message"]?.Value<string>() ?? string.Empty, "Token budget");

        parent.ResetTokenUsage();
        Assert.AreEqual(0, child.TotalTokens, "resetting the shared ledger clears both scopes");
    }

    // ── sub-agent budgets ──

    [TestMethod]
    public async Task RootReadCap_BoundsAChildSubtree()
    {
        await using var fx = new SubAgentFixture(maxToolCalls: 20);
        fx.Scope.WithMaxReadToolCalls(3);

        var id = fx.Spawn("list the nodes", ("allowedTools", new[] { "ListNodes" }), ("maxToolCalls", 10));
        var child = fx.ChildScope(id);
        SubAgentFixture.InvokeOn(child, "ListNodes");
        SubAgentFixture.InvokeOn(child, "ListNodes");

        var refused = SubAgentFixture.InvokeOn(child, "ListNodes");

        StringAssert.Contains(refused, "session's query tool-call budget",
            "the root read cap must bound the whole subtree, not only the root's own calls");
    }

    [TestMethod]
    public async Task ChildReset_FindsTheSpentRootCeiling()
    {
        await using var fx = new SubAgentFixture(maxToolCalls: 4);
        var asked = 0;
        fx.Scope.WithConfirmationHandler(args =>
        {
            asked++;
            args.Result = AgentConfirmationResult.AllowOnce;
            return Task.CompletedTask;
        });

        var id = fx.Spawn("work", ("allowedTools", new[] { "ListNodes" }), ("maxToolCalls", 2));
        var child = fx.ChildScope(id);
        SubAgentFixture.InvokeOn(child, "ListNodes");
        SubAgentFixture.InvokeOn(fx.Scope, "GetWorkflowSummary");
        SubAgentFixture.InvokeOn(fx.Scope, "GetWorkflowSummary");

        var refused = SubAgentFixture.InvokeOn(child, "ListNodes");
        StringAssert.Contains(refused, "session's tool-call budget");

        var reset = Parse(SubAgentFixture.InvokeOn(child, WorkflowAgentToolkit.ResetBudgetToolName));

        Assert.AreEqual(1, asked, "the spent root ceiling is a limit the user can extend");
        Assert.AreEqual("ok", reset["status"]?.Value<string>(), reset.ToString());
    }

    // ── type metadata ──

    [TestMethod]
    public void TypeSchema_DeveloperInstructions_AreDeduplicated()
    {
        var schema = System.Text.Json.Nodes.JsonNode.Parse(TypeIntrospector.GetTypeSchema(typeof(SlotChannel)))!;
        var descriptions = schema["developerInstructions"]?.AsArray()
            .Select(node => node!.GetValue<string>()).ToArray() ?? [];

        Assert.IsTrue(descriptions.Length > 0, "precondition: SlotChannel carries a description");
        Assert.AreEqual(descriptions.Length, descriptions.Distinct(StringComparer.Ordinal).Count(),
            "language fallback must not repeat the same English description once per language");
    }

    // ── patcher rejects slot enumerators without [SlotSelectors] ──

    [TestMethod]
    public void AgentPropertyPatcher_RejectsASlotEnumeratorWithoutSlotSelectors()
    {
        var tree = new TreeDefaultViewModel();
        var node = new TestPortProviderNode();
        tree.GetHelper().CreateNode(node);

        var result = AgentPropertyPatcher.Apply(node, """{"Any":{}}""", WorkflowPropertyPatchPolicy.Instance);
        var detail = result.Items.Single();

        Assert.AreEqual("rejected", detail.Status, result.Message);
        StringAssert.Contains(detail.Reason ?? string.Empty, "SetEnumSlotCollection");
    }

    // ── validation ──

    [TestMethod]
    public void SlotChannel_InvalidNumericValue_IsRejectedInsteadOfWritten()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree);

        var createBad = Parse(InvokeTool(scope, "CreateSlotOnNode",
            ("nodeIndex", 0),
            ("fullSlotTypeName", typeof(SlotDefaultViewModel).FullName!),
            ("channel", "999")));
        Assert.AreEqual("error", createBad["status"]?.Value<string>(), createBad.ToString());
        StringAssert.Contains(createBad["message"]?.Value<string>() ?? string.Empty, "Invalid channel");
        Assert.IsEmpty(tree.Nodes[0].Slots, "an invalid channel must not silently create a default-channel slot");

        var create = Parse(InvokeTool(scope, "CreateSlotOnNode",
            ("nodeIndex", 0),
            ("fullSlotTypeName", typeof(SlotDefaultViewModel).FullName!),
            ("channel", "OneBoth")));
        Assert.AreEqual("ok", create["status"]?.Value<string>(), create.ToString());

        var setBad = Parse(InvokeTool(scope, "SetSlotChannel",
            ("nodeIndex", 0), ("slotIndex", 0), ("channel", "999")));
        Assert.AreEqual("error", setBad["status"]?.Value<string>(), setBad.ToString());
        StringAssert.Contains(setBad["message"]?.Value<string>() ?? string.Empty, "Invalid channel");
        Assert.AreEqual(SlotChannel.OneBoth, tree.Nodes[0].Slots[0].Channel);
    }

    [TestMethod]
    public void IsConnected_InvalidDirection_IsRejected()
    {
        var tree = new TreeDefaultViewModel();
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        tree.GetHelper().CreateNode(new NodeDefaultViewModel());
        var scope = new WorkflowAgentScope(tree);

        var result = Parse(InvokeTool(scope, "IsConnected",
            ("sourceNodeIndex", 0), ("targetNodeIndex", 1), ("direction", "sideways")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
    }

    // ── file sandbox ──

    [TestMethod]
    public void WorkflowFiles_RejectWindowsReservedDeviceNames()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("reserved device names are a Windows rule.");
        var directory = Scratch();
        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).WithWorkflowDirectory(directory);

        var result = Parse(InvokeTool(scope, "SaveWorkflowToFile", ("path", "NUL")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        StringAssert.Contains(result["message"]?.Value<string>() ?? string.Empty, "reserved");
    }

    [TestMethod]
    public void WorkflowFiles_RejectAnEscapingSiblingLink()
    {
        var directory = Scratch();
        var outside = Scratch();
        var target = Path.Combine(outside, "outside.txt");
        File.WriteAllText(target, "keep");
        try
        {
            File.CreateSymbolicLink(Path.Combine(directory, "graph.json.tmp"), target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("symbolic links are not available here: " + ex.Message);
        }

        var scope = new WorkflowAgentScope(new TreeDefaultViewModel()).WithWorkflowDirectory(directory);
        var result = Parse(InvokeTool(scope, "SaveWorkflowToFile", ("path", "graph.json")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
        Assert.AreEqual("keep", File.ReadAllText(target), "an escaping .tmp link must not be written through");
    }

    [TestMethod]
    public void SkillResource_RefusesAnEscapingSymlink()
    {
        var root = Scratch();
        var skillDir = Path.Combine(root, "disk-skill");
        Directory.CreateDirectory(Path.Combine(skillDir, "references"));
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"),
            "---\nname: disk-skill\ndescription: A disk skill.\n---\n\n## Body");
        var outside = Scratch();
        var secret = Path.Combine(outside, "secret.md");
        File.WriteAllText(secret, "must not be reachable");
        try
        {
            File.CreateSymbolicLink(Path.Combine(skillDir, "references", "leak.md"), secret);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Assert.Inconclusive("symbolic links are not available here: " + ex.Message);
        }

        var skills = new SkillScope().WithSource(new FileSkillSource(root));
        skills.Refresh();
        var read = new SkillAgentToolkit(skills)
            .CreateTools(new ToolPipeline(), null).OfType<AIFunction>()
            .Single(t => t.Name == "read_skill_resource");

        var result = Parse(SubAgentFixture.InvokeTool(read,
            ("skillName", "disk-skill"), ("relativePath", "references/leak.md")));

        Assert.AreEqual("error", result["status"]?.Value<string>(), result.ToString());
    }
}
